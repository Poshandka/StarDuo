// Optional companion preview of the actual guest framebuffer. Shared by both
// backends; one bounded readback at a time, at 15 Hz, with no disk screenshots.
#pragma once
#import <CoreGraphics/CoreGraphics.h>
static pthread_mutex_t aux_mu=PTHREAD_MUTEX_INITIALIZER;
static int aux_active,aux_hold,aux_busy;
static uint64_t aux_generation;
static double aux_next;
static CGImageRef aux_image;
static int64_t aux_image_revision;
static id<MTLTexture> aux_held;
typedef struct { uint64_t scene,overlay,epoch; int flip,aspect; float world[4]; } AuxScene;
static AuxScene aux_scene,aux_camera;
static uint64_t aux_ui_insets;
static int aux_ui_insets_active,aux_scaled_scene;
static uint64_t aux_marker_rect;
static int aux_marker_state,aux_marker_strength;
static float aux_ui_fade;
static id<MTLTexture> aux_expanded;
// Negative revisions await a rendered menu. Revision zero is the ordinary
// untagged capture path. Positive revisions identify matching view metadata.
typedef struct { uint64_t serial; int flip; int64_t revision; } AuxPreview;
static AuxPreview aux_preview;
void mtl_companion_preview(uint64_t serial,int flip,int64_t revision) {
    pthread_mutex_lock(&aux_mu);
    if(aux_preview.serial!=serial||aux_preview.flip!=!!flip||aux_preview.revision!=revision){
        aux_preview=(AuxPreview){serial,!!flip,revision};
        ++aux_generation;
        aux_next=0;
    }
    pthread_mutex_unlock(&aux_mu);
}
static AuxPreview aux_preview_source(void) {
    pthread_mutex_lock(&aux_mu);AuxPreview source=aux_preview;pthread_mutex_unlock(&aux_mu);return source;
}
void mtl_companion_scene(uint64_t scene,uint64_t overlay,int flip) {
    pthread_mutex_lock(&aux_mu);
    if(aux_scene.scene!=scene||aux_scene.overlay!=overlay||aux_scene.flip!=!!flip){
        aux_scene.scene=scene;aux_scene.overlay=overlay;aux_scene.flip=!!flip;++aux_generation;aux_held=nil;
    }
    pthread_mutex_unlock(&aux_mu);
}
// A render-thread scene takes precedence during a live camera gesture.
// Pair the crop with these exact sources; never crop a retired texture.
void mtl_companion_camera_scene(uint64_t scene,uint64_t overlay,float x,float y,float w,float h) {
    pthread_mutex_lock(&aux_mu);
    if(aux_scene.aspect&&scene&&overlay)
        aux_camera=(AuxScene){scene,overlay,aux_scene.epoch,1,aux_scene.aspect,{x,y,w,h}};
    else aux_camera=(AuxScene){0};
    pthread_mutex_unlock(&aux_mu);
}
// Packed left, top, right and bottom fractions of the game view. This is
// optional: a zero value preserves the original full-viewport UI plane.
void mtl_companion_ui_insets(uint64_t insets) {
    pthread_mutex_lock(&aux_mu);aux_ui_insets=insets;pthread_mutex_unlock(&aux_mu);
}
void mtl_companion_ui_insets_enabled(int enabled) {
    pthread_mutex_lock(&aux_mu);aux_ui_insets_active=!!enabled;pthread_mutex_unlock(&aux_mu);
}
void mtl_companion_scaled_scene_enabled(int enabled) {
    pthread_mutex_lock(&aux_mu);aux_scaled_scene=!!enabled;pthread_mutex_unlock(&aux_mu);
}
void mtl_companion_world_marker(uint64_t rect,int state,int strength) {
    pthread_mutex_lock(&aux_mu);
    aux_marker_rect=rect;aux_marker_state=state;aux_marker_strength=strength;
    pthread_mutex_unlock(&aux_mu);
}
void mtl_companion_ui_fade(float opacity) {
    pthread_mutex_lock(&aux_mu);aux_ui_fade=opacity;pthread_mutex_unlock(&aux_mu);
}
static void aux_effect_args(uint32_t rect[4],float style[4],uint32_t width,uint32_t height) {
    pthread_mutex_lock(&aux_mu);
    uint64_t packed=aux_marker_rect;
    style[0]=(float)aux_marker_state;style[1]=(float)aux_marker_strength/255;style[2]=aux_ui_fade;
    pthread_mutex_unlock(&aux_mu);
    for(int i=0;i<4;i++)rect[i]=(uint16_t)(packed>>(16*i))*(i%2?height:width)/65535;
}
static void aux_ui_rect(uint32_t rect[4],uint32_t width,uint32_t height) {
    pthread_mutex_lock(&aux_mu);uint64_t insets=aux_ui_insets_active?aux_ui_insets:0;pthread_mutex_unlock(&aux_mu);
    uint32_t left=width*(uint32_t)(insets&65535)/65535,top=height*(uint32_t)((insets>>16)&65535)/65535;
    uint32_t right=width*(uint32_t)((insets>>32)&65535)/65535,bottom=height*(uint32_t)(insets>>48)/65535;
    rect[0]=rect[1]=0;rect[2]=width;rect[3]=height;
    if(left+right>=width||top+bottom>=height)return;
    uint32_t w=width-left-right,h=height-top-bottom,fitW=w,fitH=h;
    if(w*height<h*width)fitH=MAX(1,w*height/width);
    else fitW=MAX(1,h*width/height);
    rect[0]=left+(w-fitW)/2;rect[1]=top+(h-fitH)/2;rect[2]=fitW;rect[3]=fitH;
}
// Translate a touch on the displayed scene to the native UI texture.
int mtl_companion_ui_point(uint32_t width,uint32_t height,double u,double v,double *x,double *y){
    uint32_t fit[4];
    if(!width||!height)return 0;
    aux_ui_rect(fit,width,height);
    double a=u*width-fit[0],b=v*height-fit[1];
    if(a<0||b<0||a>=fit[2]||b>=fit[3])return 0;
    *x=a*width/fit[2];*y=b*height/fit[3];
    return 1;
}
void mtl_companion_aspect(int aspect) {
    pthread_mutex_lock(&aux_mu);
    if(aux_scene.aspect!=aspect){
        aux_scene=(AuxScene){.epoch=aux_scene.epoch+1,.aspect=aspect};
        aux_camera=(AuxScene){0};
        aux_marker_rect=0;aux_marker_state=0;aux_marker_strength=0;
        aux_ui_fade=0;
        aux_expanded=nil;aux_held=nil;++aux_generation;
    }
    pthread_mutex_unlock(&aux_mu);
}
static AuxScene aux_scene_sources(void) {
    pthread_mutex_lock(&aux_mu);AuxScene source=aux_camera.scene?aux_camera:aux_scene;pthread_mutex_unlock(&aux_mu);return source;
}
// Target replacement during loading can leave the sampler with no matching
// pair. Keep the last composed picture until the same viewport has new pixels.
// A different viewport retires the picture even if a GPU job finishes late.
static id<MTLTexture> aux_scene_handoff(AuxScene source,id<MTLTexture> fresh) {
    pthread_mutex_lock(&aux_mu);
    id<MTLTexture> result=nil;
    if(aux_scene.aspect&&source.epoch==aux_scene.epoch){
        if(fresh)aux_expanded=fresh;
        result=aux_expanded;
    }
    pthread_mutex_unlock(&aux_mu);
    return result;
}
// Present opt-in, already-rendered scene/UI targets before a fixed swapchain can
// crop them. Both backends use the same premultiplied-alpha GPU composition.
static BOOL aux_scene_pair(id<MTLTexture> scene,id<MTLTexture> overlay) {
    if(!scene||!overlay||overlay.width>4096||overlay.height>2160||scene.width>4096||scene.height>2880)return NO;
    if(scene.width==overlay.width&&scene.height==overlay.height)return YES;
    pthread_mutex_lock(&aux_mu);int scaled=aux_scaled_scene;pthread_mutex_unlock(&aux_mu);
    if(!scaled)return NO;
    // Zoom changes the world's pixel density. Both planes cover the same
    // viewport; allow the one-pixel rounding of independently sized targets.
    int64_t a=scene.width*overlay.height,b=overlay.width*scene.height;
    return llabs(a-b)*200<=a;
}
typedef struct {uint32_t ui[4];float scales[4];uint32_t marker[4];float style[4];float world[4];} AuxComposeArgs;
static AuxComposeArgs aux_compose_args(id<MTLTexture> scene,id<MTLTexture> overlay,int flip,const float crop[4]) {
    AuxComposeArgs args={0};
    aux_ui_rect(args.ui,(uint32_t)overlay.width,(uint32_t)overlay.height);
    // The safe area is specified in display coordinates, even when the
    // composed texture will be presented with its lower-left origin.
    if(flip)args.ui[1]=(uint32_t)overlay.height-args.ui[1]-args.ui[3];
    aux_effect_args(args.marker,args.style,(uint32_t)overlay.width,(uint32_t)overlay.height);
    args.scales[0]=(float)overlay.width/args.ui[2];args.scales[1]=(float)overlay.height/args.ui[3];
    args.scales[2]=(float)scene.width/overlay.width;args.scales[3]=(float)scene.height/overlay.height;
    args.world[2]=args.world[3]=1;
    if(crop&&crop[2]>0&&crop[3]>0)memcpy(args.world,crop,sizeof args.world);
    return args;
}
static id<MTLComputePipelineState> aux_scene_pipeline(id<MTLDevice> device,int flip) {
    static id<MTLComputePipelineState> pipeline[2];
    int index=!!flip;
    if(!pipeline[index]){
        NSError *error=nil;
        NSString *source=@"#include <metal_stdlib>\nusing namespace metal;\nconstant bool flip [[function_constant(0)]];\n"
          "struct ComposeArgs{uint4 ui;float4 scales;uint4 marker;float4 style;float4 world;};"
          "kernel void compose(texture2d<float,access::read> a [[texture(0)]],texture2d<float,access::read> b [[texture(1)]],texture2d<float,access::write> out [[texture(2)]],constant ComposeArgs& args [[buffer(0)]],uint2 p [[thread_position_in_grid]]){"
          "uint2 size=uint2(out.get_width(),out.get_height());if(any(p>=size))return;"
          "uint4 uiRect=args.ui,marker=args.marker;float4 scales=args.scales,style=args.style;"
          "uint2 worldSize=uint2(a.get_width(),a.get_height());"
          "float4 crop=args.world;if(flip)crop.y=1-crop.y-crop.w;"
          "uint2 q=min(uint2(max(float2(0),float2(p)*scales.zw*crop.zw+crop.xy*float2(worldSize))),worldSize-1);if(flip)q.y=worldSize.y-1-q.y;"
          "float3 world=a.read(q).rgb;"
          "uint2 mp=uint2(p.x,flip?size.y-1-p.y:p.y);"
          "if(style.y>0&&all(mp>=marker.xy)&&all(mp<marker.zw)){"
          // A stepped rim in tile-sized pixels, with the warm highlights and
          // dark outlines of Stardew's sprites. Leave the object legible.
          "uint2 dim=marker.zw-marker.xy,edge=min(mp-marker.xy,marker.zw-1-mp);"
          "uint unit=max(1u,min(dim.x,dim.y)/16u),nearEdge=min(edge.x,edge.y),corner=max(edge.x,edge.y);"
          "float3 ink=style.x>0?float3(.20,.34,.18):float3(.42,.16,.17);"
          "float3 rim=style.x>0?float3(.53,.71,.31):float3(.79,.30,.23);"
          "float3 light=style.x>0?float3(.83,.88,.53):float3(1,.68,.44);"
          "if(nearEdge+corner>=2*unit){"
          "float3 color=nearEdge<unit?ink:(nearEdge<2*unit&&corner<6*unit?light:rim);"
          "float alpha=nearEdge<2*unit?.94:(nearEdge<3*unit&&corner<5*unit?.75:.13);"
          "world=mix(world,color,alpha*style.y);}}"
          "float4 ui=float4(0);"
          "if(all(p>=uiRect.xy)&&all(p-uiRect.xy<uiRect.zw)){uint2 u=min(uint2(float2(p-uiRect.xy)*scales.xy),size-1);if(flip)u.y=size.y-1-u.y;ui=b.read(u);}"
          // Insets keep widgets away from cutouts. A uniform premultiplied
          // backdrop along the source perimeter belongs to the whole frame.
          "else if(style.z>0)ui=float4(0,0,0,style.z);"
          "else{uint2 e=size-1,m=e/2;float4 fill=b.read(uint2(0));"
          "if(fill.a>0&&all(b.read(uint2(e.x,0))==fill)&&all(b.read(uint2(0,e.y))==fill)&&all(b.read(e)==fill)"
          "&&all(b.read(uint2(m.x,0))==fill)&&all(b.read(uint2(m.x,e.y))==fill)"
          "&&all(b.read(uint2(0,m.y))==fill)&&all(b.read(uint2(e.x,m.y))==fill))ui=fill;}"
          "out.write(float4(world*(1-ui.a)+ui.rgb,1),p);}";
        id<MTLLibrary> library=[device newLibraryWithSource:source options:nil error:&error];
        MTLFunctionConstantValues *values=[MTLFunctionConstantValues new];
        bool reversed=index;
        [values setConstantValue:&reversed type:MTLDataTypeBool atIndex:0];
        id<MTLFunction> kernel=[library newFunctionWithName:@"compose" constantValues:values error:&error];
        if(kernel)pipeline[index]=[device newComputePipelineStateWithFunction:kernel error:&error];
        if(!pipeline[index])fprintf(stderr,"companion: scene compositor unavailable: %s\n",error.description.UTF8String);
    }
    return pipeline[index];
}
static id<MTLTexture> aux_scene_frame(id<MTLDevice>device,id<MTLCommandQueue>queue,id<MTLTexture>scene,id<MTLTexture>overlay,int flip,const float crop[4]) {
    if(!aux_scene_pair(scene,overlay))return nil;
    id<MTLComputePipelineState> pipeline=aux_scene_pipeline(device,flip);
    if(!pipeline)return nil;
    static id<MTLTexture> result;
    if(!result||result.width!=overlay.width||result.height!=overlay.height){MTLTextureDescriptor *d=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:overlay.width height:overlay.height mipmapped:NO];d.storageMode=MTLStorageModePrivate;d.usage=MTLTextureUsageShaderRead|MTLTextureUsageShaderWrite;result=[device newTextureWithDescriptor:d];}
    if(!result)return nil;
    AuxComposeArgs args=aux_compose_args(scene,overlay,flip,crop);
    id<MTLCommandBuffer> cb=[queue commandBuffer];id<MTLComputeCommandEncoder> e=[cb computeCommandEncoder];
    [e setComputePipelineState:pipeline];[e setTexture:scene atIndex:0];[e setTexture:overlay atIndex:1];[e setTexture:result atIndex:2];
    [e setBytes:&args length:sizeof args atIndex:0];
    [e dispatchThreads:MTLSizeMake(overlay.width,overlay.height,1) threadsPerThreadgroup:MTLSizeMake(16,16,1)];
    [e endEncoding];[cb commit];[cb waitUntilCompleted];return cb.error?nil:result;
}
void mtl_companion_config(int active,int hold) {
    pthread_mutex_lock(&aux_mu);
    if(aux_active!=!!active || aux_hold!=!!hold)++aux_generation;
    aux_active=!!active;aux_hold=active&&hold;
    if(!aux_hold)aux_held=nil;
    if(!active){if(aux_image)CGImageRelease(aux_image);aux_image=NULL;}
    pthread_mutex_unlock(&aux_mu);
}
int mtl_companion_held(void) {pthread_mutex_lock(&aux_mu);int r=aux_hold&&aux_held;pthread_mutex_unlock(&aux_mu);return r;}
CGImageRef mtl_companion_copy_frame(int64_t revision) {
    pthread_mutex_lock(&aux_mu);
    CGImageRef image=aux_image&&aux_image_revision==revision?CGImageRetain(aux_image):NULL;
    pthread_mutex_unlock(&aux_mu);
    return image;
}
static int aux_needs_copy(void) {
    pthread_mutex_lock(&aux_mu);int yes=aux_active&&((aux_hold&&!aux_held)||(aux_preview.revision>=0&&!aux_busy&&CACurrentMediaTime()>=aux_next));pthread_mutex_unlock(&aux_mu);return yes;
}
static id<MTLTexture> aux_frame(id<MTLDevice>device,id<MTLCommandQueue>queue,id<MTLTexture>src,const int crop[4],int lowerLeft,id<MTLTexture>preview,AuxPreview request) {
    pthread_mutex_lock(&aux_mu);
    int hold=aux_active&&aux_hold&&!aux_held;
    // A missing independent texture must not be replaced by the main image.
    // The lookup can also race a new request, so compare its captured identity.
    int grab=aux_active&&!aux_busy&&request.revision>=0&&(!request.serial||preview)&&
        request.revision==aux_preview.revision&&request.serial==aux_preview.serial&&
        request.flip==aux_preview.flip&&CACurrentMediaTime()>=aux_next;
    uint64_t generation=aux_generation;
    if(grab){aux_busy=1;aux_next=CACurrentMediaTime()+1.0/15.0;}
    id<MTLTexture> held=aux_hold?aux_held:nil;
    pthread_mutex_unlock(&aux_mu);
    if(!hold&&!grab)return held?:src;
    // Holding always retains the main presentation. Readback may independently
    // select an already-rendered companion target, without replacing that view.
    id<MTLTexture> capture=preview?:src;const int *region=preview?NULL:crop;
    int captureFlip=preview?request.flip:lowerLeft;
    BOOL preserveAlpha=preview!=nil;
    NSUInteger x=region?region[0]:0,y=region?region[1]:0,w=region&&region[2]>0?region[2]:capture.width,h=region&&region[3]>0?region[3]:capture.height;
    BOOL bgra=capture.pixelFormat==MTLPixelFormatBGRA8Unorm||capture.pixelFormat==MTLPixelFormatBGRA8Unorm_sRGB;
    BOOL rgba=capture.pixelFormat==MTLPixelFormatRGBA8Unorm||capture.pixelFormat==MTLPixelFormatRGBA8Unorm_sRGB;
    if((!bgra&&!rgba)||!w||!h||w*h>4096*2160||x+w>capture.width||y+h>capture.height){pthread_mutex_lock(&aux_mu);if(grab)aux_busy=0;pthread_mutex_unlock(&aux_mu);return held?:src;}
    id<MTLCommandBuffer> cb=[queue commandBuffer];id<MTLBlitCommandEncoder> e=[cb blitCommandEncoder];
    id<MTLTexture> copy=nil;
    if(hold){MTLTextureDescriptor*d=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:src.pixelFormat width:src.width height:src.height mipmapped:NO];d.usage=MTLTextureUsageShaderRead;d.storageMode=MTLStorageModePrivate;copy=[device newTextureWithDescriptor:d];
        if(copy)[e copyFromTexture:src sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0) sourceSize:MTLSizeMake(src.width,src.height,1) toTexture:copy destinationSlice:0 destinationLevel:0 destinationOrigin:MTLOriginMake(0,0,0)];}
    NSUInteger row=(w*4+255)&~255u;
    id<MTLBuffer> buffer=grab?[device newBufferWithLength:row*h options:MTLResourceStorageModeShared]:nil;
    if(buffer)[e copyFromTexture:capture sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(x,y,0) sourceSize:MTLSizeMake(w,h,1) toBuffer:buffer destinationOffset:0 destinationBytesPerRow:row destinationBytesPerImage:row*h];
    [e endEncoding];
    if(grab)[cb addCompletedHandler:^(id<MTLCommandBuffer> completed){@autoreleasepool{
        CGImageRef image=NULL;
        if(buffer&&!completed.error){
            NSMutableData *data=[NSMutableData dataWithLength:w*h*4];const uint8_t*in=(const uint8_t*)buffer.contents;uint8_t*out=(uint8_t*)data.mutableBytes;
            for(NSUInteger j=0;j<h;j++)memcpy(out+j*w*4,in+(captureFlip?h-1-j:j)*row,w*4);
            CGDataProviderRef p=CGDataProviderCreateWithCFData((__bridge CFDataRef)data);CGColorSpaceRef cs=CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
            // Independent UI targets carry premultiplied alpha. Main scene
            // captures retain the existing opaque-image contract.
            CGBitmapInfo info=bgra?(kCGBitmapByteOrder32Little|(preserveAlpha?kCGImageAlphaPremultipliedFirst:kCGImageAlphaNoneSkipFirst)):(kCGBitmapByteOrder32Big|(preserveAlpha?kCGImageAlphaPremultipliedLast:kCGImageAlphaNoneSkipLast));
            image=CGImageCreate(w,h,8,32,w*4,cs,info,p,NULL,false,kCGRenderingIntentDefault);CGColorSpaceRelease(cs);CGDataProviderRelease(p);
        }
        pthread_mutex_lock(&aux_mu);
        if(image&&generation==aux_generation&&aux_active){
            if(aux_image)CGImageRelease(aux_image);
            aux_image=image;aux_image_revision=request.revision;image=NULL;
        }
        aux_busy=0;pthread_mutex_unlock(&aux_mu);if(image)CGImageRelease(image);
    }}];
    [cb commit];
    if(hold&&copy){[cb waitUntilCompleted];if(!cb.error){pthread_mutex_lock(&aux_mu);if(generation==aux_generation&&aux_hold)aux_held=held=copy;pthread_mutex_unlock(&aux_mu);}}
    return held?:src;
}
