#pragma once

#include <stdint.h>

#if defined(STARDUO_MONO_GC_TRACE)
#include <stdatomic.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

// Mono profiler API v3. The native UI is compiled before .NET restores the
// device runtime pack, so the normal clang invocation has no Mono include path.
#if __has_include(<mono/metadata/profiler.h>)
#include <mono/metadata/profiler.h>
#else
typedef struct _MonoProfiler MonoProfiler;
typedef struct _MonoProfilerDesc *MonoProfilerHandle;
typedef int32_t mono_bool;
typedef enum {
    MONO_GC_EVENT_PRE_STOP_WORLD = 6, MONO_GC_EVENT_PRE_STOP_WORLD_LOCKED = 10,
    MONO_GC_EVENT_POST_STOP_WORLD = 7, MONO_GC_EVENT_START = 0, MONO_GC_EVENT_END = 5,
    MONO_GC_EVENT_PRE_START_WORLD = 8, MONO_GC_EVENT_POST_START_WORLD_UNLOCKED = 11,
    MONO_GC_EVENT_POST_START_WORLD = 9
} MonoProfilerGCEvent;
typedef void (*MonoProfilerGCEvent2Callback)(MonoProfiler *, MonoProfilerGCEvent, uint32_t, mono_bool);
extern MonoProfilerHandle mono_profiler_create(MonoProfiler *);
extern void mono_profiler_set_gc_event_callback(MonoProfilerHandle, MonoProfilerGCEvent2Callback);
#endif

_Static_assert(ATOMIC_LLONG_LOCK_FREE == 2, "GC event recording requires lock-free 64-bit atomics");
enum { SD_GC_CAPACITY = 4096 };
typedef struct {
    _Atomic uint64_t stamp, sequence, timestamp, payload;
} SDGcSlot;
static SDGcSlot sd_gc_ring[SD_GC_CAPACITY];
static _Atomic uint64_t sd_gc_head, sd_gc_sequence;
static uint64_t sd_gc_read;
static atomic_flag sd_gc_writing = ATOMIC_FLAG_INIT;
static MonoProfilerHandle sd_gc_handle;

// Called with runtime locks held and potentially all managed threads stopped.
// Never enter managed code, allocate, log or wait. SGen serializes notifications.
// Drop an unexpected nested writer and expose the gap via the sequence number.
static void sd_gc_event(MonoProfiler *profiler, MonoProfilerGCEvent event,
                        uint32_t generation, mono_bool serial) {
    (void)profiler;
    if (atomic_flag_test_and_set(&sd_gc_writing)) {
        atomic_fetch_add(&sd_gc_sequence, 1);
        return;
    }
    uint64_t sequence = atomic_fetch_add(&sd_gc_sequence, 1) + 1;
    uint64_t timestamp = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    uint64_t head = atomic_load(&sd_gc_head);
    SDGcSlot *slot = &sd_gc_ring[head % SD_GC_CAPACITY];
    atomic_store(&slot->stamp, 0);
    atomic_store(&slot->sequence, sequence);
    atomic_store(&slot->timestamp, timestamp);
    atomic_store(&slot->payload, ((uint64_t)generation << 16) | (serial ? 256u : 0u) | (uint8_t)event);
    atomic_store(&slot->stamp, head + 1);
    atomic_store(&sd_gc_head, head + 1);
    atomic_flag_clear(&sd_gc_writing);
}

// Register exactly once, before Mono starts. No profiler or GC callback in
// ordinary gameplay. Like Stopwatch on Apple platforms, use uptime in ns.
static void starduo_gc_trace_init(void) {
    const char *test = getenv("STARDUO_ISOLATED_DEVICE_TEST");
    const char *trace = getenv("STARDUO_GC_TRACE");
    if (!test || strcmp(test, "mods-missing") || !trace || strcmp(trace, "1") || sd_gc_handle)
        return;
    (void)clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    sd_gc_handle = mono_profiler_create(NULL);
    if (sd_gc_handle)
        mono_profiler_set_gc_event_callback(sd_gc_handle, sd_gc_event);
}

// One consumer. Each record is five int64s. Discard unmatched boundaries on
// sequence gaps. A producer wrapping during a copy must not tear a record.
__attribute__((visibility("default"), used))
int starduo_gc_trace_copy(int64_t *out, int maxRecords) {
    if (!sd_gc_handle) return -1;
    if (!out || maxRecords <= 0) return 0;
    uint64_t head = atomic_load(&sd_gc_head);
    if (head - sd_gc_read > SD_GC_CAPACITY) sd_gc_read = head - SD_GC_CAPACITY;
    int count = 0;
    while (count < maxRecords && sd_gc_read < head) {
        SDGcSlot *slot = &sd_gc_ring[sd_gc_read % SD_GC_CAPACITY];
        if (atomic_load(&slot->stamp) != sd_gc_read + 1) break;
        uint64_t sequence = atomic_load(&slot->sequence);
        uint64_t timestamp = atomic_load(&slot->timestamp);
        uint64_t payload = atomic_load(&slot->payload);
        if (atomic_load(&slot->stamp) != sd_gc_read + 1) break;
        out[0] = (int64_t)sequence;
        out[1] = (int64_t)timestamp;
        out[2] = (int64_t)(payload & 255);
        out[3] = (int64_t)(payload >> 16);
        out[4] = (int64_t)((payload >> 8) & 1);
        out += 5;
        ++sd_gc_read;
        ++count;
    }
    return count;
}
#else
static inline void starduo_gc_trace_init(void) {}
__attribute__((visibility("default"), used))
int starduo_gc_trace_copy(int64_t *out, int maxRecords) {
    (void)out;
    (void)maxRecords;
    return -1;
}
#endif
