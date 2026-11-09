// Classic Metal replay for Simulator. Its GPU has neither Metal 4 nor shared
// no-copy guest pools. Snapshot buffers and use real argument encoders instead.
// Unsupported replay features stop explicitly; they must not silently lose work.
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#import <QuartzCore/CAMetalLayer.h>
#import <ImageIO/ImageIO.h>
#include <stdatomic.h>
#include <pthread.h>
#include <unistd.h>
#include <time.h>
#include <math.h>
#include "nvn_mtl.h"
#include "nvn_obj.h"
#include "nvn_refl.h"
#include "nvn_primitive.h"
#include "nvn_timestamp.h"
#include "dmsh_chain.h"
#include "../tex/nvn_fmt_mtl.h"
#include "../tex/nvn_deswizzle.h"
#include "../../host/front.h"
#include "../../host/dm.h"
#include "../../host/present_layout.h"
#include "nvn_present_msl.h"
#include "nvn_companion_frame.h"
#define SLOG(...) do { fprintf(stderr,"[dm] [nvn-sim] " __VA_ARGS__); fputc('\n',stderr); } while(0)
#define SDIE(...) do { SLOG("FATAL " __VA_ARGS__); abort(); } while(0)

@interface DmSimTexture : NSObject { @public tex_t desc; id<MTLTexture> texture; BOOL dirty, owned; } @end
@implementation DmSimTexture @end
@interface DmSimRegistration : NSObject { @public tex_t desc; view_t view; BOOL hasView; } @end
@implementation DmSimRegistration @end
@interface DmSimBufferSnapshot : NSObject { @public uint64_t address,size; id<MTLBuffer> buffer; } @end
@implementation DmSimBufferSnapshot @end
@interface DmSimShader : NSObject { @public nvn_refl rf; id<MTLFunction> function; id<MTLArgumentEncoder> encoder; id<MTLBuffer> constants; NSString *key; } @end
@implementation DmSimShader
- (void)dealloc { free(rf.c1); }
@end

static id<MTLDevice> simDevice;
static id<MTLCommandQueue> simQueue;
static id<MTLCommandBuffer> simCommands;
static id<MTLRenderCommandEncoder> simEncoder;
static NSObject *simRegistryLock;
static NSMutableDictionary *simTextures,*simRegistrations,*simSamplers,*simShaders,*simPipelines,*simDepthStates,*simSnapshots,*simShaderMap,*simPools,*simCodeSnapshots;
static NSMutableArray<dispatch_block_t> *simPost;
static id<MTLBuffer> simZero,simSupport;
static id<MTLBuffer> simArguments;
static NSUInteger simArgumentCursor;
static id<MTLTexture> simDummyTexture;
static id<MTLSamplerState> simDummySampler;
static uint64_t simFence,simCompleted,simPresents,simPasses,simDraws,simArgs,simUploads,simUploadBytes,simLibs,simPsos,simFrame;
static int simDepthZero,simLowerLeft=1,simLastError,simDiscard;
static double simPresentTimes[256];
int g_dm_present_link;
void *objc_autoreleasePoolPush(void);
void objc_autoreleasePoolPop(void *);
static void *simSubmitPool;
static struct {
    p_set_rt rt; BOOL hasRT,hasViewport,hasScissor;
    MTLViewport viewport; p_scissor scissor;
    BOOL clearColor[8],clearDepth,clearStencil; MTLClearColor colors[8]; double depth; uint32_t stencil;
    const prog_t *program[6]; va_st attributes[16]; vs_st streams[16]; NVNbufferRange vertices[16];
    p_bind_buf uniforms[6][16],storage[6][32]; uint64_t textures[6][256],samplers[6][128],images[6][32];
    blend_st blend[8]; color_st color; chmask_st mask; ms_st ms; poly_st polygon; ds_st ds;
    uint32_t stencilRead[2],stencilWrite[2],stencilRef[2]; float blendColor[4]; p_poly_offset offset;
    int textureBase,samplerBase; int64_t rowStride,imageStride;
    uint32_t viewportSwizzle; BOOL rasterDiscard;
} SS;

