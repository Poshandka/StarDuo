#import <QuartzCore/CAMetalLayer.h>
#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <EGL/eglext_angle.h>
#include <GLES3/gl3.h>
#include <dlfcn.h>
#include <string.h>

// EGL owns the default framebuffer and its Metal drawable. A pbuffer keeps
// shared resource contexts independent of the UIKit view's lifetime.
typedef struct {
    EGLContext context;
    EGLSurface surface;
} StarDuoEGLContext;
static EGLDisplay display=EGL_NO_DISPLAY;
static EGLConfig config;
static BOOL configure(void) {
    if(display!=EGL_NO_DISPLAY)return YES;
    const EGLint attributes[]={EGL_PLATFORM_ANGLE_TYPE_ANGLE,EGL_PLATFORM_ANGLE_TYPE_METAL_ANGLE,EGL_NONE};
    PFNEGLGETPLATFORMDISPLAYEXTPROC getDisplay=(void *)eglGetProcAddress("eglGetPlatformDisplayEXT");
    if(!getDisplay)return NO;
    display=getDisplay(EGL_PLATFORM_ANGLE_ANGLE,EGL_DEFAULT_DISPLAY,attributes);
    EGLint major,minor,count;
    if(display==EGL_NO_DISPLAY||!eglInitialize(display,&major,&minor))return NO;
    const EGLint format[]={EGL_SURFACE_TYPE,EGL_WINDOW_BIT|EGL_PBUFFER_BIT,EGL_RENDERABLE_TYPE,EGL_OPENGL_ES3_BIT,
        EGL_RED_SIZE,8,EGL_GREEN_SIZE,8,EGL_BLUE_SIZE,8,EGL_ALPHA_SIZE,8,EGL_DEPTH_SIZE,24,EGL_STENCIL_SIZE,8,EGL_NONE};
    return eglChooseConfig(display,format,&config,1,&count)&&count==1;
}
void *starduo_gl_create(void *shared) {
    if(!configure())return NULL;
    StarDuoEGLContext *parent=shared,*value=calloc(1,sizeof(*value));
    const EGLint attributes[]={EGL_CONTEXT_CLIENT_VERSION,3,EGL_NONE};
    const EGLint size[]={EGL_WIDTH,1,EGL_HEIGHT,1,EGL_NONE};
    value->context=eglCreateContext(display,config,parent?parent->context:EGL_NO_CONTEXT,attributes);
    value->surface=eglCreatePbufferSurface(display,config,size);
    if(value->context==EGL_NO_CONTEXT||value->surface==EGL_NO_SURFACE){
        if(value->context!=EGL_NO_CONTEXT)eglDestroyContext(display,value->context);
        if(value->surface!=EGL_NO_SURFACE)eglDestroySurface(display,value->surface);
        free(value);return NULL;
    }
    return value;
}
int starduo_gl_drawable(void *raw,void *layer) {
    StarDuoEGLContext *value=raw;
    if(eglGetCurrentContext()==value->context)eglMakeCurrent(display,EGL_NO_SURFACE,EGL_NO_SURFACE,EGL_NO_CONTEXT);
    eglDestroySurface(display,value->surface);
    value->surface=eglCreateWindowSurface(display,config,(EGLNativeWindowType)layer,NULL);
    return value->surface!=EGL_NO_SURFACE;
}
int starduo_gl_current(void *raw){return raw&&eglGetCurrentContext()==((StarDuoEGLContext *)raw)->context;}
int starduo_gl_make_current(void *raw){
    StarDuoEGLContext *value=raw;
    return eglMakeCurrent(display,value->surface,value->surface,value->context);
}
int starduo_gl_swap(void *raw){return eglSwapBuffers(display,((StarDuoEGLContext *)raw)->surface);}
int starduo_gl_interval(int interval){return eglSwapInterval(display,interval);}
int starduo_gl_error(void){return eglGetError();}
void starduo_gl_destroy(void *raw){
    StarDuoEGLContext *value=raw;if(!value)return;
    if(eglGetCurrentContext()==value->context)eglMakeCurrent(display,EGL_NO_SURFACE,EGL_NO_SURFACE,EGL_NO_CONTEXT);
    eglDestroySurface(display,value->surface);eglDestroyContext(display,value->context);free(value);
}
// Some PC effects configure a renderable R8 texture using desktop GL's
// combined swizzle. ES3 exposes the four parameters separately.
static void shadowTextureParameters(GLenum target, GLenum name, const GLint *values) {
    const GLenum desktopSwizzleRGBA = 0x8E46;
    if (name == desktopSwizzleRGBA) {
        glTexParameteri(target, GL_TEXTURE_SWIZZLE_R, values[0]);
        glTexParameteri(target, GL_TEXTURE_SWIZZLE_G, values[1]);
        glTexParameteri(target, GL_TEXTURE_SWIZZLE_B, values[2]);
        glTexParameteri(target, GL_TEXTURE_SWIZZLE_A, values[3]);
    } else {
        glTexParameteriv(target, name, values);
    }
}

// The effect saves the draw framebuffer binding when it tests its texture.
// Limit those binds to the draw target so the read binding is preserved.
static void bindShadowFramebuffer(GLenum target, GLuint framebuffer) {
    glBindFramebuffer(target == GL_FRAMEBUFFER ? GL_DRAW_FRAMEBUFFER : target, framebuffer);
}

void *starduo_gl_proc(const char *name) {
    if (strcmp(name, "StardewShadowTexParameteriv") == 0)
        return (void *)shadowTextureParameters;
    if (strcmp(name, "StardewShadowBindFramebuffer") == 0)
        return (void *)bindShadowFramebuffer;
    return (void *)eglGetProcAddress(name);
}
const char *starduo_gl_renderer(void){return (const char *)glGetString(GL_RENDERER);}
