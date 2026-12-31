// A bounded, best-effort snapshot of our own main thread during slow startup.
// Never suspend it, walk another task, or return raw PCs, paths or symbol names.
#import <mach/mach.h>
#import <pthread.h>
#import <dlfcn.h>
#import <stdint.h>
#import <string.h>
#if __has_feature(ptrauth_calls)
#import <ptrauth.h>
#endif

pthread_t sd_startup_main(void) {
    return pthread_main_np() ? pthread_self() : NULL;
}

#if defined(__arm64__)
static void record_frame(uintptr_t pc, uint64_t *frames, int *count) {
    Dl_info info;
    if (!pc || !dladdr((void *)pc, &info) || !info.dli_fname || !info.dli_fbase) return;
    const char *name = strrchr(info.dli_fname, '/');
    name = name ? name + 1 : info.dli_fname;
    unsigned image = !strcmp(name, "PcCoreHost") ? 1 :
        !strncmp(name, "libmonosgen", 11) ? 2 :
        !strcmp(name, "libsystem_kernel.dylib") ? 3 :
        !strcmp(name, "libsystem_pthread.dylib") ? 4 :
        !strcmp(name, "libdispatch.dylib") ? 5 :
        !strcmp(name, "CoreFoundation") ? 6 :
        !strcmp(name, "UIKitCore") ? 7 : 0;
    uintptr_t offset = pc - (uintptr_t)info.dli_fbase;
    if (image && offset <= UINT32_MAX)
        frames[(*count)++] = ((uint64_t)image << 32) | offset;
}
#endif

int sd_startup_frames(pthread_t main, uint64_t *frames, int capacity) {
#if defined(__arm64__)
    if (!main || !frames || capacity < 2 || pthread_main_np()) return 0;
    arm_thread_state64_t state = {0};
    mach_msg_type_number_t size = ARM_THREAD_STATE64_COUNT;
    if (thread_get_state(pthread_mach_thread_np(main), ARM_THREAD_STATE64,
                         (thread_state_t)&state, &size) != KERN_SUCCESS) return 0;
    int count = 0;
    uintptr_t top = (uintptr_t)pthread_get_stackaddr_np(main);
    uintptr_t bottom = top - pthread_get_stacksize_np(main);
    uintptr_t fp = arm_thread_state64_get_fp(state);
    record_frame(arm_thread_state64_get_pc(state), frames, &count);
    record_frame(arm_thread_state64_get_lr(state), frames, &count);
    // The thread can move at any point. Read pairs through the kernel so a
    // stale frame pointer can only truncate the sample, never fault the app.
    for (int depth = 0; depth < 24 && count < capacity; depth++) {
        uintptr_t pair[2];
        vm_size_t copied = 0;
        if (fp < bottom || fp > top - sizeof(pair) || fp % 16) break;
        if (vm_read_overwrite(mach_task_self(), fp, sizeof(pair), (vm_address_t)pair,
                              &copied) != KERN_SUCCESS || copied != sizeof(pair)) break;
        uintptr_t pc = pair[1];
#if __has_feature(ptrauth_calls)
        pc = (uintptr_t)ptrauth_strip((void*)pc, ptrauth_key_return_address);
#endif
        record_frame(pc, frames, &count);
        if (pair[0] <= fp) break;
        fp = pair[0];
    }
    return count;
#else
    return 0;
#endif
}