static void sim_end_pass(void);
static void sim_flush_pass(void);
void mtl_init(void) {
    static dispatch_once_t once; dispatch_once(&once, ^{
        simDevice=MTLCreateSystemDefaultDevice(); if(!simDevice)SDIE("no Metal device");
        simQueue=[simDevice newCommandQueue]; simRegistryLock=[NSObject new];
        simTextures=[NSMutableDictionary new];simRegistrations=[NSMutableDictionary new];simSamplers=[NSMutableDictionary new];
        simShaders=[NSMutableDictionary new];simPipelines=[NSMutableDictionary new];simDepthStates=[NSMutableDictionary new];
        simPools=[NSMutableDictionary new];simShaderMap=[NSMutableDictionary new];simCodeSnapshots=[NSMutableDictionary new];
        simZero=[simDevice newBufferWithLength:65536 options:MTLResourceStorageModeShared];
        simSupport=[simDevice newBufferWithLength:65536 options:MTLResourceStorageModeShared];
        MTLSamplerDescriptor *sampler=[MTLSamplerDescriptor new];sampler.supportArgumentBuffers=YES;
        simDummySampler=[simDevice newSamplerStateWithDescriptor:sampler];
        MTLTextureDescriptor *dummy=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA8Unorm width:1 height:1 mipmapped:NO];dummy.storageMode=MTLStorageModeShared;dummy.usage=MTLTextureUsageShaderRead;
        simDummyTexture=[simDevice newTextureWithDescriptor:dummy];uint32_t pixel=0;[simDummyTexture replaceRegion:MTLRegionMake2D(0,0,1,1) mipmapLevel:0 withBytes:&pixel bytesPerRow:4];
        for(int i=0;i<73;i++)*(float*)((uint8_t*)simSupport.contents+192+16*i)=1;
        NSString *map=@(getenv("DM_NVN_SHMAP")?:"");
        NSString *text=[NSString stringWithContentsOfFile:map encoding:NSUTF8StringEncoding error:nil];
        for(NSString *line in [text componentsSeparatedByString:@"\n"]){NSArray *c=[line componentsSeparatedByString:@"\t"];if(c.count>=4 && ![line hasPrefix:@"#"] && [c[3] length]==16)simShaderMap[c[3]]=c[2];}
        for(int i=0;i<8;i++)SS.blend[i]=(blend_st){i,2,1,2,1,1,1};
        SS.mask.mask=UINT32_MAX;SS.ds=(ds_st){0,1,2,0,8,8,1,1,1,1,1,1};
        SS.polygon=(poly_st){0,1,0,0};SS.viewport.zfar=1;
        SS.stencilRead[0]=SS.stencilRead[1]=SS.stencilWrite[0]=SS.stencilWrite[1]=255;
        SLOG("classic Metal simulator backend: %s; copied guest buffers, encoded argument buffers",simDevice.name.UTF8String);
    });
}
void *mtl_device(void){mtl_init();return (__bridge void*)simDevice;}
void *mtl_device_classic(void){return mtl_device();}
void mtl_pool_add(const void *mem,uint64_t size){mtl_init();@synchronized(simRegistryLock){simPools[@((uintptr_t)mem)]=@(size);}}
void mtl_pool_del(const void *mem){@synchronized(simRegistryLock){uint64_t start=(uintptr_t)mem,size=[simPools[@(start)]unsignedLongLongValue];for(NSString*k in simCodeSnapshots.allKeys){DmSimBufferSnapshot*s=simCodeSnapshots[k];if(s->address>=start&&s->address<start+size)[simCodeSnapshots removeObjectForKey:k];}[simPools removeObjectForKey:@(start)];}}
void mtl_alias_drop_pool(const void *pool){(void)pool;}
static id<MTLBuffer> sim_snapshot(uint64_t address,uint64_t size){
    if(!address||!size)return simZero;
    if(size>256u*1024*1024)SDIE("oversized buffer snapshot %llu",(unsigned long long)size);
    NSString *key=[NSString stringWithFormat:@"%llx:%llu",address,size];DmSimBufferSnapshot*s=simSnapshots[key];
    if(!s){s=[DmSimBufferSnapshot new];s->address=address;s->size=size;s->buffer=[simDevice newBufferWithBytes:(const void*)(uintptr_t)address length:(NSUInteger)size options:MTLResourceStorageModeShared];if(!s->buffer)SDIE("buffer snapshot failed");if(simSnapshots)simSnapshots[key]=s;}
    return s->buffer;
}
static void sim_invalidate(uint64_t address,uint64_t size){for(NSString*k in simSnapshots.allKeys){DmSimBufferSnapshot*s=simSnapshots[k];if(address<s->address+s->size&&s->address<address+size)[simSnapshots removeObjectForKey:k];}}
int mtl_addr(uint64_t addr,uint64_t len,void **buf,uint64_t *off){mtl_init();if(!len||addr+len<addr)return 0;@synchronized(simRegistryLock){BOOL mapped=NO;for(NSNumber*k in simPools){uint64_t start=k.unsignedLongLongValue,size=[simPools[k]unsignedLongLongValue];if(addr>=start&&addr+len<=start+size){mapped=YES;break;}}if(!mapped)return 0;NSString*k=[NSString stringWithFormat:@"%llx:%llu",addr,len];DmSimBufferSnapshot*s=simCodeSnapshots[k];if(!s){s=[DmSimBufferSnapshot new];s->address=addr;s->size=len;s->buffer=[simDevice newBufferWithBytes:(const void*)(uintptr_t)addr length:len options:MTLResourceStorageModeShared];simCodeSnapshots[k]=s;}if(buf)*buf=(__bridge void*)s->buffer;if(off)*off=0;return s->buffer!=nil;}}
void mtl_sub_begin(void){
    mtl_init();
    if(simCommands)SDIE("nested submission");
    simSubmitPool=objc_autoreleasePoolPush();
    simCommands=[simQueue commandBuffer];
    simSnapshots=[NSMutableDictionary new];
    simPost=[NSMutableArray new];
    // The previous submission has completed. Draws within this submission
    // each need a distinct slice because their bindings can differ.
    simArgumentCursor=0;
}
uint64_t mtl_sub_commit(void){
    sim_flush_pass();uint64_t fence=++simFence;id<MTLCommandBuffer> cb=simCommands;
    if(cb){[cb commit];[cb waitUntilCompleted];if(cb.error){simLastError=1;SDIE("GPU command error: %s",cb.error.description.UTF8String);}}
    for(dispatch_block_t block in simPost)block();simCompleted=fence;simCommands=nil;simSnapshots=nil;simPost=nil;void*pool=simSubmitPool;simSubmitPool=NULL;if(pool)objc_autoreleasePoolPop(pool);return fence;
}
uint64_t mtl_last_fence(void){return simFence;}
int mtl_last_commit_error(void){return simLastError;}
int mtl_wait(uint64_t fence,uint64_t timeout){(void)timeout;return fence<=simCompleted;}
int mtl_wait_acq(uint64_t fence,uint64_t timeout){return mtl_wait(fence,timeout);}
void mtl_finish(void){if(simCommands)mtl_sub_commit();}
void mtl_drain(void){mtl_finish();id<MTLCommandBuffer>b=[simQueue commandBuffer];[b commit];[b waitUntilCompleted];}
void mtl_sub_update(const void *data,uint64_t dst,uint64_t size){memcpy((void*)(uintptr_t)dst,data,size);sim_invalidate(dst,size);}
void mtl_sub_copy(uint64_t src,uint64_t dst,uint64_t size){memmove((void*)(uintptr_t)dst,(void*)(uintptr_t)src,size);sim_invalidate(dst,size);}
void mtl_sub_fill(uint64_t dst,uint64_t size,uint32_t value){for(uint64_t i=0;i+4<=size;i+=4)memcpy((uint8_t*)(uintptr_t)dst+i,&value,4);sim_invalidate(dst,size);}
void mtl_sub_event(volatile uint32_t *value,uint32_t mode,uint32_t n){[simPost addObject:^{if(mode)*value+=n;else *value=n;}];}
void mtl_sub_counter(uint64_t address,uint32_t type){[simPost addObject:^{uint64_t ticks=nvn_timestamp_from_ns(guest_ns());uint64_t v[2]={type==0||type==16?ticks:0,ticks};memcpy((void*)(uintptr_t)address,v,16);}];}

