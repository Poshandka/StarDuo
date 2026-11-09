// Exercise the shared presentation shader on an actual Metal device.
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#include "../../gfx/nvn/nvn_present_msl.h"
#include <cassert>
#include <vector>
#include <cstring>
int main(){@autoreleasepool{
    id<MTLDevice> device=MTLCreateSystemDefaultDevice();if(!device){puts("ambient Metal: no device; skipped");return 0;}
    NSError *error=nil;id<MTLLibrary> library=[device newLibraryWithSource:@(dm_present_msl) options:nil error:&error];assert(library&&!error);
    MTLRenderPipelineDescriptor *pipeline=[MTLRenderPipelineDescriptor new];pipeline.vertexFunction=[library newFunctionWithName:@"vs"];pipeline.colorAttachments[0].pixelFormat=MTLPixelFormatRGBA8Unorm;
    pipeline.fragmentFunction=[library newFunctionWithName:@"fs"];id<MTLRenderPipelineState> foreground=[device newRenderPipelineStateWithDescriptor:pipeline error:&error];assert(foreground);
    pipeline.fragmentFunction=[library newFunctionWithName:@"ambient_fs"];id<MTLRenderPipelineState> ambient=[device newRenderPipelineStateWithDescriptor:pipeline error:&error];assert(ambient);
    std::vector<uint8_t> pixels(64*40*4,0);
    for(int y=8;y<32;y++)for(int x=8;x<56;x++){
        uint8_t *p=pixels.data()+(y*64+x)*4;p[3]=255;
        if(y==8)p[1]=180;else if(y==31)p[2]=180;else {p[0]=180;p[1]=p[2]=20;}
    }
    MTLTextureDescriptor *s=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:64 height:40 mipmapped:NO];s.storageMode=MTLStorageModeShared;s.usage=MTLTextureUsageShaderRead;
    id<MTLTexture> source=[device newTextureWithDescriptor:s];[source replaceRegion:MTLRegionMake2D(0,0,64,40) mipmapLevel:0 withBytes:pixels.data() bytesPerRow:256];
    MTLTextureDescriptor *o=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:120 height:120 mipmapped:NO];o.storageMode=MTLStorageModePrivate;o.usage=MTLTextureUsageRenderTarget;
    id<MTLTexture> output=[device newTextureWithDescriptor:o];id<MTLBuffer> result=[device newBufferWithLength:512*120 options:MTLResourceStorageModeShared];
    MTLSamplerDescriptor *sd=[MTLSamplerDescriptor new];sd.minFilter=sd.magFilter=MTLSamplerMinMagFilterNearest;id<MTLSamplerState> sampler=[device newSamplerStateWithDescriptor:sd];id<MTLCommandQueue> queue=[device newCommandQueue];
    for(int flip=0;flip<2;flip++){
        float uv[12]={8.f/64,8.f/40,48.f/64,24.f/40,8.5f/64,8.5f/40,55.5f/64,31.5f/40,0,30,120,60};
        if(flip){uv[1]+=uv[3];uv[3]=-uv[3];}
        MTLRenderPassDescriptor *pass=[MTLRenderPassDescriptor renderPassDescriptor];pass.colorAttachments[0].texture=output;pass.colorAttachments[0].loadAction=MTLLoadActionClear;pass.colorAttachments[0].storeAction=MTLStoreActionStore;
        id<MTLCommandBuffer> cb=[queue commandBuffer];id<MTLRenderCommandEncoder> e=[cb renderCommandEncoderWithDescriptor:pass];
        [e setFragmentBytes:uv length:sizeof uv atIndex:0];[e setFragmentTexture:source atIndex:0];[e setFragmentSamplerState:sampler atIndex:0];
        [e setViewport:(MTLViewport){0,0,120,120,0,1}];[e setRenderPipelineState:ambient];[e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];
        [e setViewport:(MTLViewport){0,30,120,60,0,1}];[e setRenderPipelineState:foreground];[e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];[e endEncoding];
        id<MTLBlitCommandEncoder> blit=[cb blitCommandEncoder];[blit copyFromTexture:output sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0,0,0) sourceSize:MTLSizeMake(120,120,1) toBuffer:result destinationOffset:0 destinationBytesPerRow:512 destinationBytesPerImage:512*120];[blit endEncoding];[cb commit];[cb waitUntilCompleted];assert(!cb.error);
        const uint8_t *b=(const uint8_t*)result.contents;
        for(int y=0;y<120;y++)if(y<30||y>=90)for(int x=0;x<120;x++){
            const uint8_t *p=b+y*512+x*4;int channel=((y<30)^flip)?1:2;
            assert(p[0]<=1&&p[channel]>=170&&p[3]==255); // No central red scene or black crop padding in a band.
        }
        for(int x=0;x<120;x++)for(int k=0;k<3;k++)assert(abs(b[29*512+x*4+k]-b[30*512+x*4+k])<=1);
        const uint8_t *middle=b+60*512+60*4;assert(middle[0]==180&&middle[1]==20&&middle[2]==20);
    }
    puts("ambient Metal: real GPU crop clamp, continuous seam, original foreground, no repeated centre and both origins passed");
}}
