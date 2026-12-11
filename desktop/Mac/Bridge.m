#import <AppKit/AppKit.h>
#import <GameController/GameController.h>
#import <QuartzCore/QuartzCore.h>
#import "companion_apple.h"
#include "dm_input.h"

typedef void (*ActionCallback)(const char *,int64_t);
typedef void (*InputCallback)(uint64_t,int32_t,int32_t,int32_t,int32_t);
typedef void (*ImageCallback)(const char *);
static ActionCallback actionCallback;
static InputCallback inputCallback;
static ImageCallback imageCallback;
static NSDictionary *snapshot;
static BOOL physicalController;
static NSMutableDictionary *images,*requests;
static CGImageRef preview;
static int64_t previewRevision;
static NSTimer *expiry;
static CFTimeInterval lastInput;
extern void starduo_remote_test_start(void);

static void publishSnapshot(NSDictionary *state){
    NSMutableDictionary *next=[state mutableCopy];
    next[@"stardew.host.controller"]=@(physicalController);
    snapshot=next;
}
static void refreshControllers(void){
    BOOL connected=NO;
    for(GCController *device in GCController.controllers)if(device.extendedGamepad){connected=YES;break;}
    if(physicalController==connected)return;
    physicalController=connected;
    if(snapshot)publishSnapshot(snapshot);
}
void starduo_native_callbacks(ActionCallback a,InputCallback input,ImageCallback image){
    actionCallback=a;inputCallback=input;imageCallback=image;images=[NSMutableDictionary new];requests=[NSMutableDictionary new];
    static dispatch_once_t observe;
    dispatch_once(&observe,^{
        for(NSNotificationName name in @[GCControllerDidConnectNotification,GCControllerDidDisconnectNotification])
            [NSNotificationCenter.defaultCenter addObserverForName:name object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *note){refreshControllers();}];
        refreshControllers();
    });
    starduo_remote_test_start();
}
void starduo_native_publish(const char *json){
    id value=[NSJSONSerialization JSONObjectWithData:[NSData dataWithBytes:json length:strlen(json)] options:0 error:nil];
    if([value isKindOfClass:NSDictionary.class])publishSnapshot(value);
}
void starduo_native_image(const char *raw,const void *pixels,int w,int h,int64_t revision){
    NSString *key=[NSString stringWithUTF8String:raw];
    if(!pixels||w<=0||h<=0){
        NSArray *pending=[requests[key] copy];[requests removeObjectForKey:key];
        for(void (^finish)(NSData *,NSUInteger,NSUInteger) in pending)finish(nil,0,0);
        return;
    }
    NSData *data=[NSData dataWithBytes:pixels length:(NSUInteger)w*h*4];
    if([key isEqual:@"__preview"]){
        CGDataProviderRef provider=CGDataProviderCreateWithCFData((__bridge CFDataRef)data);CGColorSpaceRef rgb=CGColorSpaceCreateDeviceRGB();
        CGImageRef next=CGImageCreate(w,h,8,32,w*4,rgb,(CGBitmapInfo)kCGImageAlphaPremultipliedLast,provider,NULL,NO,kCGRenderingIntentDefault);
        CGColorSpaceRelease(rgb);CGDataProviderRelease(provider);if(preview)CGImageRelease(preview);preview=next;previewRevision=revision;return;
    }
    images[key]=@{@"data":data,@"w":@(w),@"h":@(h)};
    NSArray *pending=[requests[key]copy];[requests removeObjectForKey:key];
    for(void(^callback)(NSData *,NSUInteger,NSUInteger) in pending)callback(data,w,h);
}
void starduo_native_notice(const char *message){NSLog(@"[StarDuo] %s",message);}
void starduo_native_keyboard_focus(int64_t session,const char *text){/* Desktop text entry remains in the game window. */}
void dm_input_remote_reset(void){if(inputCallback)inputCallback(0,0,0,0,0);[expiry invalidate];expiry=nil;}
void dm_input_remote_set(uint64_t buttons,int32_t lx,int32_t ly,int32_t rx,int32_t ry){
    lastInput=CACurrentMediaTime();if(inputCallback)inputCallback(buttons,lx,ly,rx,ry);
    if(!expiry){expiry=[NSTimer timerWithTimeInterval:.05 repeats:YES block:^(NSTimer *timer){if(CACurrentMediaTime()-lastInput>.35)dm_input_remote_reset();}];[NSRunLoop.mainRunLoop addTimer:expiry forMode:NSRunLoopCommonModes];}
}
uint64_t dm_companion_title_id(void){return UINT64_C(0x0100E65002BB8000);}
@implementation DMCompanion
+ (instancetype)shared{static DMCompanion *value;static dispatch_once_t once;dispatch_once(&once,^{value=[self new];});return value;}
- (BOOL)supported{return actionCallback!=NULL;}
- (BOOL)adaptivePresentationSupported{return YES;}
- (NSDictionary *)touchWalkCalibration{return @{@"run_magnitude":@.5,@"axis_dead_zone":@.1,@"gain":@1};}
- (NSDictionary *)snapshot{return snapshot?:@{};}
- (void)start{}
- (void)setVisible:(BOOL)visible{}
- (void)setRemotePresented:(BOOL)visible{if(actionCallback)actionCallback("native_remote_presented",visible);}
- (void)setPresentationAspect:(double)aspect{}
- (void)setPresentationSuspended:(BOOL)suspended{}
- (void)action:(NSString *)name argument:(int64_t)value{if(actionCallback)actionCallback(name.UTF8String,value);}
- (void)image:(NSString *)key completion:(void(^)(NSData *,NSUInteger,NSUInteger))callback{
    NSDictionary *value=images[key];if(value){callback(value[@"data"],[value[@"w"]unsignedIntegerValue],[value[@"h"]unsignedIntegerValue]);return;}
    if(!imageCallback){callback(nil,0,0);return;}
    if(!requests[key])requests[key]=[NSMutableArray new];[requests[key]addObject:[callback copy]];
    if([requests[key]count]==1&&imageCallback)imageCallback(key.UTF8String);
}
- (void)framePreview:(BOOL)enabled hold:(BOOL)hold{}
- (CGImageRef)copyGameFrameForRevision:(int64_t)revision{return preview&&revision==previewRevision?CGImageRetain(preview):NULL;}
@end

const char *starduo_mac_mod_zip(void){
    NSOpenPanel *panel=[NSOpenPanel openPanel];panel.allowedFileTypes=@[@"zip"];panel.canChooseDirectories=NO;
    return [panel runModal]==NSModalResponseOK?strdup(panel.URL.fileSystemRepresentation):NULL;
}
void starduo_mac_free(void *value){free(value);}