void mtl_tex_init(const tex_t *t){mtl_init();@synchronized(simRegistryLock){DmSimTexture *s=[DmSimTexture new];s->desc=*t;s->dirty=YES;simTextures[@(t->serial)]=s;}}
void mtl_tex_release(tex_t *t){@synchronized(simRegistryLock){[simTextures removeObjectForKey:@(t->serial)];}}
void mtl_tex_cpu_written(const tex_t *t){@synchronized(simRegistryLock){DmSimTexture*s=simTextures[@(t->serial)];if(s){s->dirty=YES;s->owned=NO;}}}
int mtl_tex_gpu_owned(uint64_t serial){@synchronized(simRegistryLock){DmSimTexture*s=simTextures[@(serial)];return s&&s->owned;}}
void mtl_reg_tex(int n,const tex_t*t,const view_t*v){mtl_init();DmSimRegistration*r=[DmSimRegistration new];r->desc=*t;if(v){r->view=*v;r->hasView=YES;}@synchronized(simRegistryLock){simRegistrations[@(n)]=r;}}
void mtl_reg_image(int n,const tex_t*t,const view_t*v){mtl_reg_tex(n,t,v);}
static id<MTLTexture> sim_texture(const tex_t *t,BOOL renderTarget){
    if(!t)return nil;DmSimTexture *s;@synchronized(simRegistryLock){s=simTextures[@(t->serial)];if(!s){s=[DmSimTexture new];s->desc=*t;s->dirty=YES;simTextures[@(t->serial)]=s;}}
    if(!s->texture){
        uint32_t pf=0;if(!nvn_fmt_to_mtl(t->d.format,&pf,NULL))SDIE("texture format %#x unsupported",t->d.format);
        if(t->d.target!=NVN_TEXTURE_TARGET_2D && t->d.target!=NVN_TEXTURE_TARGET_2D_ARRAY)SDIE("texture target %d unsupported",t->d.target);
        if(t->d.samples>1)SDIE("multisample textures not implemented in simulator replay");
        MTLTextureDescriptor*d=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:(MTLPixelFormat)pf width:t->d.width height:MAX(t->d.height,1) mipmapped:NO];
        d.mipmapLevelCount=MAX(t->d.levels,1);d.storageMode=t->d.format>=0x31&&t->d.format<=0x36?MTLStorageModePrivate:MTLStorageModeShared;d.usage=MTLTextureUsageShaderRead|MTLTextureUsagePixelFormatView;
        if(t->d.format<0x41||t->d.format>0x50)d.usage|=MTLTextureUsageRenderTarget;
        if(t->d.target==NVN_TEXTURE_TARGET_2D_ARRAY){d.textureType=MTLTextureType2DArray;d.arrayLength=MAX(t->d.depth,1);}
        s->texture=[simDevice newTextureWithDescriptor:d];if(!s->texture)SDIE("cannot create texture %ux%u format %#x",t->d.width,t->d.height,t->d.format);
    }
    if(renderTarget){s->owned=YES;s->dirty=NO;return s->texture;}
    if(s->dirty&&!s->owned&&t->mem){
        int bw=1,bh=1;int bytes=nvn_fmt_bpb(t->d.format,&bw,&bh);
        for(unsigned layer=0;layer<MAX(t->L.layers,1);layer++)for(unsigned level=0;level<MAX(t->d.levels,1);level++){
            unsigned w=MAX(t->d.width>>level,1),h=MAX(t->d.height>>level,1);size_t row=((w+bw-1)/bw)*bytes,size=row*((h+bh-1)/bh);
            void *linear=malloc(size);if(nvn_deswizzle(&t->d,level,layer,t->mem,linear,row))SDIE("texture deswizzle failed");
            [s->texture replaceRegion:MTLRegionMake2D(0,0,w,h) mipmapLevel:level slice:layer withBytes:linear bytesPerRow:row bytesPerImage:size];free(linear);simUploadBytes+=size;
        }s->dirty=NO;simUploads++;
    }return s->texture;
}
static id<MTLTexture> sim_texture_id(int tid){
    DmSimRegistration*r;@synchronized(simRegistryLock){r=simRegistrations[@(tid)];}if(!r)return simDummyTexture;
    id<MTLTexture> t=sim_texture(&r->desc,NO);if(!r->hasView)return t;
    view_t*v=&r->view;NSUInteger level=v->set_levels?v->base_level:0,count=v->set_levels?MAX(v->nlevels,1):t.mipmapLevelCount-level;
    NSUInteger slice=v->set_layers?v->min_layer:0,layers=v->set_layers?MAX(v->nlayers,1):t.arrayLength-slice;
    if(!level&&!slice&&count==t.mipmapLevelCount&&layers==t.arrayLength&&!v->set_format&&!v->set_swizzle&&!r->desc.set_swz)return t;
    uint32_t pf=(uint32_t)t.pixelFormat;if(v->set_format)nvn_fmt_to_mtl(v->format,&pf,NULL);
    uint8_t sw[4]={2,3,4,5};if(r->desc.set_swz)for(int i=0;i<4;i++)sw[i]=(r->desc.swz>>(3*i))&7;if(v->set_swizzle)memcpy(sw,v->swz,4);
    return [t newTextureViewWithPixelFormat:(MTLPixelFormat)pf textureType:t.textureType levels:NSMakeRange(level,count) slices:NSMakeRange(slice,layers) swizzle:MTLTextureSwizzleChannelsMake(sw[0],sw[1],sw[2],sw[3])];
}
static MTLSamplerAddressMode sim_wrap(int w){switch(w){case 0:case 7:return MTLSamplerAddressModeClampToEdge;case 1:return MTLSamplerAddressModeRepeat;case 2:case 3:return MTLSamplerAddressModeMirrorClampToEdge;case 4:case 5:return MTLSamplerAddressModeClampToBorderColor;case 6:return MTLSamplerAddressModeMirrorRepeat;}return MTLSamplerAddressModeClampToEdge;}
void mtl_reg_samp(int n,const samp_par*p){
    mtl_init();MTLSamplerDescriptor*d=[MTLSamplerDescriptor new];d.supportArgumentBuffers=YES;d.magFilter=p->magf?1:0;d.minFilter=(p->minf&1)?1:0;d.mipFilter=p->minf<2?0:p->minf<4?1:2;
    d.sAddressMode=sim_wrap(p->ws);d.tAddressMode=sim_wrap(p->wt);d.rAddressMode=sim_wrap(p->wr);d.lodMinClamp=MAX(p->lod_min,0);d.lodMaxClamp=MAX(p->lod_max,d.lodMinClamp);
    if(p->cmp_mode)d.compareFunction=(MTLCompareFunction)(p->cmp_func-1);d.maxAnisotropy=MAX(1,MIN(16,(int)p->aniso));
    id s=[simDevice newSamplerStateWithDescriptor:d];if(!s)SDIE("sampler creation failed");@synchronized(simRegistryLock){simSamplers[@(n)]=s;}
}
static id<MTLSamplerState> sim_sampler(int sid){@synchronized(simRegistryLock){return simSamplers[@(sid)]?:simDummySampler;}}
static DmSimShader *sim_shader(const prog_t *program,int stage){
    if(!program)return nil;
    for(unsigned i=0;i<program->nstage;i++){
        uint8_t h[8];if(!prog_key(program,i,h))continue;
        NSString*k=[NSString stringWithFormat:@"%02x%02x%02x%02x%02x%02x%02x%02x",h[0],h[1],h[2],h[3],h[4],h[5],h[6],h[7]];
        NSString*kind=simShaderMap[k];int st=[kind isEqual:@"vertex"]?0:[kind isEqual:@"pixel"]?1:[kind isEqual:@"compute"]?5:-1;if(st!=stage)continue;
        NSString*cache=[k stringByAppendingFormat:@":%d",simDepthZero];DmSimShader*s=simShaders[cache];if(s)return s;
        NSString*dir=@(getenv("DM_MSL_DIR")?:"");NSString*base=[dir stringByAppendingPathComponent:[k stringByAppendingString:@"_b"]];
        NSDictionary*j=[NSJSONSerialization JSONObjectWithData:[NSData dataWithContentsOfFile:[base stringByAppendingPathExtension:@"json"]] options:0 error:nil];
        if(![j[@"chain"]isEqual:@DMSH_CHAIN])SDIE("shader %s has an incompatible translation chain",k.UTF8String);
        NSError*error=nil;id<MTLLibrary>lib=[simDevice newLibraryWithURL:[NSURL fileURLWithPath:[base stringByAppendingPathExtension:@"metallib"]] error:&error];
        if(!lib||!j)SDIE("shader %s failed: %s",k.UTF8String,error.description.UTF8String);
        s=[DmSimShader new];char why[256];if(nvn_refl_from_json(j,&s->rf,why,sizeof why))SDIE("shader reflection %s: %s",k.UTF8String,why);
        NSString*entry=stage==0&&simDepthZero&&j[@"entry_z"]?j[@"entry_z"]:j[@"entry"];
        s->function=[lib newFunctionWithName:entry];if(s->function.functionConstantsDictionary.count)s->function=[lib newFunctionWithName:entry constantValues:[MTLFunctionConstantValues new] error:&error];
        if(!s->function)SDIE("shader entry %s failed",entry.UTF8String);
        if(s->rf.nb)s->encoder=[s->function newArgumentEncoderWithBufferIndex:s->rf.abi];
        if(s->rf.has_c1)s->constants=[simDevice newBufferWithBytes:s->rf.c1 length:MAX(s->rf.c1_len,16) options:MTLResourceStorageModeShared];
        s->key=k;simShaders[cache]=s;simLibs++;return s;
    }return nil;
}
void mtl_prog_release(prog_t *p){(void)p;}
void mtl_set_depth_zero(int on){simDepthZero=on;}
void mtl_set_origin_lower_left(int on){simLowerLeft=on;}
static uint32_t sim_ubo_handle(int stage,int reg,int offset){p_bind_buf*u=&SS.uniforms[stage][reg];uint32_t h=0;if(reg<16&&u->addr&&offset+4<=u->size)memcpy(&h,(uint8_t*)(uintptr_t)u->addr+offset,4);return h;}
static void sim_bind_arguments(DmSimShader*s,int stage){
    if(!s||!s->encoder)return;id<MTLArgumentEncoder>ae=s->encoder;
    if(!simArguments)simArguments=[simDevice newBufferWithLength:256*1024 options:MTLResourceStorageModeShared];
    NSUInteger length=ae.encodedLength,alignment=MAX(1,ae.alignment);
    NSUInteger offset=(simArgumentCursor+alignment-1)/alignment*alignment;
    id<MTLBuffer> ab=simArguments;
    if(ab&&offset<=ab.length&&length<=ab.length-offset){
        memset((uint8_t*)ab.contents+offset,0,length);
        simArgumentCursor=offset+length;
    }else{
        ab=[simDevice newBufferWithLength:length options:MTLResourceStorageModeShared];
        if(!ab)SDIE("argument buffer allocation failed");
        offset=0;
    }
    [ae setArgumentBuffer:ab offset:offset];
    for(int i=0;i<s->rf.nb;i++){
        const nvn_rbind*b=&s->rf.b[i];unsigned count=b->n?:1;
        for(unsigned k=0;k<count;k++){
            int reg=b->reg,aid=b->aid+k;id<MTLBuffer>buffer=nil;id<MTLTexture>texture=nil;id<MTLSamplerState>sampler=nil;
            uint32_t h=reg<256?(uint32_t)SS.textures[stage][reg]:0;
            switch(b->kind){
                case NVN_RB_CBUF:case NVN_RB_UBOP:{p_bind_buf*u=&SS.uniforms[stage][reg];buffer=u->addr?sim_snapshot(u->addr,u->size):simZero;break;}
                case NVN_RB_C1:buffer=s->constants?:simZero;break;
                case NVN_RB_SUPPORT:buffer=simSupport;break;
                case NVN_RB_DRV0:case NVN_RB_DRV2:buffer=simZero;break;
                case NVN_RB_SBUFP:{p_bind_buf*u=&SS.storage[stage][reg];buffer=u->addr?sim_snapshot(u->addr,u->size):simZero;break;}
                case NVN_RB_TEXU:h=sim_ubo_handle(stage,reg,b->n?8*k:b->off);h=(h&0xfffff)?(h&0xfffff)+SS.textureBase:0;texture=sim_texture_id(h);break;
                case NVN_RB_TEX:case NVN_RB_TBUF:texture=sim_texture_id(h&0xfffff);break;
                case NVN_RB_IMG:texture=sim_texture_id(SS.images[stage][reg]&0xfffff);break;
                case NVN_RB_SAMPU:h=sim_ubo_handle(stage,reg,b->n?8*k:b->off);sampler=sim_sampler((h>>20)?(h>>20)+SS.samplerBase:0);break;
                case NVN_RB_SAMPT:sampler=sim_sampler(h>>20);break;
                case NVN_RB_SAMP:sampler=sim_sampler(SS.samplers[stage][reg]>>20);break;
                case NVN_RB_SAMPI:sampler=sim_sampler(reg);break;
                default:SDIE("shader binding kind %u not implemented",b->kind);
            }
            if(buffer){[ae setBuffer:buffer offset:0 atIndex:aid];[simEncoder useResource:buffer usage:MTLResourceUsageRead stages:stage==0?MTLRenderStageVertex:MTLRenderStageFragment];}
            else if(texture){[ae setTexture:texture atIndex:aid];[simEncoder useResource:texture usage:MTLResourceUsageRead stages:stage==0?MTLRenderStageVertex:MTLRenderStageFragment];}
            else if(sampler)[ae setSamplerState:sampler atIndex:aid];
            else SDIE("missing argument stage %d kind %d slot %d",stage,b->kind,reg);
        }
    }
    if(stage==0)[simEncoder setVertexBuffer:ab offset:offset atIndex:s->rf.abi];else[simEncoder setFragmentBuffer:ab offset:offset atIndex:s->rf.abi];simArgs++;
}
static BOOL sim_pending(void){if(SS.clearDepth||SS.clearStencil)return YES;for(int i=0;i<8;i++)if(SS.clearColor[i])return YES;return NO;}
static void sim_open_pass(void){
    if(simEncoder)return;if(!SS.hasRT)SDIE("render pass has no targets");
    MTLRenderPassDescriptor*d=[MTLRenderPassDescriptor renderPassDescriptor];
    for(int i=0;i<SS.rt.n;i++)if(SS.rt.color[i]){
        d.colorAttachments[i].texture=sim_texture(SS.rt.color[i],YES);d.colorAttachments[i].loadAction=SS.clearColor[i]?MTLLoadActionClear:MTLLoadActionLoad;
        d.colorAttachments[i].storeAction=MTLStoreActionStore;d.colorAttachments[i].clearColor=SS.colors[i];
        if(SS.rt.has_cview[i]){view_t*v=&SS.rt.cview[i];d.colorAttachments[i].level=v->set_levels?v->base_level:0;d.colorAttachments[i].slice=v->set_layers?v->min_layer:0;}
    }
    if(SS.rt.depth){id<MTLTexture>z=sim_texture(SS.rt.depth,YES);d.depthAttachment.texture=z;d.depthAttachment.loadAction=SS.clearDepth?MTLLoadActionClear:MTLLoadActionLoad;d.depthAttachment.storeAction=MTLStoreActionStore;d.depthAttachment.clearDepth=SS.depth;
        if(z.pixelFormat==MTLPixelFormatDepth32Float_Stencil8){d.stencilAttachment.texture=z;d.stencilAttachment.loadAction=SS.clearStencil?MTLLoadActionClear:MTLLoadActionLoad;d.stencilAttachment.storeAction=MTLStoreActionStore;d.stencilAttachment.clearStencil=SS.stencil;}}
    simEncoder=[simCommands renderCommandEncoderWithDescriptor:d];if(!simEncoder)SDIE("render encoder creation failed");
    memset(SS.clearColor,0,sizeof SS.clearColor);SS.clearDepth=SS.clearStencil=NO;simPasses++;
}
static void sim_end_pass(void){if(simEncoder){[simEncoder endEncoding];simEncoder=nil;}}
static void sim_flush_pass(void){if(sim_pending())sim_open_pass();sim_end_pass();}
static MTLVertexFormat sim_vfmt(int f){
    static const MTLVertexFormat table[]={MTLVertexFormatInvalid,MTLVertexFormatUCharNormalized,MTLVertexFormatCharNormalized,MTLVertexFormatUChar,MTLVertexFormatChar,MTLVertexFormatHalf,MTLVertexFormatUShortNormalized,MTLVertexFormatShortNormalized,MTLVertexFormatUShort,MTLVertexFormatShort,MTLVertexFormatFloat,MTLVertexFormatUInt,MTLVertexFormatInt,
        MTLVertexFormatUChar2Normalized,MTLVertexFormatChar2Normalized,MTLVertexFormatUChar2,MTLVertexFormatChar2,MTLVertexFormatHalf2,MTLVertexFormatUShort2Normalized,MTLVertexFormatShort2Normalized,MTLVertexFormatUShort2,MTLVertexFormatShort2,MTLVertexFormatFloat2,MTLVertexFormatUInt2,MTLVertexFormatInt2,
        MTLVertexFormatUChar3Normalized,MTLVertexFormatChar3Normalized,MTLVertexFormatUChar3,MTLVertexFormatChar3,MTLVertexFormatHalf3,MTLVertexFormatUShort3Normalized,MTLVertexFormatShort3Normalized,MTLVertexFormatUShort3,MTLVertexFormatShort3,MTLVertexFormatFloat3,MTLVertexFormatUInt3,MTLVertexFormatInt3,
        MTLVertexFormatUChar4Normalized,MTLVertexFormatChar4Normalized,MTLVertexFormatUChar4,MTLVertexFormatChar4,MTLVertexFormatHalf4,MTLVertexFormatUShort4Normalized,MTLVertexFormatShort4Normalized,MTLVertexFormatUShort4,MTLVertexFormatShort4,MTLVertexFormatFloat4,MTLVertexFormatUInt4,MTLVertexFormatInt4};
    if(f>0&&f<sizeof(table)/sizeof(*table))return table[f];if(f==0x9a)return MTLVertexFormatUChar4Normalized_BGRA;SDIE("vertex format %#x not implemented",f);return 0;
}
static MTLBlendFactor sim_bfac(int f){static const MTLBlendFactor a[]={MTLBlendFactorOne,MTLBlendFactorZero,MTLBlendFactorOne,MTLBlendFactorSourceColor,MTLBlendFactorOneMinusSourceColor,MTLBlendFactorSourceAlpha,MTLBlendFactorOneMinusSourceAlpha,MTLBlendFactorDestinationAlpha,MTLBlendFactorOneMinusDestinationAlpha,MTLBlendFactorDestinationColor,MTLBlendFactorOneMinusDestinationColor,MTLBlendFactorSourceAlphaSaturated};if(f>=0&&f<12)return a[f];SDIE("blend factor %#x not implemented",f);return 0;}
static MTLBlendOperation sim_bop(int f){return f==2?MTLBlendOperationSubtract:f==3?MTLBlendOperationReverseSubtract:f==4?MTLBlendOperationMin:f==5?MTLBlendOperationMax:MTLBlendOperationAdd;}
static void sim_draw(int primitive,int first,int count,int instances,int baseInstance,const p_draw_idx*indexed){
    if(count<=0)return;DmSimShader*vs=sim_shader(SS.program[0],0),*fs=sim_shader(SS.program[1],1);if(!vs||!fs)SDIE("draw has missing vertex/fragment shader");
    sim_open_pass();
    struct {uintptr_t vs,fs;uint32_t cf[8],df;va_st va[16];vs_st streams[16];blend_st blend[8];color_st color;chmask_st mask;ms_st ms;} key={0};
    key.vs=(uintptr_t)(__bridge void*)vs;key.fs=(uintptr_t)(__bridge void*)fs;memcpy(key.va,SS.attributes,sizeof key.va);memcpy(key.streams,SS.streams,sizeof key.streams);memcpy(key.blend,SS.blend,sizeof key.blend);key.color=SS.color;key.mask=SS.mask;key.ms=SS.ms;
    for(int i=0;i<SS.rt.n;i++)key.cf[i]=(uint32_t)sim_texture(SS.rt.color[i],YES).pixelFormat;key.df=(uint32_t)sim_texture(SS.rt.depth,YES).pixelFormat;
    NSData*k=[NSData dataWithBytes:&key length:sizeof key];id<MTLRenderPipelineState>pipeline=simPipelines[k];
    if(!pipeline){MTLRenderPipelineDescriptor*d=[MTLRenderPipelineDescriptor new];d.vertexFunction=vs->function;d.fragmentFunction=fs->function;
        for(int i=0;i<SS.rt.n;i++){MTLRenderPipelineColorAttachmentDescriptor*c=d.colorAttachments[i];c.pixelFormat=key.cf[i];unsigned m=(SS.mask.mask>>(4*i))&15;c.writeMask=(m&1?MTLColorWriteMaskRed:0)|(m&2?MTLColorWriteMaskGreen:0)|(m&4?MTLColorWriteMaskBlue:0)|(m&8?MTLColorWriteMaskAlpha:0);
            if(SS.color.blend_en&(1<<i)){blend_st*b=&SS.blend[i];c.blendingEnabled=YES;c.sourceRGBBlendFactor=sim_bfac(b->src_rgb);c.destinationRGBBlendFactor=sim_bfac(b->dst_rgb);c.sourceAlphaBlendFactor=sim_bfac(b->src_a);c.destinationAlphaBlendFactor=sim_bfac(b->dst_a);c.rgbBlendOperation=sim_bop(b->eq_rgb);c.alphaBlendOperation=sim_bop(b->eq_a);}}
        if(key.df){d.depthAttachmentPixelFormat=key.df;if(key.df==MTLPixelFormatDepth32Float_Stencil8)d.stencilAttachmentPixelFormat=key.df;}
        MTLVertexDescriptor*vd=[MTLVertexDescriptor vertexDescriptor];
        for(int i=0;i<vs->rf.nv;i++){unsigned a=vs->rf.v[i].nvn,loc=vs->rf.v[i].loc;if(a>=16)SDIE("vertex attribute out of range");va_st*at=&SS.attributes[a];unsigned stream=at->stream,slot=stream+1;vd.attributes[loc].format=sim_vfmt(at->fmt);vd.attributes[loc].offset=at->offset;vd.attributes[loc].bufferIndex=slot;vd.layouts[slot].stride=SS.streams[stream].stride?:4;vd.layouts[slot].stepFunction=SS.streams[stream].divisor?MTLVertexStepFunctionPerInstance:MTLVertexStepFunctionPerVertex;vd.layouts[slot].stepRate=SS.streams[stream].divisor?:1;}
        d.vertexDescriptor=vd;NSError*e=nil;pipeline=[simDevice newRenderPipelineStateWithDescriptor:d error:&e];if(!pipeline)SDIE("pipeline %s/%s: %s",vs->key.UTF8String,fs->key.UTF8String,e.description.UTF8String);simPipelines[k]=pipeline;simPsos++;
    }
    [simEncoder setRenderPipelineState:pipeline];
    MTLDepthStencilDescriptor*dd=[MTLDepthStencilDescriptor new];dd.depthCompareFunction=SS.ds.dt?(MTLCompareFunction)(SS.ds.df-1):MTLCompareFunctionAlways;dd.depthWriteEnabled=SS.ds.dt&&SS.ds.dw;
    NSData*dk=[NSData dataWithBytes:&SS.ds length:sizeof SS.ds];id<MTLDepthStencilState>depth=simDepthStates[dk];if(!depth){depth=[simDevice newDepthStencilStateWithDescriptor:dd];simDepthStates[dk]=depth;}[simEncoder setDepthStencilState:depth];
    unsigned width=SS.rt.color[0]?SS.rt.color[0]->d.width:SS.rt.depth->d.width,height=SS.rt.color[0]?SS.rt.color[0]->d.height:SS.rt.depth->d.height;
    MTLViewport vp=SS.hasViewport?SS.viewport:(MTLViewport){0,0,width,height,0,1};if(simLowerLeft){vp.originY+=vp.height;vp.height=-vp.height;}
    if(SS.viewportSwizzle&~0x101u)SDIE("viewport swizzle %#x unsupported",SS.viewportSwizzle);
    if(SS.viewportSwizzle&1){vp.originX+=vp.width;vp.width=-vp.width;}if(SS.viewportSwizzle&256){vp.originY+=vp.height;vp.height=-vp.height;}[simEncoder setViewport:vp];
    if(SS.hasScissor){long x=MAX(SS.scissor.x,0),y=MAX(SS.scissor.y,0),w=MIN((long)width-x,SS.scissor.w),h=MIN((long)height-y,SS.scissor.h);if(w<=0||h<=0)return;[simEncoder setScissorRect:(MTLScissorRect){x,y,w,h}];}
    [simEncoder setCullMode:SS.polygon.cull==1?MTLCullModeFront:SS.polygon.cull==2?MTLCullModeBack:MTLCullModeNone];[simEncoder setFrontFacingWinding:(SS.polygon.front==1)^simLowerLeft?MTLWindingCounterClockwise:MTLWindingClockwise];
    [simEncoder setBlendColorRed:SS.blendColor[0] green:SS.blendColor[1] blue:SS.blendColor[2] alpha:SS.blendColor[3]];
    for(int i=0;i<16;i++)if(SS.vertices[i].address&&SS.vertices[i].size){id<MTLBuffer>b=sim_snapshot(SS.vertices[i].address,SS.vertices[i].size);[simEncoder setVertexBuffer:b offset:0 atIndex:i+1];}
    sim_bind_arguments(vs,0);sim_bind_arguments(fs,1);
    MTLPrimitiveType p=primitive==0?MTLPrimitiveTypePoint:primitive==1?MTLPrimitiveTypeLine:primitive==3?MTLPrimitiveTypeLineStrip:primitive==5?MTLPrimitiveTypeTriangleStrip:MTLPrimitiveTypeTriangle;
    if(primitive!=0&&primitive!=1&&primitive!=3&&primitive!=4&&primitive!=5)SDIE("primitive %d not implemented",primitive);
    if(indexed){unsigned bytes=indexed->itype==0?1:indexed->itype==1?2:4;id<MTLBuffer>b=sim_snapshot(indexed->ibuf,(uint64_t)count*bytes);if(bytes==1)SDIE("8-bit indices not implemented");[simEncoder drawIndexedPrimitives:p indexCount:count indexType:bytes==2?MTLIndexTypeUInt16:MTLIndexTypeUInt32 indexBuffer:b indexBufferOffset:0 instanceCount:MAX(instances,1) baseVertex:indexed->base_vertex baseInstance:baseInstance];}
    else[simEncoder drawPrimitives:p vertexStart:first vertexCount:count instanceCount:MAX(instances,1) baseInstance:baseInstance];simDraws++;
}
void mtl_exec(const uint8_t*p){
    for(;;){op_hdr h;memcpy(&h,p,8);const void*a=p+8;if(h.op==OP_END)return;if(h.size<8||h.size>16*1024*1024)SDIE("invalid command record");
        switch(h.op){
            case OP_BEGIN:break;
            case OP_JUMP:memcpy(&p,a,8);continue;
            case OP_CALL:{const uint8_t*q;memcpy(&q,a,8);mtl_exec(q);break;}
            case OP_SET_RT:sim_flush_pass();SS.rt=*(const p_set_rt*)a;SS.hasRT=YES;break;
            case OP_CLEAR_COLOR:{const p_clear_color*c=a;sim_end_pass();if(c->mask!=15)SDIE("partial channel clear not implemented");SS.clearColor[c->index]=YES;SS.colors[c->index]=MTLClearColorMake(c->rgba[0],c->rgba[1],c->rgba[2],c->rgba[3]);break;}
            case OP_CLEAR_DS:{const p_clear_ds*c=a;sim_end_pass();SS.clearDepth=c->depth_mask!=0;SS.depth=c->depth;SS.clearStencil=c->stencil_mask!=0;SS.stencil=c->stencil;break;}
            case OP_VIEWPORTS:{const p_viewports*v=a;if(v->first==0&&v->n){SS.viewport=(MTLViewport){v->v[0][0],v->v[0][1],v->v[0][2],v->v[0][3],v->v[0][4],v->v[0][5]};SS.hasViewport=YES;}break;}
            case OP_DEPTH_RANGE:{const p_depth_range*d=a;SS.viewport.znear=d->n;SS.viewport.zfar=d->f;break;}
            case OP_SCISSOR:SS.scissor=*(const p_scissor*)a;SS.hasScissor=YES;break;
            case OP_BIND_PROGRAM:{const p_bind_program*b=a;for(int i=0;i<6;i++)if(b->stages&(1<<i))SS.program[i]=b->prog;break;}
            case OP_BIND_STATE:{const p_bind_state*s=a;switch(s->kind){case 0:{blend_st b;memcpy(&b,s->bytes,sizeof b);SS.blend[b.target]=b;break;}case 1:memcpy(&SS.color,s->bytes,sizeof SS.color);break;case 2:memcpy(&SS.mask,s->bytes,sizeof SS.mask);break;case 3:memcpy(&SS.ms,s->bytes,sizeof SS.ms);break;case 4:memcpy(&SS.polygon,s->bytes,sizeof SS.polygon);break;case 5:memcpy(&SS.ds,s->bytes,sizeof SS.ds);break;}break;}
            case OP_BIND_VATTR:{const p_bind_vattr*v=a;for(int i=0;i<v->n;i++)memcpy(&SS.attributes[v->first+i],&v->st[i],4);break;}
            case OP_BIND_VSTREAM:{const p_bind_vstream*v=a;for(int i=0;i<v->n;i++)SS.streams[v->first+i]=v->st[i];break;}
            case OP_BIND_VBUF:case OP_BIND_VBUF1:{p_bind_vbuf tmp;const p_bind_vbuf*v=vbuf_rec(h.op,a,&tmp);for(int i=0;i<v->n;i++)SS.vertices[v->first+i]=v->r[i];break;}
            case OP_BIND_UBO:case OP_BIND_UBO_SMALL:case OP_BIND_SSBO:{p_bind_buf tmp;const p_bind_buf*b=bind_buf_rec(h.op,a,&tmp);if(h.op==OP_BIND_SSBO)SS.storage[b->stage][b->index]=*b;else SS.uniforms[b->stage][b->index]=*b;break;}
            case OP_BIND_TEX:case OP_BIND_TEX1:case OP_BIND_SAMP:case OP_BIND_IMG:{p_bind_handles tmp;const p_bind_handles*b=bind_rec(h.op,a,&tmp);const uint64_t*handles=b->defer?(const uint64_t*)(uintptr_t)b->src:b->h;for(int i=0;i<b->n;i++){unsigned slot=b->first+i;if(h.op==OP_BIND_SAMP)SS.samplers[b->stage][slot]=handles[i];else if(h.op==OP_BIND_IMG)SS.images[b->stage][slot]=handles[i];else SS.textures[b->stage][slot]=handles[i];}break;}
            case OP_SET_TEX_POOL:case OP_SET_SAMP_POOL:{const p_set_pool*s=a;extern int nvn_dpool_base(const void*,int);if(h.op==OP_SET_TEX_POOL)SS.textureBase=nvn_dpool_base(s->pool,1);else SS.samplerBase=nvn_dpool_base(s->pool,0);break;}
            case OP_BLEND_COLOR:memcpy(SS.blendColor,((const p_blend_color*)a)->rgba,16);break;
            case OP_POLY_OFFSET:SS.offset=*(const p_poly_offset*)a;break;
            case OP_STENCIL:{const p_stencil*s=a;for(int i=0;i<2;i++)if(s->face==0||s->face==3||s->face==i+1){if(s->which==0)SS.stencilRead[i]=s->mask;else if(s->which==1)SS.stencilWrite[i]=s->mask;else SS.stencilRef[i]=s->ref;}break;}
            case OP_DRAW:{p_draw tmp;const p_draw*d=draw_rec(a,h.size,&tmp);if(d->ind||d->mdi_cnt)SDIE("indirect draw not implemented");sim_draw(d->prim,d->first,d->count,d->instances,d->base_instance,NULL);break;}
            case OP_DRAW_IDX:{p_draw_idx tmp;const p_draw_idx*d=draw_idx_rec(a,h.size,&tmp);if(d->ind||d->mdi_cnt)SDIE("indirect indexed draw not implemented");sim_draw(d->prim,0,d->count,d->instances,d->base_instance,d);break;}
            case OP_UPDATE_UB:{uint64_t dst,n;memcpy(&dst,a,8);memcpy(&n,(const uint8_t*)a+8,8);mtl_sub_update((const uint8_t*)a+16,dst,n);break;}
            case OP_COPY_B2B:{uint64_t v[3];memcpy(v,a,24);mtl_sub_copy(v[0],v[1],v[2]);break;}
            case OP_CLEAR_BUF:{const p_clear_buf*b=a;mtl_sub_fill(b->addr,b->size,b->value);break;}
            case OP_SIGNAL_EVENT:{volatile uint32_t*v;uint32_t m,n;memcpy(&v,a,8);memcpy(&m,(const uint8_t*)a+8,4);memcpy(&n,(const uint8_t*)a+12,4);mtl_sub_event(v,m,n);break;}
            case OP_REPORT_COUNTER:{uint64_t v[2];memcpy(v,a,16);mtl_sub_counter(v[1],v[0]);break;}
            case OP_FENCE_SYNC:{sync_t*s;memcpy(&s,a,8);s->fence=simFence+1;s->fenced=1;break;}
            case OP_COPY_STRIDE:{const p_copy_stride*s=a;if(s->image)SS.imageStride=s->stride;else SS.rowStride=s->stride;break;}
            case OP_BARRIER:sim_end_pass();break;
            case OP_RESET_COUNTER:break;
            case OP_DEPTH_CLAMP:if(simEncoder)[simEncoder setDepthClipMode:((const p_depth_clamp*)a)->on?MTLDepthClipModeClamp:MTLDepthClipModeClip];break;
            case OP_VP_SWIZZLE:{const p_vp_swizzle*v=a;if(v->first==0&&v->n)memcpy(&SS.viewportSwizzle,v->sw[0],4);break;}
            case OP_PRIM_RESTART:{const p_prim_restart*r=a;if(r->on&&r->index!=UINT32_MAX&&r->index!=UINT16_MAX)SDIE("custom restart index unsupported");break;}
            case OP_RAST_DISCARD:SS.rasterDiscard=((const p_rast_discard*)a)->on!=0;if(SS.rasterDiscard)SDIE("rasterizer discard requires vertex-side-effect replay");break;
            case OP_COPY_B2T:{
                const p_copy_b2t*c=a;if(c->flags)SDIE("buffer texture copy flags %#x unsupported",c->flags);sim_flush_pass();
                id<MTLTexture>dest=sim_texture(c->tex,YES);unsigned level=c->has_view&&c->view.set_levels?c->view.base_level:0,layer=c->has_view&&c->view.set_layers?c->view.min_layer:0;
                int bw,bh;int bytes=nvn_fmt_bpb(c->tex->d.format,&bw,&bh);size_t row=((c->r.width+bw-1)/bw)*bytes,rows=(c->r.height+bh-1)/bh,padded=(row+255)&~255ull;
                size_t sourceRow=SS.rowStride>0?SS.rowStride:row;id<MTLBuffer>b=[simDevice newBufferWithLength:padded*rows options:MTLResourceStorageModeShared];
                for(size_t y=0;y<rows;y++)memcpy((uint8_t*)b.contents+y*padded,(const uint8_t*)(uintptr_t)c->src+y*sourceRow,row);
                id<MTLBlitCommandEncoder>e=[simCommands blitCommandEncoder];[e copyFromBuffer:b sourceOffset:0 sourceBytesPerRow:padded sourceBytesPerImage:padded*rows sourceSize:MTLSizeMake(c->r.width,c->r.height,c->r.depth) toTexture:dest destinationSlice:layer destinationLevel:level destinationOrigin:MTLOriginMake(c->r.xoffset,c->r.yoffset,c->r.zoffset)];[e endEncoding];break;
            }
            case OP_COPY_T2T:{const p_copy_t2t*c=a;if(c->flags)SDIE("texture copy flags %#x unsupported",c->flags);sim_flush_pass();id<MTLTexture>s=sim_texture(c->src,NO),d=sim_texture(c->dst,YES);
                id<MTLBlitCommandEncoder>e=[simCommands blitCommandEncoder];[e copyFromTexture:s sourceSlice:c->has_sv&&c->sv.set_layers?c->sv.min_layer:0 sourceLevel:c->has_sv&&c->sv.set_levels?c->sv.base_level:0 sourceOrigin:MTLOriginMake(c->sr.xoffset,c->sr.yoffset,c->sr.zoffset) sourceSize:MTLSizeMake(c->sr.width,c->sr.height,c->sr.depth) toTexture:d destinationSlice:c->has_dv&&c->dv.set_layers?c->dv.min_layer:0 destinationLevel:c->has_dv&&c->dv.set_levels?c->dv.base_level:0 destinationOrigin:MTLOriginMake(c->dr.xoffset,c->dr.yoffset,c->dr.zoffset)];[e endEncoding];break;}
            default:SDIE("replay operation %u not implemented",h.op);
        }p+=h.size;
    }
}

