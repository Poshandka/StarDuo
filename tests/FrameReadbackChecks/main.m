#include <TargetConditionals.h>
#if TARGET_OS_OSX
#include <OpenGL/OpenGL.h>
#include <OpenGL/gl3.h>
#else
#import <Foundation/Foundation.h>
#include <EGL/egl.h>
#include <GLES3/gl3.h>
extern void *starduo_gl_create(void *);
extern int starduo_gl_make_current(void *);
extern int starduo_gl_swap(void *);
extern void starduo_gl_destroy(void *);
#endif
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

extern void *starduo_readback_create(void);
extern int starduo_readback_begin(void *,int,int,int,int,int64_t,int,int);
extern int starduo_readback_texture(void *,GLuint,int,int);
extern int starduo_readback_poll(void *,void *,int,int64_t *);
extern void starduo_readback_destroy(void *);

#define CHECK(expr) do { if (!(expr)) { fprintf(stderr, "failed at line %d: %s\n",__LINE__,#expr);return 1; } } while(0)
int main(int argc,char **argv) {
#if TARGET_OS_OSX
    CGLPixelFormatAttribute format[]={kCGLPFAOpenGLProfile,(CGLPixelFormatAttribute)kCGLOGLPVersion_3_2_Core,(CGLPixelFormatAttribute)0};
    CGLPixelFormatObj pf; CGLContextObj context; GLint count=0;
    CHECK(CGLChoosePixelFormat(format,&pf,&count)==kCGLNoError && count);
    CHECK(CGLCreateContext(pf,NULL,&context)==kCGLNoError);
    CHECK(CGLSetCurrentContext(context)==kCGLNoError);
#else
    BOOL noDepth=argc>1 && strcmp(argv[1],"no-depth")==0;
    [[NSUserDefaults standardUserDefaults] setBool:noDepth forKey:@"StarDuo.GLNoDepth"];
    [[NSUserDefaults standardUserDefaults] setBool:argc>1 forKey:@"StarDuo.GLDiscardDepthStencil"];
    void *context=starduo_gl_create(NULL);
    CHECK(context && starduo_gl_make_current(context));
    GLint depth=-1,stencil=-1; glGetIntegerv(GL_DEPTH_BITS,&depth);glGetIntegerv(GL_STENCIL_BITS,&stencil);
    printf("default EGL depth=%d stencil=%d\n",depth,stencil);
    CHECK(noDepth ? depth==0 && stencil==0 : depth>=24 && stencil>=8);
#endif
    GLuint texture,fb,other,pack;
    uint32_t data[15],reference[6],result[6];
    for(int i=0;i<15;i++)data[i]=0xff101010u+(uint32_t)i*0x010203u;
    glGenTextures(1,&texture); glBindTexture(GL_TEXTURE_2D,texture);
    glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA8,3,5,0,GL_RGBA,GL_UNSIGNED_BYTE,data);
    glGenFramebuffers(1,&fb); glBindFramebuffer(GL_FRAMEBUFFER,fb);
    glFramebufferTexture2D(GL_FRAMEBUFFER,GL_COLOR_ATTACHMENT0,GL_TEXTURE_2D,texture,0);
    CHECK(glCheckFramebufferStatus(GL_FRAMEBUFFER)==GL_FRAMEBUFFER_COMPLETE);
    glReadPixels(0,1,3,2,GL_RGBA,GL_UNSIGNED_BYTE,reference);
    CHECK(!memcmp(reference,data+3,sizeof(reference)));
    glGenFramebuffers(1,&other);glBindFramebuffer(GL_READ_FRAMEBUFFER,other);
    glGenBuffers(1,&pack);glBindBuffer(GL_PIXEL_PACK_BUFFER,pack);glBufferData(GL_PIXEL_PACK_BUFFER,128,NULL,GL_STREAM_READ);
    glPixelStorei(GL_PACK_ALIGNMENT,8);glPixelStorei(GL_PACK_ROW_LENGTH,4);
    glPixelStorei(GL_PACK_SKIP_ROWS,1);glPixelStorei(GL_PACK_SKIP_PIXELS,1);
    void *reader=starduo_readback_create();CHECK(reader);
    for(int flip=0;flip<2;flip++){
        CHECK(starduo_readback_begin(reader,0,1,3,2,42+flip,flip,1)==1);
        CHECK(starduo_readback_begin(reader,0,1,3,2,50,flip,1)==0);
        glFlush();
        int status=0;int64_t token=0;
        for(int i=0;i<1000 && status==0;i++){
            status=starduo_readback_poll(reader,result,sizeof(result),&token);
            if(!status)usleep(1000);
        }
        CHECK(status==1 && token==42+flip);
        for(int y=0;y<2;y++)CHECK(!memcmp(result+y*3,reference+(flip?1-y:y)*3,12));
#if !TARGET_OS_OSX
        CHECK(starduo_gl_swap(context));
#endif
        GLint v;glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING,&v);CHECK((GLuint)v==other);
        glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING,&v);CHECK((GLuint)v==fb);
        glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING,&v);CHECK((GLuint)v==pack);
        glGetIntegerv(GL_PACK_SKIP_ROWS,&v);CHECK(v==1);glGetIntegerv(GL_PACK_SKIP_PIXELS,&v);CHECK(v==1);
        glGetIntegerv(GL_PACK_ALIGNMENT,&v);CHECK(v==8);glGetIntegerv(GL_PACK_ROW_LENGTH,&v);CHECK(v==4);
        CHECK(glGetError()==GL_NO_ERROR);
    }
    // Same texture as GLES Texture2D.GetData, independent read/draw FBOs
    // and deliberately nondefault pack state. Do not consume a second ticket.
    CHECK(starduo_readback_texture(reader,0,3,5)<0);
    CHECK(starduo_readback_texture(reader,texture,3,5)==1);
    CHECK(starduo_readback_texture(reader,texture,3,5)==0);
    glFlush();
    uint32_t sheet[15];
    int status=0;
    int64_t token=-1;
    for(int i=0;i<1000 && status==0;i++){
        status=starduo_readback_poll(reader,sheet,sizeof(sheet),&token);
        if(!status)usleep(1000);
    }
    CHECK(status==1 && token==0 && !memcmp(sheet,data,sizeof(sheet)));
    GLint v;
    glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING,&v);CHECK((GLuint)v==other);
    glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING,&v);CHECK((GLuint)v==fb);
    glGetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING,&v);CHECK((GLuint)v==pack);
    glGetIntegerv(GL_PACK_SKIP_ROWS,&v);CHECK(v==1);
    glGetIntegerv(GL_PACK_SKIP_PIXELS,&v);CHECK(v==1);
    glGetIntegerv(GL_PACK_ALIGNMENT,&v);CHECK(v==8);
    glGetIntegerv(GL_PACK_ROW_LENGTH,&v);CHECK(v==4);
    CHECK(glGetError()==GL_NO_ERROR);
    starduo_readback_destroy(reader);glDeleteBuffers(1,&pack);
    glDeleteFramebuffers(1,&fb);glDeleteFramebuffers(1,&other);glDeleteTextures(1,&texture);
#if TARGET_OS_OSX
    CGLSetCurrentContext(NULL);CGLDestroyContext(context);CGLDestroyPixelFormat(pf);
#else
    starduo_gl_destroy(context);
#endif
    puts("PASS static RGBA sheet, cropped render-target rows, flipped rows, single inflight, fence token and framebuffer/pack state");
    return 0;
}
