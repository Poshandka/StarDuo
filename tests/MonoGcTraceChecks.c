// Run with Apple clang -std=c11 -O2 -pthread, with and without
// -DSTARDUO_MONO_GC_TRACE=1. Simulates the profiler, no game input required.
#include <assert.h>
#include <stdio.h>
#include <pthread.h>
#include "../NativeUI/MonoGcTrace.h"

#if defined(STARDUO_MONO_GC_TRACE)
static MonoProfilerGCEvent2Callback emit;
static int registrations;
static int token;

MonoProfilerHandle mono_profiler_create(MonoProfiler *state) {
    assert(!state);
    ++registrations;
    return (MonoProfilerHandle)&token;
}

void mono_profiler_set_gc_event_callback(MonoProfilerHandle handle, MonoProfilerGCEvent2Callback callback) {
    assert(handle == (MonoProfilerHandle)&token && !emit && callback);
    emit = callback;
}

static void checkRegistration(void) {
    unsetenv("STARDUO_ISOLATED_DEVICE_TEST");
    setenv("STARDUO_GC_TRACE", "1", 1);
    starduo_gc_trace_init();
    setenv("STARDUO_ISOLATED_DEVICE_TEST", "mods-missing", 1);
    unsetenv("STARDUO_GC_TRACE");
    starduo_gc_trace_init();
    setenv("STARDUO_GC_TRACE", "0", 1);
    starduo_gc_trace_init();
    assert(!registrations && !emit && starduo_gc_trace_copy(NULL, 1) == -1);
    setenv("STARDUO_GC_TRACE", "1", 1);
    starduo_gc_trace_init();
    starduo_gc_trace_init();
    assert(registrations == 1 && emit && starduo_gc_trace_copy(NULL, 1) == 0);
}

static void checkCycle(void) {
    // A single stop may span more than one generation. Consume across reads.
    const int events[] = {6, 10, 7, 0, 5, 0, 5, 8, 11, 9};
    int64_t records[50];
    int64_t previous = (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    for (int i = 0; i < 10; ++i) emit(NULL, (MonoProfilerGCEvent)events[i], i >= 5, i >= 5);
    assert(starduo_gc_trace_copy(records, 0) == 0);
    assert(starduo_gc_trace_copy(records, 3) == 3);
    assert(starduo_gc_trace_copy(records + 15, 7) == 7);
    assert(starduo_gc_trace_copy(records, 10) == 0);
    for (int i = 0; i < 10; ++i) {
        int64_t *p = records + 5*i;
        assert(p[0] == i + 1 && p[1] >= previous && p[2] == events[i]);
        assert(p[3] == (i >= 5) && p[4] == (i >= 5));
        previous = p[1];
    }
    assert(previous <= (int64_t)clock_gettime_nsec_np(CLOCK_UPTIME_RAW));
}

static void checkLoss(void) {
    int64_t record[5];
    assert(!atomic_flag_test_and_set(&sd_gc_writing));
    emit(NULL, MONO_GC_EVENT_PRE_STOP_WORLD, 0, 0);
    atomic_flag_clear(&sd_gc_writing);
    emit(NULL, MONO_GC_EVENT_POST_STOP_WORLD, 0, 0);
    assert(starduo_gc_trace_copy(record, 1) == 1 && record[0] == 12);
    for (int i = 0; i < SD_GC_CAPACITY + 19; ++i) emit(NULL, MONO_GC_EVENT_END, 1, 0);
    for (int i = 0; i < SD_GC_CAPACITY; ++i) {
        assert(starduo_gc_trace_copy(record, 1) == 1);
        assert(record[0] == 12 + 19 + i + 1 && record[2] == 5 && record[3] == 1 && record[4] == 0);
    }
    assert(starduo_gc_trace_copy(record, 1) == 0);
}

static _Atomic int finished;
enum { burst = 200000 };
static void *producer(void *arg) {
    (void)arg;
    for (int i = 1; i <= burst; ++i)
        emit(NULL, i % 2 ? MONO_GC_EVENT_START : MONO_GC_EVENT_END, (uint32_t)i, (i / 2) % 2);
    atomic_store(&finished, 1);
    return NULL;
}

static void checkWrapDuringRead(void) {
    int64_t batch[5*13], last = 0, origin = (int64_t)atomic_load(&sd_gc_sequence);
    pthread_t thread;
    assert(pthread_create(&thread, NULL, producer, NULL) == 0);
    for (;;) {
        int done = atomic_load(&finished);
        int count = starduo_gc_trace_copy(batch, 13);
        if (done && !count) break;
        for (int k = 0; k < count; ++k) {
            int64_t *p = batch + k*5;
            int64_t i = p[0] - origin;
            assert(i > last && p[2] == (i % 2 ? 0 : 5) && p[3] == i && p[4] == (i / 2) % 2);
            last = i;
        }
    }
    assert(pthread_join(thread, NULL) == 0 && last == burst);
}
#endif

int main(void) {
#if defined(STARDUO_MONO_GC_TRACE)
    checkRegistration();
    checkCycle();
    checkLoss();
    checkWrapDuringRead();
    puts("Mono GC trace: gates, split pause, loss, concurrent wrap passed");
#else
    starduo_gc_trace_init();
    assert(starduo_gc_trace_copy(NULL, 0) == -1);
    puts("Mono GC trace: stub passed");
#endif
}