static id<MTLRenderPipelineState>simPresentPipeline,simAmbientPipeline;
static id<MTLSamplerState>simPresentSampler;
void dm_performance_simulator_frame_completed(void);
static uint64_t sim_present_texture(id<MTLTexture>source,double period,const int crop[4]){
    if(simDiscard)return 0;CAMetalLayer*layer=(__bridge CAMetalLayer*)front_metal_layer();if(!layer||!source)return 0;
    AuxScene scene=aux_scene_sources();DmSimTexture *a=simTextures[@(scene.scene)],*b=simTextures[@(scene.overlay)];
    id<MTLTexture> fresh=a&&b?aux_scene_frame(simDevice,simQueue,a->texture,b->texture,scene.flip,scene.world):nil;
    id<MTLTexture> expanded=aux_scene_handoff(scene,fresh);
    static uint64_t loggedScene=UINT64_MAX;if(loggedScene!=scene.scene){loggedScene=scene.scene;SLOG("scene source %llu/%llu expanded %lux%lu",(unsigned long long)scene.scene,(unsigned long long)scene.overlay,(unsigned long)expanded.width,(unsigned long)expanded.height);}
    if(expanded){source=expanded;crop=NULL;}
    AuxPreview request=aux_preview_source();DmSimTexture *preview=simTextures[@(request.serial)];
    source=aux_frame(simDevice,simQueue,source,crop,simLowerLeft,preview?preview->texture:nil,request);
    layer.device=simDevice;layer.framebufferOnly=YES;id<CAMetalDrawable>drawable=[layer nextDrawable];if(!drawable)return 0;
    if(!simPresentPipeline){NSError*e=nil;id<MTLLibrary>lib=[simDevice newLibraryWithSource:@(dm_present_msl) options:nil error:&e];
        MTLRenderPipelineDescriptor*d=[MTLRenderPipelineDescriptor new];d.vertexFunction=[lib newFunctionWithName:@"vs"];d.fragmentFunction=[lib newFunctionWithName:@"fs"];d.colorAttachments[0].pixelFormat=layer.pixelFormat;simPresentPipeline=[simDevice newRenderPipelineStateWithDescriptor:d error:&e];if(!simPresentPipeline)SDIE("present pipeline: %s",e.description.UTF8String);
        d.fragmentFunction=[lib newFunctionWithName:@"ambient_fs"];simAmbientPipeline=[simDevice newRenderPipelineStateWithDescriptor:d error:&e];if(!simAmbientPipeline)SDIE("ambient present pipeline: %s",e.description.UTF8String);
        MTLSamplerDescriptor*s=[MTLSamplerDescriptor new];s.magFilter=s.minFilter=MTLSamplerMinMagFilterNearest;simPresentSampler=[simDevice newSamplerStateWithDescriptor:s];}
    double x=crop?crop[0]:0,y=crop?crop[1]:0,w=crop&&crop[2]>0?crop[2]:source.width,h=crop&&crop[3]>0?crop[3]:source.height;
    if(x<0 || y<0 || x+w>source.width || y+h>source.height)SDIE("present crop out of bounds");
    front_present_source_size((unsigned)w,(unsigned)h);
    int mode=front_present_mode();double dw=drawable.texture.width,dh=drawable.texture.height;
    dm_present_layout fit=dm_present_layout_make((unsigned)w,(unsigned)h,dw,dh,mode);x+=fit.cx;y+=fit.cy;w=fit.cw;h=fit.ch;
    MTLViewport vp={fit.x,fit.y,fit.w,fit.h,0,1};
    MTLRenderPassDescriptor*d=[MTLRenderPassDescriptor renderPassDescriptor];d.colorAttachments[0].texture=drawable.texture;d.colorAttachments[0].loadAction=MTLLoadActionClear;d.colorAttachments[0].storeAction=MTLStoreActionStore;d.colorAttachments[0].clearColor=MTLClearColorMake(0,0,0,1);
    id<MTLCommandBuffer>cb=[simQueue commandBuffer];id<MTLRenderCommandEncoder>e=[cb renderCommandEncoderWithDescriptor:d];[e setRenderPipelineState:simPresentPipeline];[e setViewport:vp];
    float uv[12]={x/source.width,y/source.height,w/source.width,h/source.height,(x+.5)/source.width,(y+.5)/source.height,(x+w-.5)/source.width,(y+h-.5)/source.height,fit.x,fit.y,fit.w,fit.h};if(simLowerLeft){uv[1]+=uv[3];uv[3]=-uv[3];}
    [e setFragmentBytes:uv length:sizeof uv atIndex:0];[e setFragmentTexture:source atIndex:0];[e setFragmentSamplerState:simPresentSampler atIndex:0];
    if(mode==DM_PRESENT_AMBIENT && (fit.x || fit.y || fit.w!=dw || fit.h!=dh)){
        [e setViewport:(MTLViewport){0,0,dw,dh,0,1}];[e setRenderPipelineState:simAmbientPipeline];[e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];
        [e setViewport:vp];[e setRenderPipelineState:simPresentPipeline];
    }
    [e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];[e endEncoding];
    (void)period; // NVN's acquire pacer already enforces the game's present period.
    [cb presentDrawable:drawable];[cb commit];[cb waitUntilCompleted];if(cb.error)SDIE("present error: %s",cb.error.description.UTF8String);
    dm_performance_simulator_frame_completed();
    uint64_t n=++simPresents;simPresentTimes[n%256]=CACurrentMediaTime();if(n==1||n%300==0)SLOG("present %llu draws %llu passes %llu",n,simDraws,simPasses);return n;
}
uint64_t mtl_present(const tex_t*t,double period,const int crop[4]){@autoreleasepool{mtl_finish();return sim_present_texture(sim_texture(t,NO),period,crop);}}
uint64_t mtl_ext_tex(void*tex){mtl_init();uint64_t serial=nvn_new_serial();DmSimTexture*s=[DmSimTexture new];s->texture=(__bridge id<MTLTexture>)tex;s->owned=YES;simTextures[@(serial)]=s;return serial;}
uint64_t mtl_present_ext(uint64_t serial,double period,void*event,uint64_t value,const int crop[4]){mtl_init();if(event){id<MTLCommandBuffer>b=[simQueue commandBuffer];[b encodeWaitForEvent:(__bridge id<MTLEvent>)event value:value];[b commit];[b waitUntilCompleted];}DmSimTexture*s=simTextures[@(serial)];return sim_present_texture(s->texture,period,crop);}
void mtl_present_wait(uint64_t ticket){(void)ticket;}
void mtl_present_flush(void){}
void mtl_present_discard(int on){simDiscard=on;}
void mtl_read_texels(const tex_t*t,unsigned level,unsigned layer,const NVNcopyRegion*r,uint8_t*dst,size_t row,size_t image){mtl_drain();id<MTLTexture>x=sim_texture(t,NO);[x getBytes:dst bytesPerRow:row bytesPerImage:image fromRegion:MTLRegionMake3D(r->xoffset,r->yoffset,r->zoffset,r->width,r->height,r->depth) mipmapLevel:level slice:layer];}

