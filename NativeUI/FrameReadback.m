#include <TargetConditionals.h>
#if TARGET_OS_OSX
#include <OpenGL/OpenGL.h>
#include <OpenGL/gl3.h>
typedef CGLContextObj EGLContext;
#define eglGetCurrentContext CGLGetCurrentContext
#define EGL_NO_CONTEXT NULL
#else
#include <EGL/egl.h>
#include <GLES3/gl3.h>
#endif
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

// Only the game render thread uses this object. Polling never waits for GPU
// completion; a ready fence owns the pixel buffer until its rows are copied.
typedef struct {
    EGLContext context;
    GLuint buffer;
    GLsync fence;
    size_t bytes;
    int width,height,flipRows;
    int64_t token;
} StarDuoReadback;

void *starduo_readback_create(void) {
    EGLContext context=eglGetCurrentContext();
    if(context==EGL_NO_CONTEXT)return NULL;
    StarDuoReadback *reader=calloc(1,sizeof(*reader));
    if(reader)reader->context=context;
    return reader;
}
void starduo_readback_destroy(void *raw) {
    StarDuoReadback *reader=raw;if(!reader)return;
    // Destroying an EGL context releases its own GL objects. Never delete an
    // old context's numeric names in a replacement context.
    if(reader->context==eglGetCurrentContext()) {
        if(reader->fence)glDeleteSync(reader->fence);
        if(reader->buffer)glDeleteBuffers(1,&reader->buffer);
    }
    free(reader);
}
int starduo_readback_begin(void *raw,int x,int y,int width,int height,int64_t token,int flipRows,int boundTarget) {
    StarDuoReadback *reader=raw;
    if(!reader||reader->context!=eglGetCurrentContext())return -2;
    if(reader->fence)return 0;
    if(x<0||y<0||width<=0||height<=0||width>16384||height>16384)return -3;
    GLint previous,alignment,rowLength,skipRows,skipPixels;
    glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING,&previous);
    glGetIntegerv(GL_PACK_ALIGNMENT,&alignment);glGetIntegerv(GL_PACK_ROW_LENGTH,&rowLength);
    glGetIntegerv(GL_PACK_SKIP_ROWS,&skipRows);glGetIntegerv(GL_PACK_SKIP_PIXELS,&skipPixels);
    if(!reader->buffer)glGenBuffers(1,&reader->buffer);
    glBindBuffer(GL_PIXEL_PACK_BUFFER,reader->buffer);
    size_t bytes=(size_t)width*height*4;
    if(reader->bytes!=bytes) {
        glBufferData(GL_PIXEL_PACK_BUFFER,bytes,NULL,GL_STREAM_READ);
        GLint capacity=0;
        glGetBufferParameteriv(GL_PIXEL_PACK_BUFFER,GL_BUFFER_SIZE,&capacity);
        if(capacity<0 || (size_t)capacity!=bytes) {
            glBindBuffer(GL_PIXEL_PACK_BUFFER,(GLuint)previous);
            reader->bytes=0;
            return -9;
        }
        reader->bytes=bytes;
    }
    glPixelStorei(GL_PACK_ALIGNMENT,4);glPixelStorei(GL_PACK_ROW_LENGTH,0);
    glPixelStorei(GL_PACK_SKIP_ROWS,0);glPixelStorei(GL_PACK_SKIP_PIXELS,0);
    GLint readFramebuffer=0,drawFramebuffer=0;
    if(boundTarget){
        glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING,&readFramebuffer);
        glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING,&drawFramebuffer);
        if(readFramebuffer!=drawFramebuffer)glBindFramebuffer(GL_READ_FRAMEBUFFER,drawFramebuffer);
    }
    glReadPixels(x,y,width,height,GL_RGBA,GL_UNSIGNED_BYTE,(void *)0);
    if(boundTarget && readFramebuffer!=drawFramebuffer)glBindFramebuffer(GL_READ_FRAMEBUFFER,readFramebuffer);
    reader->flipRows=flipRows;
    reader->fence=glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE,0);
    glPixelStorei(GL_PACK_ALIGNMENT,alignment);glPixelStorei(GL_PACK_ROW_LENGTH,rowLength);
    glPixelStorei(GL_PACK_SKIP_ROWS,skipRows);glPixelStorei(GL_PACK_SKIP_PIXELS,skipPixels);
    glBindBuffer(GL_PIXEL_PACK_BUFFER,(GLuint)previous);
    reader->width=width;reader->height=height;reader->token=token;
    return reader->fence?1:-4;
}
// Read the same level and row order as MonoGame GLES GetData. Only change
// the read binding. The normal PBO path restores all pixel-pack state.
int starduo_readback_texture(void *raw, GLuint texture, int width, int height) {
    StarDuoReadback *reader=raw;
    if(!reader || reader->context!=eglGetCurrentContext())return -2;
    if(!texture || !glIsTexture(texture))return -8;
    GLint previous=0;
    GLuint framebuffer=0;
    glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING,&previous);
    glGenFramebuffers(1,&framebuffer);
    if(!framebuffer)return -8;
    glBindFramebuffer(GL_READ_FRAMEBUFFER,framebuffer);
    glFramebufferTexture2D(GL_READ_FRAMEBUFFER,GL_COLOR_ATTACHMENT0,GL_TEXTURE_2D,texture,0);
    int result=-8;
    if(glCheckFramebufferStatus(GL_READ_FRAMEBUFFER)==GL_FRAMEBUFFER_COMPLETE)
        result=starduo_readback_begin(raw,0,0,width,height,0,0,0);
    glBindFramebuffer(GL_READ_FRAMEBUFFER,(GLuint)previous);
    glDeleteFramebuffers(1,&framebuffer);
    return result;
}
int starduo_readback_poll(void *raw,void *output,int capacity,int64_t *token) {
    StarDuoReadback *reader=raw;
    if(!reader||reader->context!=eglGetCurrentContext())return -2;
    if(!reader->fence)return 0;
    GLenum ready=glClientWaitSync(reader->fence,0,0);
    if(ready==GL_TIMEOUT_EXPIRED)return 0;
    if(ready!=GL_ALREADY_SIGNALED&&ready!=GL_CONDITION_SATISFIED)return -5;
    if(!output||capacity<0||(size_t)capacity<reader->bytes)return -3;
    GLint previous;glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING,&previous);
    glBindBuffer(GL_PIXEL_PACK_BUFFER,reader->buffer);
    const uint8_t *source=glMapBufferRange(GL_PIXEL_PACK_BUFFER,0,reader->bytes,GL_MAP_READ_BIT);
    if(!source){glBindBuffer(GL_PIXEL_PACK_BUFFER,(GLuint)previous);return -6;}
    size_t rowBytes=(size_t)reader->width*4;
    if(!reader->flipRows)memcpy(output,source,reader->bytes);
    else for(int y=0;y<reader->height;y++)
        memcpy((uint8_t *)output+y*rowBytes,source+(reader->height-y-1)*rowBytes,rowBytes);
    GLboolean intact=glUnmapBuffer(GL_PIXEL_PACK_BUFFER);
    glBindBuffer(GL_PIXEL_PACK_BUFFER,(GLuint)previous);
    glDeleteSync(reader->fence);reader->fence=NULL;
    *token=reader->token;
    return intact?1:-7;
}
