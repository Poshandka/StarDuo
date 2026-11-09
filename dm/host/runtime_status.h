// Read-only native session diagnostics. Snapshot calls never wait for disk I/O.
#pragma once
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
typedef struct { int state, reason, count, capacity; uint64_t revision; } dm_lan_status;
typedef struct { uint64_t commits, failures; int busy, error; } dm_save_status;
void dm_lan_status_get(dm_lan_status *out);
void dm_fs_save_status_get(dm_save_status *out);
#ifdef __cplusplus
}
#endif
