#include "lz4.h"
#include <dlfcn.h>
#include <stddef.h>

// Match the original desktop game's three LWJGL-compatible P/Invoke entry
// points. Its managed declarations marshal byte arrays directly as buffers;
// the two unused JNI arguments are always null, and no JVM is involved.
__attribute__((used, visibility("default")))
int Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound(void *env, void *type, int size) {
    return LZ4_compressBound(size);
}
__attribute__((used, visibility("default")))
int Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default(void *env, void *type,
    const char *source, char *destination, int size, int capacity) {
    return LZ4_compress_default(source, destination, size, capacity);
}
__attribute__((used, visibility("default")))
int Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe(void *env, void *type,
    const char *source, char *destination, int size, int capacity) {
    return LZ4_decompress_safe(source, destination, size, capacity);
}
static void *volatile exports[] __attribute__((used)) = {
    (void *)Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound,
    (void *)Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default,
    (void *)Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe
};
void *starduo_lz4_library(void) {
    void *handle=dlopen(NULL,RTLD_NOW);
    const char *names[]={"Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound",
        "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default",
        "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe"};
    if(!handle)return NULL;
    for(size_t i=0;i<3;i++)if(dlsym(handle,names[i])!=exports[i])return NULL;
    return handle;
}