// Counters below describe this simpler backend; unavailable optimization counters
// are zero rather than claiming that a Metal 4 optimization was exercised.
void mtl_set_frame(uint64_t f){simFrame=f;}
void mtl_stats(uint64_t*p,uint64_t*d){*p=simPasses;*d=simDraws;}
void mtl_args_stats(uint64_t*a,uint64_t*r){*a=simArgs;*r=0;}
void mtl_use_stats(uint64_t*a,uint64_t*r){*a=simArgs;*r=0;}
void mtl_create_stats(uint64_t*l,uint64_t*p){*l=simLibs;*p=simPsos;}
void mtl_create_ns(uint64_t*l,uint64_t*p){*l=*p=0;}
void mtl_pkg_stats(uint64_t*u,uint64_t*r){*u=simUploads;*r=0;}
uint64_t mtl_upload_bytes(void){return simUploadBytes;}
uint64_t mtl_present_count(void){return simPresents;}
double mtl_presented_time(uint64_t n){(void)n;return 0;} // Simulator has no actual drawable timestamp.
void mtl_set_tex_pool_n(int n){(void)n;}
void mtl_exec_rest(const uint64_t*h,int n){(void)h;(void)n;}
void mtl_sub_index(const uint64_t*h,int n){(void)h;(void)n;}
void mtl_ub_present(double d){(void)d;}
void mtl_ab_gpu(uint64_t f,double g,double d){(void)f;(void)g;(void)d;}
double mtl_gpu_ms(uint64_t f){(void)f;return 0;}
int mtl_gpu_span(uint64_t f,uint64_t*a,uint64_t*b){(void)f;*a=*b=0;return 0;}
int mtl_has_window(void){return front_metal_layer()!=NULL;}
int mtl_fps_target(void){return 60;}
int mtl_warm_wait(int timeout){(void)timeout;return 1;}
int mtl_pso_prebuild_tool(void){return 0;}
int mtl_display_hz(void){return 60;}
int mtl_link_active(void){return 0;}
int mtl_link_stalled(void){return 0;}
int mtl_link_rate(void){return 60;}
int mtl_link_wait_tick(int v,uint64_t t){(void)v;(void)t;return 0;}
int mtl_link_wait_ticks(int v,uint64_t t){return mtl_link_wait_tick(v,t);}
int mtl_link_wait_vsync(uint64_t*s,uint64_t t){(void)s;(void)t;return 0;}
void mtl_link_pause(int on){(void)on;}
int mtl_snap_on(void){return 0;}
uint64_t mtl_snap_acquire_wait(void){return 0;}
uint32_t mtl_present_qos(void){return 0;}
void mtl_present_test_stall(uint64_t n){(void)n;}
void mtl_res_snapshot(mtl_res_count*o){memset(o,0,sizeof*o);o->pso=(uint32_t)simPipelines.count;o->shaders=(uint32_t)simShaders.count;o->live_tex=(uint32_t)simTextures.count;o->pools=(uint32_t)simPools.count;}
void mtl_res_counts(uint32_t t,const char*w){(void)t;(void)w;}
void mtl_res_stats(char*out,size_t n){snprintf(out,n,"simulator classic: %lu textures, %lu pipelines",(unsigned long)simTextures.count,(unsigned long)simPipelines.count);}
void mtl_mem_stat(unsigned long long f,unsigned long long m){(void)f;(void)m;}
void mtl_pso_line(char*out,size_t n){snprintf(out,n,"classic=%llu",simPsos);}
void mtl_wait_state_dump(void){SLOG("completed %llu / submitted %llu",simCompleted,simFence);}
unsigned mtl_cpu_tex_count(void){return (unsigned)simTextures.count;}
#define SIM_ZERO64(name) uint64_t name(void){return 0;}
SIM_ZERO64(mtl_pkg_edge_skips) SIM_ZERO64(mtl_pkg_miss) SIM_ZERO64(mtl_upload_ns_take) SIM_ZERO64(mtl_upload_gpu_ns_take)
SIM_ZERO64(mtl_drawable_ns_take) SIM_ZERO64(mtl_ds_omit) SIM_ZERO64(mtl_udc_saved_bytes) SIM_ZERO64(mtl_cut_count) SIM_ZERO64(mtl_copy_cut_count) SIM_ZERO64(mtl_tex_mis_count) SIM_ZERO64(mtl_blit_splits) SIM_ZERO64(mtl_blit_barriers)
#define SIM_STATS2(name) void name(uint64_t*a,uint64_t*b){*a=*b=0;}
SIM_STATS2(mtl_barrier_stats) SIM_STATS2(mtl_ubd_stats) SIM_STATS2(mtl_lc_stats)
void mtl_bw(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=*c=0;}
void mtl_hybrid_stats(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=*c=0;}
void mtl_sm_stats(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=*c=0;}
void mtl_ubp_stats(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=*c=0;}
void mtl_ubp_why(uint64_t a[5]){memset(a,0,40);}
void mtl_alloc_stats(uint64_t*a,uint64_t*b,int*n){*a=*b=0;*n=0;}
void mtl_vbuf_stats(uint64_t*a,uint64_t*b,uint64_t*c,uint64_t*d,uint64_t*e,uint64_t*f){*a=*b=*c=*d=*e=*f=0;}
void mtl_counter_stats(uint64_t a[32],uint64_t b[32]){memset(a,0,256);memset(b,0,256);}
void mtl_cshoist_stats(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=0;memset(c,0,64);}
void mtl_vc_stats(unsigned*n,uint64_t*a,uint64_t*b){*n=0;*a=*b=0;}
void mtl_tb2_stats(uint64_t*a,uint64_t*b,uint64_t*c){*a=*b=*c=0;}
void mtl_vc_drop(uint64_t serial){(void)serial;}
void dm_mtl_l3_tick(uint32_t t){(void)t;}
uint64_t dm_mtl_l3_sample(uint32_t t){(void)t;return 0;}
void pg_sub_begin_ext(uint64_t f){(void)f;}
void pg_commit_ext(id<MTLCommandBuffer>b){(void)b;}
void bf_want_note(const char*k){(void)k;}
void dm_gfx_shot_at(long k,const char*p){(void)k;(void)p;SLOG("use simctl io screenshot for actual simulator screenshots");}
void mtl_xv_window_tex(uint64_t serial){(void)serial;}
__attribute__((weak)) int front_screen_max_fps(void){return 0;}
__attribute__((weak)) void front_screen_match(int fps){(void)fps;}
void dm_gfx_passdump_next(long n){(void)n;SLOG("simulator replay: frame %llu draws %llu passes %llu",simFrame,simDraws,simPasses);}
void dm_gfx_texdump_next(const char*path){(void)path;SLOG("simulator texture dumping is not implemented");}
void dm_gfx_texlist(int target){@synchronized(simRegistryLock){for(NSNumber*k in simTextures){DmSimTexture*s=simTextures[k];if(target<0||s->desc.d.target==target)SLOG("texture %llu %ux%u format %#x gpu=%d",k.unsignedLongLongValue,s->desc.d.width,s->desc.d.height,s->desc.d.format,s->owned);}}}
void dm_gfx_texraw(uint64_t serial,const char*path){(void)serial;(void)path;SLOG("simulator raw texture dumping is not implemented");}
