// Real GPU verification of expanded scene/UI composition before swapchain crop.
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#import <QuartzCore/QuartzCore.h>
#include <pthread.h>
#include <vector>
#include <cassert>
#include <cstring>
#include <thread>
#include "../../gfx/nvn/nvn_companion_frame.h"
int main(){@autoreleasepool{
    id<MTLDevice> device=MTLCreateSystemDefaultDevice();assert(device);
    id<MTLCommandQueue> queue=[device newCommandQueue];
    constexpr int w=32,h=1365,row=256;
    MTLTextureDescriptor *d=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:w height:h mipmapped:NO];d.storageMode=MTLStorageModeShared;d.usage=MTLTextureUsageShaderRead;
    id<MTLTexture> scene=[device newTextureWithDescriptor:d],ui=[device newTextureWithDescriptor:d];
    std::vector<uint8_t> a(w*h*4),b(w*h*4);
    for(int y=0;y<h;y++)for(int x=0;x<w;x++){
        auto p=&a[(y*w+x)*4];p[0]=y/6;p[1]=x*6;p[2]=40;p[3]=255;
        if(x>=16&&y>=1080){p=&b[(y*w+x)*4];p[0]=20;p[2]=100;p[3]=128;}
    }
    [scene replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:a.data() bytesPerRow:w*4];
    [ui replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:b.data() bytesPerRow:w*4];
    for(int flip=0;flip<2;flip++){
    id<MTLTexture> result=aux_scene_frame(device,queue,scene,ui,flip,NULL);assert(result&&result.width==w&&result.height==h);
    id<MTLBuffer> readback=[device newBufferWithLength:row*h options:MTLResourceStorageModeShared];
    id<MTLCommandBuffer> cb=[queue commandBuffer];id<MTLBlitCommandEncoder> e=[cb blitCommandEncoder];
    [e copyFromTexture:result sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0) sourceSize:MTLSizeMake(w,h,1) toBuffer:readback destinationOffset:0 destinationBytesPerRow:row destinationBytesPerImage:row*h];[e endEncoding];[cb commit];[cb waitUntilCompleted];assert(!cb.error);
    for(int y=0;y<h;y++)for(int x=0;x<w;x++){
        auto out=(const uint8_t*)readback.contents+y*row+x*4;int sourceY=flip?h-1-y:y;auto original=&a[(sourceY*w+x)*4];
        for(int c=0;c<3;c++){int expected=original[c];if(x>=16&&sourceY>=1080)expected=lround(original[c]*127.0/255+b[(sourceY*w+x)*4+c]);assert(abs(out[c]-expected)<=1);}assert(out[3]==255);
    }
    }
    // A right display cutout moves the UI in, while the scene still reaches
    // that edge. The inboard status pixel must survive the remap.
    mtl_companion_ui_insets(uint64_t(16384)<<32);
    mtl_companion_ui_insets_enabled(1);
    id<MTLTexture> safe=aux_scene_frame(device,queue,scene,ui,0,NULL);assert(safe);
    id<MTLBuffer> insetPixels=[device newBufferWithLength:row*h options:MTLResourceStorageModeShared];
    id<MTLCommandBuffer> insetCopy=[queue commandBuffer];id<MTLBlitCommandEncoder> insetEncoder=[insetCopy blitCommandEncoder];
    [insetEncoder copyFromTexture:safe sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
        sourceSize:MTLSizeMake(w,h,1) toBuffer:insetPixels destinationOffset:0
        destinationBytesPerRow:row destinationBytesPerImage:row*h];
    [insetEncoder endEncoding];[insetCopy commit];[insetCopy waitUntilCompleted];assert(!insetCopy.error);
    auto insetData=(const uint8_t*)insetPixels.contents;
    assert(!memcmp(insetData+(h-1)*row+(w-1)*4,a.data()+((h-1)*w+w-1)*4,4));
    assert(insetData[1145*row+20*4+2]>a[(1145*w+20)*4+2]);
    // A fade covers the original perimeter. The inset must not leave the
    // outside world bright in either texture origin, even mid-fade.
    id<MTLTexture> fade=[device newTextureWithDescriptor:d];
    for(int alpha : {128,255}){
        std::vector<uint8_t> backdrop(w*h*4);
        for(int pixel=0;pixel<w*h;pixel++)backdrop[pixel*4+3]=alpha;
        [fade replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:backdrop.data() bytesPerRow:w*4];
        for(int flip=0;flip<2;flip++){
            id<MTLTexture> dimmed=aux_scene_frame(device,queue,scene,fade,flip,NULL);assert(dimmed);
            id<MTLCommandBuffer> copy=[queue commandBuffer];id<MTLBlitCommandEncoder> read=[copy blitCommandEncoder];
            [read copyFromTexture:dimmed sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
                sourceSize:MTLSizeMake(w,h,1) toBuffer:insetPixels destinationOffset:0
                destinationBytesPerRow:row destinationBytesPerImage:row*h];
            [read endEncoding];[copy commit];[copy waitUntilCompleted];assert(!copy.error);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                int sourceY=flip?h-1-y:y;
                auto original=&a[(sourceY*w+x)*4];
                auto composed=insetData+y*row+x*4;
                for(int c=0;c<3;c++)assert(abs(composed[c]-lround(original[c]*(255-alpha)/255.0))<=1);
                assert(composed[3]==255);
            }
        }
    }
    // A foreground HUD pixel can make the corners nonuniform. Reproduce
    // the bright ring when the native fade does not report its opacity,
    // then verify the real compositor covers all four edges and the center.
    mtl_companion_ui_insets(uint64_t(8192)|(uint64_t(4096)<<16)|
        (uint64_t(12288)<<32)|(uint64_t(10240)<<48));
    auto readFade=[&](int flip){
        id<MTLTexture> dimmed=aux_scene_frame(device,queue,scene,fade,flip,NULL);assert(dimmed);
        id<MTLCommandBuffer> copy=[queue commandBuffer];id<MTLBlitCommandEncoder> read=[copy blitCommandEncoder];
        [read copyFromTexture:dimmed sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
            sourceSize:MTLSizeMake(w,h,1) toBuffer:insetPixels destinationOffset:0
            destinationBytesPerRow:row destinationBytesPerImage:row*h];
        [read endEncoding];[copy commit];[copy waitUntilCompleted];assert(!copy.error);
    };
    const int perimeter[][2]={{w/2,1},{w/2,h-2},{1,h/2},{w-2,h/2}};
    for(int alpha : {128,255}){
        std::vector<uint8_t> fadingHUD(w*h*4);
        for(int pixel=0;pixel<w*h;pixel++)fadingHUD[pixel*4+3]=alpha;
        fadingHUD[0]=32;
        [fade replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:fadingHUD.data() bytesPerRow:w*4];
        for(int flip=0;flip<2;flip++){
            mtl_companion_ui_fade(0);
            readFade(flip);
            for(auto &xy:perimeter)
                assert(insetData[xy[1]*row+xy[0]*4+2]==40);
            assert(abs(insetData[(h/2)*row+(w/2)*4+2]-lround(40*(255-alpha)/255.0))<=1);
            mtl_companion_ui_fade(float(alpha)/255.f);
            readFade(flip);
            for(auto &xy:perimeter){
                int sourceY=flip?h-1-xy[1]:xy[1];
                const auto *source=a.data()+(sourceY*w+xy[0])*4;
                const auto *pixel=insetData+xy[1]*row+xy[0]*4;
                for(int c=0;c<3;c++)assert(abs(pixel[c]-lround(source[c]*(255-alpha)/255.0))<=1);
                assert(pixel[3]==255);
            }
            assert(abs(insetData[(h/2)*row+(w/2)*4+2]-lround(40*(255-alpha)/255.0))<=1);
        }
    }
    mtl_companion_ui_fade(0);
    // A home-indicator inset belongs to the physical bottom even if the
    // game's render target has a lower-left origin. The same top HUD
    // pixel and touch are valid for both origins.
    mtl_companion_ui_insets(uint64_t(8192)<<48);
    for(int flip=0;flip<2;flip++){
        std::vector<uint8_t> hud(w*h*4);
        for(int x=10;x<=22;x++){
            for(int y=0;y<16;y++){
                auto texel=&hud[(y*w+x)*4];
                texel[1]=240;texel[3]=255;
            }
        }
        [fade replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:hud.data() bytesPerRow:w*4];
        id<MTLTexture> anchored=aux_scene_frame(device,queue,scene,fade,flip,NULL);assert(anchored);
        id<MTLCommandBuffer> copy=[queue commandBuffer];id<MTLBlitCommandEncoder> read=[copy blitCommandEncoder];
        [read copyFromTexture:anchored sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
            sourceSize:MTLSizeMake(w,h,1) toBuffer:insetPixels destinationOffset:0
            destinationBytesPerRow:row destinationBytesPerImage:row*h];
        [read endEncoding];[copy commit];[copy waitUntilCompleted];assert(!copy.error);
        const int top=5,bottom=h-1-top;
        assert(insetData[(flip?bottom:top)*row+(w/2)*4+1]==240);
        assert(insetData[(flip?top:bottom)*row+(w/2)*4+1]!=240);
        double tx,ty;
        assert(mtl_companion_ui_point(w,h,.5,double(top)/h,&tx,&ty)&&tx>=10&&tx<=22&&ty>=0&&ty<16);
        assert(!mtl_companion_ui_point(w,h,.5,double(bottom)/h,&tx,&ty));
    }
    mtl_companion_ui_insets(0);
    mtl_companion_ui_insets_enabled(0);
    // The native zoom render is sampled at the UI size. Its marker is
    // blended into the world, below the UI plane.
    d.width=16;d.height=683;
    id<MTLTexture> zoomWorld=[device newTextureWithDescriptor:d];
    std::vector<uint8_t> zoomPixels(16*683*4);
    for(int y=0;y<683;y++)for(int x=0;x<16;x++){
        auto p=&zoomPixels[(y*16+x)*4];p[0]=x*10;p[1]=y/3;p[2]=30;p[3]=255;
    }
    [zoomWorld replaceRegion:MTLRegionMake2D(0,0,16,683) mipmapLevel:0 withBytes:zoomPixels.data() bytesPerRow:64];
    assert(!aux_scene_frame(device,queue,zoomWorld,ui,1,NULL));
    mtl_companion_scaled_scene_enabled(1);
    constexpr uint64_t markerRect=uint64_t(16384)|(uint64_t(13107)<<16)|(uint64_t(49152)<<32)|(uint64_t(26214)<<48);
    for(int state : {-1,1}){
        mtl_companion_world_marker(markerRect,state,255);
        id<MTLTexture> zoomed=aux_scene_frame(device,queue,zoomWorld,ui,1,NULL);
        assert(zoomed&&zoomed.width==w&&zoomed.height==h);
        id<MTLBuffer> zoomBuffer=[device newBufferWithLength:row*h options:MTLResourceStorageModeShared];
        id<MTLCommandBuffer> copy=[queue commandBuffer];id<MTLBlitCommandEncoder> blit=[copy blitCommandEncoder];
        [blit copyFromTexture:zoomed sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
            sourceSize:MTLSizeMake(w,h,1) toBuffer:zoomBuffer destinationOffset:0
            destinationBytesPerRow:row destinationBytesPerImage:row*h];
        [blit endEncoding];[copy commit];[copy waitUntilCompleted];assert(!copy.error);
        auto zoomData=static_cast<const uint8_t*>(zoomBuffer.contents);
        assert(!memcmp(zoomData+1290*row+30*4,&zoomPixels[((682-int(1290*683.0/h))*16+15)*4],4));
        // The original native surface has a lower-left origin. A marker
        // near its top belongs near the bottom of this intermediate texture.
        assert(!memcmp(zoomData+420*row+16*4,&zoomPixels[((682-int(420*683.0/h))*16+8)*4],4));
        auto inside=zoomData+950*row+16*4;
        assert(state<0?inside[0]>94&&inside[1]<75:inside[0]<90&&inside[1]>78);
        auto stroke=zoomData+950*row+8*4;
        assert(state<0?stroke[0]>97&&stroke[1]<48:stroke[1]>78&&stroke[0]<57);
    }
    mtl_companion_world_marker(0,0,0);
    // An off-center crop changes only the source world pixels. The UI
    // stays registered to its own original coordinates in both origins.
    const float cameraCrop[]={.25f,.125f,.5f,.5f};
    for(int flip=0;flip<2;flip++){
        id<MTLTexture> live=aux_scene_frame(device,queue,scene,ui,flip,cameraCrop);
        assert(live);
        id<MTLBuffer> buffer=[device newBufferWithLength:row*h options:MTLResourceStorageModeShared];
        id<MTLCommandBuffer> copy=[queue commandBuffer];id<MTLBlitCommandEncoder> blit=[copy blitCommandEncoder];
        [blit copyFromTexture:live sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0)
            sourceSize:MTLSizeMake(w,h,1) toBuffer:buffer destinationOffset:0
            destinationBytesPerRow:row destinationBytesPerImage:row*h];
        [blit endEncoding];[copy commit];[copy waitUntilCompleted];assert(!copy.error);
        const auto pixels=static_cast<const uint8_t*>(buffer.contents);
        const int x=20,y=flip?65:1300,rawY=flip?h-1-y:y;
        const int wx=int(.25f*w+x*.5f), wy=flip?h-1-int(.375f*h+y*.5f):int(.125f*h+y*.5f);
        const auto original=&a[(wy*w+wx)*4],overlay=&b[(rawY*w+x)*4];
        assert(overlay[3]==128);
        for(int c=0;c<3;c++)assert(abs(pixels[y*row+x*4+c]-lround(original[c]*127.0/255+overlay[c]))<=1);
    }
    mtl_companion_scaled_scene_enabled(0);
    d.width=w;d.height=h;
    mtl_companion_aspect(92160);
    mtl_companion_scene(101,102,1);
    AuxScene first=aux_scene_sources();assert(first.scene==101&&first.overlay==102&&first.flip);
    id<MTLTexture> full=aux_scene_frame(device,queue,scene,ui,first.flip,NULL);
    assert(aux_scene_handoff(first,full)==full);
    mtl_companion_scene(0,0,0);
    AuxScene loading=aux_scene_sources();assert(!loading.scene&&!loading.overlay&&!loading.flip);
    assert(aux_scene_handoff(loading,nil)==full);
    mtl_companion_scene(201,202,1);
    assert(aux_scene_handoff(aux_scene_sources(),nil)==full); // New IDs, GPU textures not available yet.
    mtl_companion_camera_scene(301,302,.25f,.125f,.5f,.5f);
    auto live=aux_scene_sources();
    assert(live.scene==301&&live.overlay==302&&live.epoch==first.epoch&&live.world[0]==.25f);
    mtl_companion_scene(401,402,1);
    assert(aux_scene_sources().scene==301);
    mtl_companion_camera_scene(0,0,0,0,1,1);
    assert(aux_scene_sources().scene==401&&aux_scene_sources().world[2]==0);
    mtl_companion_camera_scene(501,502,.25f,.125f,.5f,.5f);
    mtl_companion_aspect(131072);
    assert(!aux_scene_handoff(first,full)&&!aux_scene_handoff(aux_scene_sources(),nil));
    assert(!aux_scene_sources().scene);
    assert(aux_scene_handoff(aux_scene_sources(),full)==full);
    mtl_companion_aspect(0);
    assert(!aux_scene_handoff(aux_scene_sources(),nil));
    assert(!aux_scene_frame(device,queue,scene,nil,0,NULL));
    // An independent companion source must not replace the main frame, even
    // when the latter is retained for an interactive menu.
    auto capture=[&](int hold,id<MTLTexture> preview,int origin,const int *crop,int64_t revision=0,uint64_t serial=0){
        mtl_companion_config(1,hold);
        mtl_companion_preview(serial,origin,revision);
        {pthread_mutex_lock(&aux_mu);aux_next=0;pthread_mutex_unlock(&aux_mu);}
        id<MTLTexture> shown=aux_frame(device,queue,scene,crop,0,preview,aux_preview_source());
        double deadline=CACurrentMediaTime()+5;
        for(;;){pthread_mutex_lock(&aux_mu);int busy=aux_busy;pthread_mutex_unlock(&aux_mu);if(!busy)break;assert(CACurrentMediaTime()<deadline);std::this_thread::yield();}
        return shown;
    };
    assert(capture(0,ui,1,nullptr)==scene);
    CGImageRef image=mtl_companion_copy_frame(0);assert(image&&CGImageGetWidth(image)==w&&CGImageGetHeight(image)==h);
    assert(CGImageGetAlphaInfo(image)==kCGImageAlphaPremultipliedLast);
    CFDataRef pixels=CGDataProviderCopyData(CGImageGetDataProvider(image));
    assert(!memcmp(CFDataGetBytePtr(pixels),b.data()+(h-1)*w*4,w*4));CFRelease(pixels);CGImageRelease(image);
    id<MTLTexture> held=capture(1,ui,0,nullptr);assert(held&&held!=scene&&mtl_companion_held());
    id<MTLBuffer> retained=[device newBufferWithLength:row*h options:MTLResourceStorageModeShared];
    id<MTLCommandBuffer> cb=[queue commandBuffer];id<MTLBlitCommandEncoder> e=[cb blitCommandEncoder];
    [e copyFromTexture:held sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0) sourceSize:MTLSizeMake(w,h,1) toBuffer:retained destinationOffset:0 destinationBytesPerRow:row destinationBytesPerImage:row*h];[e endEncoding];[cb commit];[cb waitUntilCompleted];assert(!cb.error);
    for(int y=0;y<h;y++)assert(!memcmp((uint8_t*)retained.contents+y*row,a.data()+y*w*4,w*4));
    image=mtl_companion_copy_frame(0);pixels=CGDataProviderCopyData(CGImageGetDataProvider(image));assert(!memcmp(CFDataGetBytePtr(pixels),b.data(),w*4));CFRelease(pixels);CGImageRelease(image);
    auto compositePixel=[&](CGImageRef source,int x,int y,const uint8_t expected[4]){
        uint8_t out[4]={80,48,30,255};CGColorSpaceRef color=CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
        CGContextRef context=CGBitmapContextCreate(out,1,1,8,4,color,kCGBitmapByteOrder32Big|kCGImageAlphaPremultipliedLast);assert(context);
        CGImageRef one=CGImageCreateWithImageInRect(source,CGRectMake(x,y,1,1));assert(one);
        CGContextSetInterpolationQuality(context,kCGInterpolationNone);CGContextDrawImage(context,CGRectMake(0,0,1,1),one);
        for(int channel=0;channel<4;channel++)assert(abs(out[channel]-expected[channel])<=1);
        CGImageRelease(one);CGContextRelease(context);CGColorSpaceRelease(color);
    };
    image=mtl_companion_copy_frame(0);
    const uint8_t wood[]={80,48,30,255},halfRGBA[]={60,24,115,255},halfBGRA[]={140,24,35,255};
    compositePixel(image,0,0,wood);compositePixel(image,16,1080,halfRGBA);CGImageRelease(image);
    MTLTextureDescriptor *bgraDescriptor=[d copy];bgraDescriptor.pixelFormat=MTLPixelFormatBGRA8Unorm;
    id<MTLTexture> bgra=[device newTextureWithDescriptor:bgraDescriptor];
    [bgra replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:0 withBytes:b.data() bytesPerRow:w*4];
    capture(0,bgra,0,nullptr);image=mtl_companion_copy_frame(0);assert(CGImageGetAlphaInfo(image)==kCGImageAlphaPremultipliedFirst);
    compositePixel(image,0,0,wood);compositePixel(image,16,1080,halfBGRA);CGImageRelease(image);
    int crop[4]={4,1080,16,285};assert(capture(0,nil,0,crop)==scene&&!mtl_companion_held());
    image=mtl_companion_copy_frame(0);assert(CGImageGetWidth(image)==16&&CGImageGetHeight(image)==285);assert(CGImageGetAlphaInfo(image)==kCGImageAlphaNoneSkipLast);pixels=CGDataProviderCopyData(CGImageGetDataProvider(image));assert(!memcmp(CFDataGetBytePtr(pixels),a.data()+(1080*w+4)*4,16*4));CFRelease(pixels);CGImageRelease(image);
    capture(0,ui,1,nullptr,1,103);
    AuxPreview request=aux_preview_source();assert(request.serial==103&&request.flip&&request.revision==1);
    image=mtl_companion_copy_frame(1);assert(image&&!mtl_companion_copy_frame(0));
    held=capture(1,nil,0,nullptr,-1);
    assert(held!=scene&&mtl_companion_held()&&!mtl_companion_copy_frame(-1));
    capture(1,nil,0,nullptr,2,103);assert(!mtl_companion_copy_frame(2));
    CGImageRef retainedImage=mtl_companion_copy_frame(1);assert(retainedImage==image);
    CGImageRelease(retainedImage);CGImageRelease(image);
    capture(1,ui,0,nullptr,2,103);image=mtl_companion_copy_frame(2);
    assert(image&&!mtl_companion_copy_frame(1));CGImageRelease(image);
    mtl_companion_config(0,0);assert(!mtl_companion_copy_frame(2)&&!mtl_companion_held());
    puts("companion scene: real GPU premultiplied UI, inset fades, exact world pixels, target handoff and aspect retirement passed");
    puts("companion preview: independent readback, retained main frame, origins, default crop and cleanup passed");
    puts("companion alpha: RGBA/BGRA premultiplied previews preserve wood through transparent pixels and blend original shadows; default captures remain opaque");
}}
