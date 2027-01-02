#import "Bridge.h"
#import "DeviceInput.h"
#import <GameController/GameController.h>
#include "dm_input.h"
#include "front.h"
#include "ControllerRumble.h"
#import "HudControls.h"
#include <QuartzCore/QuartzCore.h>
#include <time.h>
#include <mach/mach.h>

int64_t starduo_config_footprint(void) {
    task_vm_info_data_t info;
    mach_msg_type_number_t count = TASK_VM_INFO_COUNT;
    if (task_info(mach_task_self(), TASK_VM_INFO, (task_info_t)&info, &count) != KERN_SUCCESS ||
        count < TASK_VM_INFO_REV1_COUNT) return -1;
    return (int64_t)info.phys_footprint;
}

int64_t starduo_resident_bytes(void) {
    mach_task_basic_info_data_t info;
    mach_msg_type_number_t count=MACH_TASK_BASIC_INFO_COUNT;
    return task_info(mach_task_self(),MACH_TASK_BASIC_INFO,(task_info_t)&info,&count)==KERN_SUCCESS ? (int64_t)info.resident_size : -1;
}

// Slot refinement is performed by the SwiftUI presentation on the main thread.
static bool slotTiming;
static int slotMisses;
static int64_t slotUs;
uint64_t starduo_slot_begin(void) { return slotTiming ? clock_gettime_nsec_np(CLOCK_UPTIME_RAW) : 0; }
void starduo_slot_end(uint64_t start) {
    if (start) { slotMisses++; slotUs += (int64_t)((clock_gettime_nsec_np(CLOCK_UPTIME_RAW)-start)/1000); }
}
void starduo_take_slot_work(int enabled, int *misses, int64_t *us) {
    slotTiming = enabled != 0; *misses = slotMisses; *us = slotUs; slotMisses = 0; slotUs = 0;
}

// Public iOS 27.1 selectors. An app linked with the 26.2 SDK can still query
// the precise camera cutout when it runs on a newer phone.
#if !__has_include(<UIKit/UIViewReservedRegion.h>)
@protocol StardewOcclusionKind
+ (id)occlusionRegionKind;
@end
@protocol StardewRegionQuery
- (NSArray *)reservedRegionsOfKind:(id)kind options:(NSUInteger)options;
@end
#endif

static StarDuoAction actionCallback;
static BOOL physicalPad;
static float toolbarBottomFraction;
static CGSize hudCanvasSize;
static uint32_t hudRevision;
static BOOL hudLandscape;
extern NSUInteger starduo_game_orientation_mask(void);
static BOOL phoneLandscape;
int starduo_phone_landscape(void){return phoneLandscape;}
static CGRect hudSafeUnit={{0,0},{1,1}};
// Window coordinates are in points. Game HUD coordinates are fractions of
// the drawable, which can cover only part of that window during a resize.
typedef struct {
    CGRect canvas,window,occlusion;
    CGFloat topRadius,bottomRadius;
} PhoneHudGeometry;
static PhoneHudGeometry phoneHud;

static BOOL updatePhoneHudGeometry(UIView *game){
    PhoneHudGeometry next={.occlusion=CGRectNull};
    UIWindow *window=game.window;
    if(phoneLandscape && window && !CGRectIsEmpty(game.bounds)){
        next.canvas=[game convertRect:game.bounds toView:window];
        next.window=window.bounds;
        UIEdgeInsets insets=window.safeAreaInsets;
        CGFloat fallback=MAX(insets.left,insets.right);
        next.topRadius=next.bottomRadius=fallback;
        if(@available(iOS 26.0,*)){
            CGFloat top=[window effectiveRadiusForCorner:UIRectCornerTopRight];
            CGFloat bottom=[window effectiveRadiusForCorner:UIRectCornerBottomRight];
            if(top>0)next.topRadius=top;
            if(bottom>0)next.bottomRadius=bottom;
        }
        if(@available(iOS 27.1,*)){
#if __has_include(<UIKit/UIViewReservedRegion.h>)
            NSArray *regions=[window reservedRegionsOfKind:UIViewReservedRegionKind.occlusionRegionKind options:UIViewReservedRegionQueryOptionsNone];
#else
            Class<StardewOcclusionKind> kindClass=(Class<StardewOcclusionKind>)NSClassFromString(@"UIViewReservedRegionKind");
            id kind=[kindClass occlusionRegionKind];
            NSArray *regions=kind ? [(id<StardewRegionQuery>)window reservedRegionsOfKind:kind options:0] : nil;
#endif
            for(id region in regions){
                CGRect frame=CGRectIntersection([region frame],next.window);
                if(!CGRectIsEmpty(frame) && CGRectGetMinX(frame)>CGRectGetMidX(next.window))
                    next.occlusion=CGRectUnion(next.occlusion,frame);
            }
        }
        if(CGRectIsNull(next.occlusion) && insets.right>0){
            // On older systems UIKit reports one inset for the entire side.
            // Locate the camera side by projecting the portrait top into the window.
            id<UICoordinateSpace> fixed=window.screen.fixedCoordinateSpace;
            CGPoint camera=[window convertPoint:CGPointMake(CGRectGetMidX(fixed.bounds),CGRectGetMinY(fixed.bounds)) fromCoordinateSpace:fixed];
            if(camera.x>=CGRectGetMidX(next.window)){
                CGFloat half=next.window.size.height*.24;
                next.occlusion=CGRectMake(CGRectGetMaxX(next.window)-insets.right,
                    CGRectGetMidY(next.window)-half,insets.right,half*2);
            }
        }
    }
    BOOL changed=!CGRectEqualToRect(phoneHud.canvas,next.canvas)||!CGRectEqualToRect(phoneHud.window,next.window)
        ||!CGRectEqualToRect(phoneHud.occlusion,next.occlusion)||phoneHud.topRadius!=next.topRadius||phoneHud.bottomRadius!=next.bottomRadius;
    phoneHud=next;
    return changed;
}

static CGFloat cornerInset(CGFloat radius,CGFloat heightFromEdge){
    CGFloat h=MAX(0,MIN(radius,heightFromEdge));
    return radius-sqrt(h*(2*radius-h));
}

float starduo_phone_clock_top(void){
    if(CGRectIsEmpty(phoneHud.canvas))return CGRectGetMinY(hudSafeUnit);
    CGFloat top=CGRectGetMinY(phoneHud.window)+MIN(9,phoneHud.topRadius*.16);
    return MAX(0,MIN(1,(top-CGRectGetMinY(phoneHud.canvas))/phoneHud.canvas.size.height));
}

float starduo_phone_hud_right(float top,float bottom){
    if(CGRectIsEmpty(phoneHud.canvas))return CGRectGetMaxX(hudSafeUnit);
    CGFloat y=CGRectGetMinY(phoneHud.canvas);
    CGFloat first=y+top*phoneHud.canvas.size.height,last=y+bottom*phoneHud.canvas.size.height;
    CGFloat inset=MAX(cornerInset(phoneHud.topRadius,first-CGRectGetMinY(phoneHud.window)),
        cornerInset(phoneHud.bottomRadius,CGRectGetMaxY(phoneHud.window)-last));
    CGFloat right=CGRectGetMaxX(phoneHud.window)-inset-3;
    CGRect cutout=phoneHud.occlusion;
    if(!CGRectIsNull(cutout) && first<CGRectGetMaxY(cutout) && last>CGRectGetMinY(cutout))
        right=MIN(right,CGRectGetMinX(cutout)-3);
    return MAX(0,MIN(1,(right-CGRectGetMinX(phoneHud.canvas))/phoneHud.canvas.size.width));
}

static CGRect hudClockFrame,hudPlaqueFrame,hudBuffFrame;
static float hudHealthFraction;
typedef struct {float x,y,width,height;} HudUnitRect;
// Matches the sequential Layout passed by MobileHud.
typedef struct {
    float x,questY,menuY,halfWidth,halfHeight;
    int32_t hasQuest;
    HudUnitRect clock,buffs;
    uint32_t canvas;
} HudActions;
static CGRect hudRect(HudUnitRect r,CGSize game){
    return CGRectMake(r.x*game.width,r.y*game.height,r.width*game.width,r.height*game.height);
}
static HudActions hudActions;
static BOOL hudActionsVisible;
static CGPoint hudActionCorner={1,0};
void starduo_hud_action_corner(float *left,float *bottom){
    *left=hudActionsVisible?hudActionCorner.x:1;
    *bottom=hudActionsVisible?hudActionCorner.y:0;
}
void starduo_hud_safe_bounds(float *left,float *top,float *right,float *bottom){
    *left=CGRectGetMinX(hudSafeUnit);*top=CGRectGetMinY(hudSafeUnit);
    *right=CGRectGetMaxX(hudSafeUnit);*bottom=CGRectGetMaxY(hudSafeUnit);
}
int starduo_hud_landscape(void){return hudLandscape;}
float starduo_toolbar_bottom_fraction(void){return toolbarBottomFraction;}
uint32_t starduo_hud_revision(void){return hudRevision;}
int starduo_physical_pad(void){return physicalPad;}
void starduo_pad_changed(BOOL connected){
    if(physicalPad==connected)return;
    physicalPad=connected;
    [NSNotificationCenter.defaultCenter postNotificationName:@"StarDuoPadChanged" object:nil];
}
static StarDuoInput inputCallback;
static uint64_t inputEventCount;
@interface UIView (StarDuoPadTestGeometry)
- (UIEdgeInsets)gamepadInsets;
- (CGPoint)stickHome;
- (CGFloat)stickR:(int)index;
- (CGFloat)stickGrab;
- (CGFloat)rightGrab;
- (CGPoint)rightHome;
- (CGPoint)dpadCenter;
- (CGFloat)dpadR;
- (CGFloat)dpadDistance:(CGPoint)point;
- (BOOL)inRightArea:(CGPoint)point;
- (CGPoint)dropCenter:(int)button;
- (CGFloat)dropR:(int)button;
- (CGPoint)clickCenter:(int)button;
- (CGFloat)clickR;
- (CGRect)pillRect:(int)button;
- (CGRect)settingsRect;
- (CGFloat)u;
- (CGPoint)facePos:(int)button;
- (CGFloat)faceR;
- (CGFloat)starduoHealthLeft;
- (CGFloat)faceDistance:(CGPoint)point;
- (uint64_t)faceAt:(CGPoint)point;
- (float)starduoControlsOpacity;
- (int)btnAt:(CGPoint)point;
@end

// Use the gamepad's actual touch radii in window points. The table is refreshed
// during layout so the game draw can position its toolbar without querying UIKit.
enum { ToolbarControlCount = 7 };
static struct { CGPoint center; CGFloat radius; } toolbarControls[ToolbarControlCount];
static int toolbarControlCount;
static CGSize toolbarCanvas;
typedef struct { CGFloat min,max; } ToolbarSpan;
static CGRect previousToolbar;
static ToolbarSpan previousLimits,previousFit;
static BOOL toolbarPositionCached;

// Top toolbar slots can otherwise land behind the shoulder and menu keys.
// Snapshot hit regions during layout, in game-view points including user offsets.
static CGRect topToolbarKeys[9];
static int topToolbarKeyCount;
static void updateTopToolbarKeys(UIView *pad,UIView *game){
    CGRect settings=[pad settingsRect];
    if(!CGRectIsEmpty(settings))
        topToolbarKeys[topToolbarKeyCount++]=[pad convertRect:settings toView:game];
    if(pad.hidden)return;
    // DmGamepad HID positions: stick clicks 4–5, shoulders 6–9, Menu and View 10–11.
    for(int i=4;i<=11;i++){
        CGRect key;
        if(i>=10){
            CGFloat margin=8*[pad u];
            key=CGRectInset([pad pillRect:i],-margin,-margin);
        }else{
            CGPoint center=i<6?[pad clickCenter:i]:[pad dropCenter:i];
            CGFloat radius=1.35*(i<6?[pad clickR]:[pad dropR:i]);
            key=CGRectMake(center.x-radius,center.y-radius,2*radius,2*radius);
        }
        CGPoint center=CGPointMake(CGRectGetMidX(key),CGRectGetMidY(key));
        if([pad pointInside:center withEvent:nil] && [pad btnAt:center]==i)
            topToolbarKeys[topToolbarKeyCount++]=[pad convertRect:key toView:game];
    }
}
float starduo_top_toolbar_y(float left,float top,float width,float height){
    CGSize s=toolbarCanvas;
    if(!topToolbarKeyCount||s.width<=0||s.height<=0)return top;
    CGRect row=CGRectMake(left*s.width,top*s.height,width*s.width,height*s.height);
    // Each pass clears at least one obstacle. Don't chase custom controls
    // into the middle of the world if the entire upper area is occupied.
    for(int pass=0;pass<topToolbarKeyCount;pass++){
        CGFloat next=row.origin.y;
        for(int i=0;i<topToolbarKeyCount;i++)
            if(CGRectIntersectsRect(row,topToolbarKeys[i]))
                next=MAX(next,CGRectGetMaxY(topToolbarKeys[i])+2);
        if(next==row.origin.y)break;
        if(next+row.size.height>s.height*.5)return top;
        row.origin.y=next;
    }
    return row.origin.y/s.height;
}

static HudUnitRect noticeStick;
void starduo_notice_stick(HudUnitRect *rect){*rect=noticeStick;}
static void updateHudControlBounds(UIView *pad,UIView *game,BOOL landscape){
    toolbarControlCount=0;toolbarPositionCached=NO;toolbarCanvas=game.bounds.size;
    noticeStick=(HudUnitRect){0};
    topToolbarKeyCount=0;
    if(!landscape||!pad||!game.window||toolbarCanvas.width<=0||toolbarCanvas.height<=0)return;
    updateTopToolbarKeys(pad,game);
    if(pad.hidden)return;
    CGPoint home=[pad stickHome];
    if([pad pointInside:home withEvent:nil] && [pad starduoControlsOpacity]>0){
        CGPoint center=[pad convertPoint:home toView:game];
        CGFloat extent=[pad stickR:0]+6;
        noticeStick=(HudUnitRect){(center.x-extent)/toolbarCanvas.width,(center.y-extent)/toolbarCanvas.height,
            2*extent/toolbarCanvas.width,2*extent/toolbarCanvas.height};
    }
    if(UIDevice.currentDevice.userInterfaceIdiom!=UIUserInterfaceIdiomPad)return;
    for(int i=0;i<ToolbarControlCount;i++){
        CGPoint point;
        CGFloat radius;
        if(i==0){
            point=home;radius=[pad stickR:0]*[pad stickGrab];
        }else if(i==5){
            point=[pad rightHome];radius=[pad stickR:1]*[pad rightGrab];
            if(![pad inRightArea:point])continue;
        }else if(i==6){
            point=[pad dpadCenter];radius=[pad dpadR]*1.3;
            if([pad dpadDistance:point]>1)continue;
        }else{
            point=[pad facePos:i-1];radius=[pad faceR]*1.25;
            if(!([pad faceAt:point]&(1ull<<(i-1))))continue;
        }
        if(![pad pointInside:point withEvent:nil])continue;
        toolbarControls[toolbarControlCount].center=[pad convertPoint:point toView:game];
        toolbarControls[toolbarControlCount++].radius=radius+2;
    }
}
void starduo_fit_tablet_toolbar(float *x,float *width,float bottom,float height,float left,float right){
    if(!toolbarControlCount||toolbarCanvas.width<=0||toolbarCanvas.height<=0)return;
    CGSize s=toolbarCanvas;
    CGRect row=CGRectMake(*x*s.width,(bottom-height)*s.height,*width*s.width,height*s.height);
    ToolbarSpan limits={left*s.width,right*s.width};
    if(!toolbarPositionCached||!CGRectEqualToRect(row,previousToolbar)||limits.min!=previousLimits.min||limits.max!=previousLimits.max){
        previousToolbar=row;previousLimits=limits;toolbarPositionCached=YES;
        previousFit=(ToolbarSpan){CGRectGetMinX(row),CGRectGetMaxX(row)};
        // Project each button's touch circle onto the toolbar's fixed vertical band.
        ToolbarSpan blocked[ToolbarControlCount];int count=0;
        for(int i=0;i<toolbarControlCount;i++){
            CGPoint c=toolbarControls[i].center;CGFloat r=toolbarControls[i].radius;
            CGFloat dy=MAX(0,MAX(CGRectGetMinY(row)-c.y,c.y-CGRectGetMaxY(row)));
            if(dy>=r)continue;
            CGFloat reach=sqrt(r*r-dy*dy)+.5;
            ToolbarSpan span={MAX(limits.min,c.x-reach),MIN(limits.max,c.x+reach)};
            if(span.max<=span.min)continue;
            int j=count++;
            while(j>0 && blocked[j-1].min>span.min){blocked[j]=blocked[j-1];j--;}
            blocked[j]=span;
        }
        CGFloat start=limits.min,bestWidth=0,bestShift=CGFLOAT_MAX,center=CGRectGetMidX(row);
        for(int i=0;i<=count;i++){
            CGFloat end=i<count?blocked[i].min:limits.max;
            CGFloat fit=MIN(row.size.width,end-start);
            if(fit>0){
                CGFloat origin=MAX(start,MIN(end-fit,center-fit*.5));
                CGFloat shift=fabs(origin+fit*.5-center);
                if(fit>bestWidth || (fit==bestWidth && shift<bestShift)){
                    bestWidth=fit;bestShift=shift;previousFit=(ToolbarSpan){origin,origin+fit};
                }
            }
            if(i<count)start=MAX(start,blocked[i].max);
        }
    }
    *x=previousFit.min/s.width;*width=(previousFit.max-previousFit.min)/s.width;
}

NSDictionary *starduo_native_pad_geometry(UIView *pad,UIView *owner){
    if(![pad respondsToSelector:@selector(stickHome)]||owner.bounds.size.width<=0||owner.bounds.size.height<=0)return @{};
    CGPoint center=[pad convertPoint:[pad stickHome] toView:owner];
    NSMutableDictionary *geometry=[@{@"nativeStickX":@(center.x/owner.bounds.size.width),@"nativeStickY":@(center.y/owner.bounds.size.height),@"nativeStickR":@([pad stickR:0]/owner.bounds.size.width)} mutableCopy];
    CGPoint right=[pad facePos:0],a=[pad facePos:1];
    CGPoint rightFace=[pad convertPoint:right toView:owner];
    geometry[@"faceRightInset"]=@(CGRectGetWidth(owner.bounds)-rightFace.x-[pad faceR]);
    CGFloat health=[pad starduoHealthLeft];
    if(health>0){
        geometry[@"healthButtonGap"]=@(health-right.x-[pad faceR]);
        geometry[@"aHit"]=@(([pad faceAt:a]&(UINT64_C(1)<<1))!=0);
        geometry[@"healthHit"]=@([pad faceDistance:CGPointMake(health,right.y)]<=1);
    }
    geometry[@"screenPadOpacity"]=@([pad starduoControlsOpacity]);
    if (dm_gamepad_remote_phone_enabled()) {
        CGRect safe = UIEdgeInsetsInsetRect(owner.bounds, owner.safeAreaInsets);
        BOOL full=physicalPad||[DMCompanionRemote.shared.snapshot[@"stardew.host.controller"] boolValue];
        CGRect panel = starduo_companion_surface_make(safe.size, full?0:3).content;
        geometry[@"contentWidth"] = @(panel.size.width);
        geometry[@"contentHeight"] = @(panel.size.height);
        geometry[@"safeWidth"] = @(safe.size.width);
        geometry[@"safeHeight"] = @(safe.size.height);
    }
    {
        NSMutableArray *shoulders = [NSMutableArray array];
        // Switch HID button positions for ZL, L, R and ZR, in display order.
        for (NSNumber *button in @[@8, @6, @7, @9]) {
            CGPoint point = [pad dropCenter:button.intValue];
            CGPoint screen = [pad convertPoint:point toView:owner];
            [shoulders addObject:@{@"x":@(screen.x/owner.bounds.size.width), @"y":@(screen.y/owner.bounds.size.height),
                @"hit":@([pad btnAt:point]), @"diameter":@(2.7*[pad dropR:button.intValue])}];
        }
        geometry[@"shoulders"] = shoulders;
    }
    return geometry;
}
static StarDuoImageRequest imageCallback;
static NSDictionary *currentSnapshot;
static NSMutableDictionary<NSString *, NSDictionary *> *images;
static NSMutableDictionary<NSString *, NSMutableArray *> *requests;
static BOOL keyboardVisible, companionVisible;
static CGImageRef preview;
static int64_t previewRevision;
static __weak UIViewController *rootController;
static UILabel *fpsLabel;
static uint64_t localButtons,remoteButtons;
static int32_t localAxes[4],remoteAxes[4];
static CFTimeInterval remoteInputTime;
static NSTimer *remoteInputTimer;
extern void *starduo_companion_controller(void);
extern void starduo_companion_presentation(int visible);
extern void starduo_controls_editor(void *owner,int portrait);
extern void starduo_controller_mapping_editor(void *owner);
extern void dm_show_stardew_remote_host(void *owner);
extern void starduo_remote_test_start(void);
extern void dm_gamepad_pixel_theme(int enabled);
extern void dm_gamepad_native_surface(BOOL enabled);
extern CGRect dm_gamepad_settings_rect(UIView *parent);
extern CGFloat dm_gamepad_settings_icon_size(void);
extern void dm_gamepad_reset(void);

static BOOL showsFps(void) {
    const char *setting=getenv("DM_SHOW_FPS");
    return setting ? strcmp(setting, "1") == 0 :
        [[NSUserDefaults.standardUserDefaults stringForKey:@"launcher.DM_SHOW_FPS"] isEqualToString:@"1"];
}
void starduo_native_fps(double value) {
    dispatch_async(dispatch_get_main_queue(), ^{
        if (!showsFps()) { fpsLabel.hidden = YES; return; }
        if(!rootController.view.window || value<=0)return;
        if(!fpsLabel){
            fpsLabel=[[UILabel alloc]initWithFrame:CGRectMake(0,0,78,24)];
            fpsLabel.font=[UIFont monospacedDigitSystemFontOfSize:12 weight:UIFontWeightSemibold];
            fpsLabel.textColor=UIColor.whiteColor;fpsLabel.backgroundColor=[UIColor.blackColor colorWithAlphaComponent:.45];
            fpsLabel.textAlignment=NSTextAlignmentCenter;fpsLabel.layer.cornerRadius=4;fpsLabel.clipsToBounds=YES;
            fpsLabel.userInteractionEnabled=NO;fpsLabel.accessibilityIdentifier=@"StarDuoFPS";
        }
        if(fpsLabel.superview!=rootController.view){[fpsLabel removeFromSuperview];[rootController.view addSubview:fpsLabel];}
        fpsLabel.frame=CGRectMake(rootController.view.safeAreaInsets.left+8,rootController.view.safeAreaInsets.top+8,78,24);
        fpsLabel.text=[NSString stringWithFormat:@"%.0f FPS",value];fpsLabel.hidden=NO;
        [rootController.view bringSubviewToFront:fpsLabel];
    });
}

static void action(NSString *name,int64_t argument) {
    if(DMCompanionRemote.shared.clientMode){[DMCompanionRemote.shared action:name argument:argument];return;}
    if(actionCallback)actionCallback(name.UTF8String,argument);
}
void starduo_native_action(const char *name,int64_t argument){action([NSString stringWithUTF8String:name],argument);}
BOOL starduo_moving_item(void){return [currentSnapshot[@"stardew.moveIt.active"] boolValue];}
int starduo_native_pointer_mode(void){return [currentSnapshot[@"stardew.touch.mode"] intValue];}
NSDictionary *starduo_native_world_test_state(void) {
    NSMutableDictionary *state=[NSMutableDictionary new];
    NSString *prefix=@"stardew.touch.test.";
    for(NSString *key in currentSnapshot)
        if([key hasPrefix:prefix])state[[key substringFromIndex:prefix.length]]=currentSnapshot[key];
    state[@"modsChests"]=currentSnapshot[@"stardew.mods.chests"]?:@0;
    state[@"modsInfo"]=currentSnapshot[@"stardew.mods.info"]?:@0;
    state[@"worldReady"]=currentSnapshot[@"stardew.ready"]?:@0;
    NSMutableDictionary *library=[NSMutableDictionary new];
    NSString *libraryPrefix=@"stardew.modlib.";
    for(NSString *key in currentSnapshot)
        if([key hasPrefix:libraryPrefix])library[[key substringFromIndex:libraryPrefix.length]]=currentSnapshot[key];
    state[@"modLibrary"]=library;
    NSMutableDictionary *configuration=[NSMutableDictionary new];
    NSString *configurationPrefix=@"stardew.modconfig.";
    for(NSString *key in currentSnapshot)
        if([key hasPrefix:configurationPrefix])configuration[[key substringFromIndex:configurationPrefix.length]]=currentSnapshot[key];
    state[@"modConfig"]=configuration;
    UIView *root=rootController.view,*game=rootController.childViewControllers.firstObject.view;
    state[@"nativeOpacity"]=@(root.alpha*game.alpha*root.window.alpha);
    state[@"nativeAttached"]=@(rootController && root.window.rootViewController==rootController);
    state[@"nativeRootWidth"]=@(root.bounds.size.width);state[@"nativeRootHeight"]=@(root.bounds.size.height);
    UIView *pad=[rootController valueForKey:@"pad"];
    state[@"nativeControlsHidden"]=@(pad.hidden);
    [state addEntriesFromDictionary:starduo_native_pad_geometry(pad,game)];
    state[@"nativeToolbarBottomFraction"]=@(toolbarBottomFraction);
    state[@"nativeInputEvents"]=@(inputEventCount);
    state[@"nativeWindowRoot"]=root.window.rootViewController?NSStringFromClass(root.window.rootViewController.class):@"";
    return state;
}
extern UIView *starduo_world_touch_view(CGRect bounds);
void starduo_native_callbacks(StarDuoAction a,StarDuoInput input,StarDuoImageRequest image) {
    starduo_rumble_settings();
    actionCallback=a;inputCallback=input;imageCallback=image;
    images=[NSMutableDictionary new];requests=[NSMutableDictionary new];
    starduo_remote_test_start();
    // In the standalone local client, discovery starts in the sharing sheet.
    // Single-player startup must not advertise the iPad on the LAN.
}
void starduo_native_publish(const char *json) {
    NSData *data=[NSData dataWithBytes:json length:strlen(json)];
    id value=[NSJSONSerialization JSONObjectWithData:data options:0 error:nil];
    if([value isKindOfClass:NSDictionary.class]){
        NSMutableDictionary *state=[value mutableCopy];
        state[@"stardew.host.controller"]=@(starduo_physical_pad());
        currentSnapshot=state;
    }
    [[NSNotificationCenter defaultCenter]postNotificationName:@"StarDuoStateChanged" object:nil];
}
int starduo_reuse_inventory_preview(int64_t currentRevision,int64_t nextRevision) {
    // Keep the same pixels, but retire input tokens issued for the previous stack counts.
    if(!preview || previewRevision!=currentRevision)return 0;
    previewRevision=nextRevision;
    return 1;
}
static int starduo_set_preview(NSData *data,int width,int height,int64_t revision) {
    CGDataProviderRef provider=CGDataProviderCreateWithCFData((__bridge CFDataRef)data);
    if(!provider)return 0;
    CGColorSpaceRef space=CGColorSpaceCreateDeviceRGB();
    CGImageRef next=space?CGImageCreate(width,height,8,32,width*4,space,kCGImageAlphaPremultipliedLast,provider,NULL,NO,kCGRenderingIntentDefault):NULL;
    if(space)CGColorSpaceRelease(space);
    CGDataProviderRelease(provider);
    if(!next)return 0;
    if(preview)CGImageRelease(preview);
    preview=next;previewRevision=revision;
    return 1;
}
int starduo_inventory_image(const void *pixels,int width,int height,int64_t revision) {
    if(!pixels||width<=0||height<=0)return 0;
    NSData *data=[NSData dataWithBytes:pixels length:(NSUInteger)width*height*4];
    return starduo_set_preview(data,width,height,revision);
}
void starduo_native_image(const char *rawKey,const void *pixels,int width,int height,int64_t revision) {
    NSString *key=[NSString stringWithUTF8String:rawKey];
    if(!pixels||width<=0||height<=0){
        NSArray *pending=[requests[key] copy];[requests removeObjectForKey:key];
        for(void (^finish)(NSData *,NSUInteger,NSUInteger) in pending)finish(nil,0,0);
        return;
    }
    NSData *data=[NSData dataWithBytes:pixels length:(NSUInteger)width*height*4];
    if([key isEqual:@"__preview"]){
        starduo_set_preview(data,width,height,revision);
        return;
    }
    images[key]=@{@"data":data,@"w":@(width),@"h":@(height)};
    NSArray *pending=[requests[key] copy];[requests removeObjectForKey:key];
    for(void (^completion)(NSData *,NSUInteger,NSUInteger) in pending)completion(data,width,height);
}
void starduo_native_keyboard(int visible){keyboardVisible=visible!=0;}
void starduo_native_notice(const char *message) {
    if(!rootController)return;
    UIAlertController *alert=[UIAlertController alertControllerWithTitle:@"Stardew" message:[NSString stringWithUTF8String:message] preferredStyle:UIAlertControllerStyleAlert];
    [alert addAction:[UIAlertAction actionWithTitle:@"好" style:UIAlertActionStyleDefault handler:nil]];
    [rootController presentViewController:alert animated:YES completion:nil];
}
void starduo_native_resume_failure(int loadingStarted, StarDuoLauncherStart retry) {
    if(!rootController)return;
    NSString *message=loadingStarted
        ?@"请重新打开 Stardew，在「存档中心」的「即时存档」中选择另一份进度。如果刚更改了 Mod，可以先恢复原来的启用状态。"
        :@"这份进度的文件缺失或无法读取。";
    UIAlertController *alert=[UIAlertController alertControllerWithTitle:@"未能读取这份进度" message:message preferredStyle:UIAlertControllerStyleAlert];
    if(retry)
        [alert addAction:[UIAlertAction actionWithTitle:@"恢复上一份可用进度" style:UIAlertActionStyleDefault handler:^(__unused UIAlertAction *action){retry();}]];
    [alert addAction:[UIAlertAction actionWithTitle:@"好" style:UIAlertActionStyleCancel handler:nil]];
    UIViewController *presenter=rootController;
    while(presenter.presentedViewController)presenter=presenter.presentedViewController;
    [presenter presentViewController:alert animated:YES completion:nil];
}

@implementation DMCompanion
+ (instancetype)shared {static DMCompanion *value;static dispatch_once_t once;dispatch_once(&once,^{value=[DMCompanion new];});return value;}
- (BOOL)supported{return YES;}
- (BOOL)adaptivePresentationSupported{return YES;}
- (NSDictionary *)touchWalkCalibration{return @{@"run_magnitude":@0.5,@"axis_dead_zone":@0.1,@"gain":@1};}
- (NSDictionary *)snapshot{return DMCompanionRemote.shared.clientMode?DMCompanionRemote.shared.snapshot:(currentSnapshot?:@{});}
- (void)start{if(!DMCompanionRemote.shared.clientMode)action(@"native_ui_start",0);}
- (void)setVisible:(BOOL)visible{if(DMCompanionRemote.shared.clientMode)return;companionVisible=visible;action(@"native_ui_visible",visible);}
- (void)setRemotePresented:(BOOL)visible{action(@"native_remote_presented",visible);}
- (void)setPresentationAspect:(double)aspect{action(@"native_aspect",(int64_t)(aspect*1000000));}
- (void)setPresentationSuspended:(BOOL)suspended{action(@"native_suspended",suspended);}
- (void)action:(NSString *)name argument:(int64_t)argument{
    if(DMCompanionRemote.shared.clientMode){[DMCompanionRemote.shared action:name argument:argument];return;}
    if([name isEqualToString:@"mod.import"]){dm_gamepad_reset();action(@"native_pointer_release",0);}
    action(name,argument);
}
- (void)image:(NSString *)key completion:(void (^)(NSData *,NSUInteger,NSUInteger))completion {
    if(DMCompanionRemote.shared.clientMode){[DMCompanionRemote.shared image:key completion:completion];return;}
    NSDictionary *image=images[key];
    if(image){completion(image[@"data"],[image[@"w"] unsignedIntegerValue],[image[@"h"] unsignedIntegerValue]);return;}
    if(!imageCallback){completion(nil,0,0);return;}
    if(!requests[key])requests[key]=[NSMutableArray new];
    [requests[key] addObject:[completion copy]];
    if(requests[key].count==1&&imageCallback)imageCallback(key.UTF8String);
}
- (void)framePreview:(BOOL)enabled hold:(BOOL)hold{if(!DMCompanionRemote.shared.clientMode)action(@"native_preview",enabled);}
- (CGImageRef)copyGameFrameForRevision:(int64_t)revision{if(DMCompanionRemote.shared.clientMode)return [DMCompanionRemote.shared copyFrame:revision];return preview&&revision==previewRevision?CGImageRetain(preview):NULL;}
@end

uint64_t dm_companion_title_id(void){return UINT64_C(0x0100E65002BB8000);}
int dm_opmode(void){return 0; /* This UIKit host uses the handheld control layout. */}
void dm_companion_ui_activity(int source,int busy){action(@"native_ui_activity",((int64_t)source<<32)|(unsigned)busy);}
static void publishInput(void){
    int32_t axes[4];for(int i=0;i<4;i++)axes[i]=abs(remoteAxes[i])>abs(localAxes[i])?remoteAxes[i]:localAxes[i];
    inputEventCount++;if(inputCallback)inputCallback(localButtons|remoteButtons,axes[0],axes[1],axes[2],axes[3]);
}
void dm_input_set(uint64_t buttons,int32_t lx,int32_t ly,int32_t rx,int32_t ry){
    @synchronized(DMCompanion.shared){localButtons=buttons;localAxes[0]=lx;localAxes[1]=ly;localAxes[2]=rx;localAxes[3]=ry;publishInput();}
}
void dm_input_remote_reset(void){
    @synchronized(DMCompanion.shared){remoteButtons=0;memset(remoteAxes,0,sizeof remoteAxes);publishInput();}
    [remoteInputTimer invalidate];remoteInputTimer=nil;
}
void dm_input_remote_set(uint64_t buttons,int32_t lx,int32_t ly,int32_t rx,int32_t ry){
    @synchronized(DMCompanion.shared){remoteButtons=buttons;remoteAxes[0]=lx;remoteAxes[1]=ly;remoteAxes[2]=rx;remoteAxes[3]=ry;remoteInputTime=CACurrentMediaTime();publishInput();}
    if(!remoteInputTimer){
        remoteInputTimer=[NSTimer timerWithTimeInterval:.05 repeats:YES block:^(NSTimer *timer){if(CACurrentMediaTime()-remoteInputTime>.35)dm_input_remote_reset();}];
        [NSRunLoop.mainRunLoop addTimer:remoteInputTimer forMode:NSRunLoopCommonModes];
    }
}
void dm_stardew_manual_walk_input(int active){if(active)action(@"native_manual_walk",1);}
void dm_touch_set(const dm_touch *touches,int n){
    if(n>0)action(@"native_pointer",((int64_t)(unsigned)(touches[0].x*65535)<<32)|(unsigned)(touches[0].y*65535));
    else action(@"native_pointer_release",0);
}
unsigned dm_view_touch_context(void){return keyboardVisible?1:0;}
int front_native_keyboard_controls_hidden(unsigned context){return keyboardVisible;}
void front_native_ui_context(unsigned context){/* Visibility is sampled directly by the original control view. */}
int front_controls_full_canvas(void){return !companionVisible;}
BOOL dm_canvas_half_turn(UIViewController *owner){return NO; /* UIKit owns the complete canvas orientation in this host. */}
CGFloat dm_canvas_rotation(UIViewController *owner){return 0; /* Embedded views inherit the root orientation exactly once. */}

// UITextField owns text, selection and IME composition. Physical GCKeyboard
// transitions are a separate stream for XNA bindings and never generate characters.
@interface SDGameTextField : UITextField
@property(nonatomic) BOOL changingMarkedText;
@property(nonatomic,copy) void (^tabHandler)(void);
@end

@implementation SDGameTextField
// This proxy is only for a selected in-game text box, never a focus target
// for UIKit controller navigation.
- (BOOL)canBecomeFocused { return NO; }
- (BOOL)pointInside:(CGPoint)point withEvent:(UIEvent *)event { return NO; }
- (void)setMarkedText:(NSString *)text selectedRange:(NSRange)range {
    self.changingMarkedText = YES;
    [super setMarkedText:text selectedRange:range];
    self.changingMarkedText = NO;
}
- (void)unmarkText {
    [super unmarkText];
    if (starduoDeviceEvent && !self.changingMarkedText)
        [self sendActionsForControlEvents:UIControlEventEditingChanged];
}
- (void)pressesBegan:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event {
    UIKey *key = presses.anyObject.key;
    if (self.tabHandler && !self.markedTextRange && presses.count == 1 &&
        key.keyCode == UIKeyboardHIDUsageKeyboardTab && !(key.modifierFlags & UIKeyModifierCommand)) {
        self.tabHandler();
        return;
    }
    [super pressesBegan:presses withEvent:event];
}
@end

@interface StarDuoCanvasController:UIViewController<UITextFieldDelegate>
@property(nonatomic,strong)UIViewController *game,*companion;
@property(nonatomic,strong)UIView *pad;
@property(nonatomic,strong)UIButton *settings;
@property(nonatomic,strong)UIButton *journalButton,*gameMenuButton;
@property(nonatomic,strong)UIButton *mirrorBack;
@property(nonatomic,strong)NSLayoutConstraint *mirrorBackTop;
@property(nonatomic,strong)UIBarButtonItem *editingDone;
@property(nonatomic)int64_t mirrorRevision;
@property(nonatomic)BOOL portrait;
@property(nonatomic)NSInteger menuState;
@property(nonatomic)CGSize lastSize;
@property(nonatomic,strong)SDGameTextField *textInput;
@property(nonatomic,copy)NSString *committedText;
@property(nonatomic,strong)SDDeviceInput *devices;
@property(nonatomic)BOOL hideDeviceControls;
@property(nonatomic)int64_t textSession;
@end
@implementation StarDuoCanvasController
- (BOOL)canBecomeFirstResponder {return self.devices && !self.textInput.isFirstResponder;}
- (void)restoreGameFocus {
    if (!self.devices || self.textSession || self.presentedViewController || !self.view.window.isKeyWindow) return;
    [self.devices connectKeyboard];
    [self.devices refreshPointer];
    if (!self.isFirstResponder) [self becomeFirstResponder];
}
- (void)viewDidAppear:(BOOL)animated {
    [super viewDidAppear:animated];
    [self restoreGameFocus];
}
- (BOOL)acceptsGameEscape {
    return self.devices && starduoDeviceEvent && self.isFirstResponder &&
        self.viewIfLoaded.window.isKeyWindow && !self.presentedViewController &&
        !self.textSession && !self.textInput.isFirstResponder &&
        UIApplication.sharedApplication.applicationState == UIApplicationStateActive;
}
- (BOOL)canPerformAction:(SEL)action withSender:(id)sender {
    if (action == @selector(starduoEscape:)) return [self acceptsGameEscape];
    return [super canPerformAction:action withSender:sender];
}
- (void)starduoEscape:(UIKeyCommand *)command {
    if ([self acceptsGameEscape]) starduoDeviceEvent(SDEscapeCommand, 0, 0, 0);
}
- (BOOL)ownsKeyPresses:(NSSet<UIPress *> *)presses {
    if (!self.devices || self.textSession || !self.isFirstResponder) return NO;
    for (UIPress *press in presses) {
        if (!press.key || (press.key.modifierFlags & UIKeyModifierCommand) != 0) return NO;
    }
    return YES;
}
- (void)pressesBegan:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event {
    if (!self.textSession && self.isFirstResponder) [self.devices observePresses:presses down:YES];
    if (![self ownsKeyPresses:presses]) [super pressesBegan:presses withEvent:event];
}
- (void)pressesChanged:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event {
    if (![self ownsKeyPresses:presses]) [super pressesChanged:presses withEvent:event];
}
- (void)pressesEnded:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event {
    [self.devices observePresses:presses down:NO];
    if (![self ownsKeyPresses:presses]) [super pressesEnded:presses withEvent:event];
}
- (void)pressesCancelled:(NSSet<UIPress *> *)presses withEvent:(UIPressesEvent *)event {
    [self.devices observePresses:presses down:NO];
    if (![self ownsKeyPresses:presses]) [super pressesCancelled:presses withEvent:event];
}
- (UIInterfaceOrientationMask)supportedInterfaceOrientations{return starduo_game_orientation_mask();}
- (BOOL)shouldAutorotate{return YES;}
- (BOOL)prefersStatusBarHidden{return YES;}
- (void)viewDidLoad {
    [super viewDidLoad];self.view.backgroundColor=UIColor.blackColor;
    [self addChildViewController:self.game];[self.view addSubview:self.game.view];[self.game didMoveToParentViewController:self];
    UIView *touchView=starduo_world_touch_view(self.game.view.bounds);
    [self.game.view addSubview:touchView];
    if (starduoDeviceEvent) {
        self.devices = [[SDDeviceInput alloc] initWithOwner:self gameView:self.game.view touchView:touchView];
        // The focus system can handle Escape without sending a GCKeyboard edge.
        UIKeyCommand *escape = [UIKeyCommand keyCommandWithInput:UIKeyInputEscape
            modifierFlags:0 action:@selector(starduoEscape:)];
        escape.wantsPriorityOverSystemBehavior = YES;
        escape.discoverabilityTitle = @"返回或关闭菜单";
        [self addKeyCommand:escape];
        [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(restoreGameFocus)
            name:UIApplicationDidBecomeActiveNotification object:nil];
    }
    self.companion=(__bridge_transfer UIViewController *)starduo_companion_controller();
    self.companion.view.hidden=YES;
    [self addChildViewController:self.companion];[self.view addSubview:self.companion.view];[self.companion didMoveToParentViewController:self];
    dm_gamepad_pixel_theme(1);self.pad=dm_gamepad_view(self.view.bounds);[self.view addSubview:self.pad];dm_gamepad_native_surface(YES);
    self.settings=[UIButton buttonWithType:UIButtonTypeSystem];
    [self.settings setImage:[UIImage systemImageNamed:@"slider.horizontal.3"] forState:UIControlStateNormal];
    self.settings.accessibilityLabel=@"按键设置";
    self.settings.accessibilityIdentifier=@"stardew.controls.settings";
    self.settings.showsMenuAsPrimaryAction=YES;self.menuState=-1;
    [self.view addSubview:self.settings];
    self.journalButton=[self hudButton:@"任务日志" identifier:@"stardew.hud.journal" action:@selector(openJournal)];
    self.gameMenuButton=[self hudButton:@"游戏菜单" identifier:@"stardew.hud.menu" action:@selector(openGameMenu)];
    self.mirrorBack=[UIButton buttonWithType:UIButtonTypeSystem];
    UIButtonConfiguration *mirrorStyle=UIButtonConfiguration.filledButtonConfiguration;
    mirrorStyle.image=[UIImage systemImageNamed:@"chevron.backward"];
    mirrorStyle.imagePadding=5;
    mirrorStyle.baseBackgroundColor=[UIColor colorWithRed:1 green:.91 blue:.72 alpha:1];
    mirrorStyle.baseForegroundColor=[UIColor colorWithRed:.29 green:.16 blue:.09 alpha:1];
    mirrorStyle.background.strokeColor=[UIColor colorWithRed:.51 green:.31 blue:.16 alpha:1];
    mirrorStyle.background.strokeWidth=1.5;
    self.mirrorBack.configuration=mirrorStyle;
    self.mirrorBack.hidden=YES;
    self.mirrorBack.accessibilityIdentifier=@"stardew.mirror.back";
    [self.mirrorBack addTarget:self action:@selector(returnFromMirrorPage) forControlEvents:UIControlEventTouchUpInside];
    self.mirrorBack.translatesAutoresizingMaskIntoConstraints=NO;
    [self.view addSubview:self.mirrorBack];
    self.mirrorBackTop=[self.mirrorBack.topAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.topAnchor constant:4];
    [NSLayoutConstraint activateConstraints:@[
        [self.mirrorBack.leadingAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.leadingAnchor constant:8],
        self.mirrorBackTop,
        [self.mirrorBack.heightAnchor constraintGreaterThanOrEqualToConstant:44]
    ]];
    self.textInput=[[SDGameTextField alloc]initWithFrame:CGRectMake(0,-100,1,1)];
    if (self.devices) {
        self.textInput.textColor = self.textInput.tintColor = UIColor.clearColor;
        __weak StarDuoCanvasController *canvas = self;
        self.textInput.tabHandler = ^{
            [canvas textChanged];
            action(@"native_text_tab", canvas.textSession);
        };
    }
    self.textInput.delegate=self;self.textInput.autocorrectionType=UITextAutocorrectionTypeNo;
    self.textInput.autocapitalizationType=UITextAutocapitalizationTypeNone;self.textInput.returnKeyType=UIReturnKeyDone;
    [self.textInput addTarget:self action:@selector(textChanged) forControlEvents:UIControlEventEditingChanged];
    UIToolbar *accessory=[[UIToolbar alloc]initWithFrame:CGRectMake(0,0,100,44)];
    self.editingDone=[[UIBarButtonItem alloc]initWithTitle:@"完成" style:UIBarButtonItemStyleDone target:self action:@selector(finishText)];
    self.editingDone.accessibilityIdentifier=@"stardew.text.done";
    accessory.items=@[[UIBarButtonItem flexibleSpaceItem],self.editingDone];
    self.textInput.inputAccessoryView=accessory;[self.view addSubview:self.textInput];
    [[NSNotificationCenter defaultCenter]addObserver:self selector:@selector(suspend) name:UIApplicationWillResignActiveNotification object:nil];
    [[NSNotificationCenter defaultCenter]addObserver:self selector:@selector(refreshMenu) name:@"StarDuoStateChanged" object:nil];
    [[NSNotificationCenter defaultCenter]addObserver:self selector:@selector(padDidChange) name:@"StarDuoPadChanged" object:nil];
    [[NSNotificationCenter defaultCenter]addObserver:self selector:@selector(padDidChange) name:@"DmTouchProfileChanged" object:nil];
    [self refreshMenu];
}
- (void)padDidChange {[self.view setNeedsLayout];}
- (UIButton *)hudButton:(NSString *)label identifier:(NSString *)identifier action:(SEL)selector {
    UIButton *button=[UIButton buttonWithType:UIButtonTypeCustom];
    button.accessibilityLabel=label;button.accessibilityIdentifier=identifier;button.hidden=YES;
    button.multipleTouchEnabled=NO;
    [button addTarget:self action:selector forControlEvents:UIControlEventTouchUpInside];
    [self.view insertSubview:button belowSubview:self.settings];
    return button;
}
- (void)openJournal {action(@"hud.journal",0);}
- (void)openGameMenu {action(@"hud.menu",0);}
- (void)toggleLandscapePad {
    NSUserDefaults *prefs=NSUserDefaults.standardUserDefaults;
    [prefs setBool:![prefs boolForKey:@"StarDuo.HideLandscapePad"] forKey:@"StarDuo.HideLandscapePad"];
    dm_gamepad_reset();
    [self.view setNeedsLayout];[self.view layoutIfNeeded];
}
- (void)editControls {starduo_controls_editor((__bridge void *)self,self.portrait);}
- (void)suspend {
    dm_gamepad_reset();action(@"native_pointer_release",0);
}
- (void)textChanged {
    NSString *text = self.textInput.text ?: @"";
    if (self.devices) {
        if (!self.textSession || self.textInput.changingMarkedText || self.textInput.markedTextRange ||
            [self.committedText isEqualToString:text]) return;
        self.committedText = text;
    }
    action([@"native_text/" stringByAppendingString:text],self.textSession);
}
- (BOOL)textFieldShouldBeginEditing:(UITextField *)field {
    return field != self.textInput || self.textSession != 0;
}
- (void)finishText {[self.textInput resignFirstResponder];}
- (void)textFieldDidEndEditing:(UITextField *)field {
    if(!self.textSession)return;
    [self textChanged];
    action(@"native_text_done",self.textSession);
    self.textSession=0;
    keyboardVisible=NO;
}
- (void)returnFromMirrorPage {action(@"hud.mirrorBack",self.mirrorRevision);}
- (void)setMirrorPage:(int)page revision:(int64_t)revision {
    self.mirrorRevision=revision;
    self.mirrorBack.hidden=page==0;
    self.mirrorBackTop.constant=showsFps()?36:4;
    NSString *title=page==1?@"返回镜子":page==3?@"返回穿搭":@"返回";
    UIButtonConfiguration *style=self.mirrorBack.configuration;
    style.title=title;
    self.mirrorBack.configuration=style;
    UIToolbar *bar=(UIToolbar *)self.textInput.inputAccessoryView;
    NSMutableArray *items=[NSMutableArray array];
    if(page){
        UIBarButtonItem *back=[[UIBarButtonItem alloc]initWithTitle:title style:UIBarButtonItemStylePlain target:self action:@selector(returnFromMirrorPage)];
        back.accessibilityIdentifier=@"stardew.mirror.keyboardBack";
        [items addObject:back];
    }
    [items addObjectsFromArray:@[[UIBarButtonItem flexibleSpaceItem],self.editingDone]];
    bar.items=items;
}
- (BOOL)textFieldShouldReturn:(UITextField *)field {
    if (self.devices && GCKeyboard.coalescedKeyboard) {
        if (field.markedTextRange || self.textInput.changingMarkedText) return NO;
        [self textChanged];
        action(@"native_text_return", self.textSession);
    }
    [self finishText];
    return NO;
}
static UIAction *farmAction(NSString *title, NSString *command, NSString *stateKey, BOOL enabled) {
    UIAction *item=[UIAction actionWithTitle:title image:nil identifier:nil handler:^(UIAction *sender) {
        dm_gamepad_reset();
        action(command,stateKey && ![currentSnapshot[stateKey] boolValue] ? 1 : 0);
    }];
    if(stateKey)item.state=[currentSnapshot[stateKey] boolValue]?UIMenuElementStateOn:UIMenuElementStateOff;
    if(!enabled)item.attributes=UIMenuElementAttributesDisabled;
    return item;
}
static UIMenu *farmHelpersMenu(void) {
    UIDeferredMenuElement *rows=[UIDeferredMenuElement elementWithUncachedProvider:^(void (^complete)(NSArray<UIMenuElement *> *)) {
        BOOL free=![currentSnapshot[@"stardew.helper.busy"] boolValue];
        BOOL allowed=free && [currentSnapshot[@"stardew.helper.available"] boolValue];
        UIMenu *common=[UIMenu menuWithTitle:@"" image:nil identifier:nil options:UIMenuOptionsDisplayInline children:@[
            farmAction(@"恢复生命与体力",@"helper_heal",nil,allowed),
            farmAction(@"增加 10000 金",@"helper_money",nil,allowed),
            farmAction(@"无限体力",@"helper_energy",@"stardew.helper.energy",allowed),
            farmAction(@"锁定时间",@"helper_freeze",@"stardew.helper.freeze",allowed),
            farmAction(@"快速行走",@"helper_speed",@"stardew.helper.speed",allowed),
            farmAction(@"保存进度",@"stardew_checkpoint",nil,allowed),
            farmAction(@"自动战斗",@"stardew_auto_combat",@"stardew.combat.enabled",free && [currentSnapshot[@"stardew.ready"] boolValue])]];
        UIMenu *farm=[UIMenu menuWithTitle:@"农场操作" children:@[
            farmAction(@"催熟本地图作物",@"helper_grow",nil,allowed),
            farmAction(@"浇灌本地图耕地",@"helper_water",nil,allowed),
            farmAction(@"领取资源包",@"helper_resources",nil,allowed),
            farmAction(@"全技能升一级",@"helper_skills",nil,allowed),
            farmAction(@"村民十心好感",@"helper_friends",nil,allowed)]];
        complete(@[common,farm]);
    }];
    return [UIMenu menuWithTitle:@"农场辅助" image:[UIImage systemImageNamed:@"leaf"] identifier:nil options:0 children:@[rows]];
}
static UIMenu *moveItMenu(void) {
    // Resolve toggles and undo availability on each open, including gamepad changes.
    UIDeferredMenuElement *rows=[UIDeferredMenuElement elementWithUncachedProvider:^(void (^complete)(NSArray<UIMenuElement *> *)) {
        BOOL moving=[currentSnapshot[@"stardew.moveIt.active"] boolValue];
        BOOL allowed=![currentSnapshot[@"stardew.helper.busy"] boolValue] && [currentSnapshot[@"stardew.helper.available"] boolValue];
        BOOL enabled=allowed || moving;
        complete(@[
            farmAction(moving?@"取消搬移":@"开始搬移",@"stardew_move_it",@"stardew.moveIt.active",enabled),
            farmAction(@"框选多件",@"stardew_move_multi",@"stardew.moveIt.multi",enabled),
            farmAction(@"复制模式",@"stardew_move_copy",@"stardew.moveIt.copy",enabled),
            farmAction(@"连续搬移",@"stardew_move_repeat",@"stardew.moveIt.repeat",enabled),
            farmAction(@"撤销上次搬移",@"stardew_move_undo",nil,allowed && [currentSnapshot[@"stardew.moveIt.undo"] boolValue]),
            farmAction(@"选区历史",@"stardew_move_history",nil,enabled)
        ]);
    }];
    return [UIMenu menuWithTitle:@"搬移物品" image:[UIImage systemImageNamed:@"arrow.up.and.down.and.arrow.left.and.right"]
                      identifier:@"stardew.moveIt.menu" options:0 children:@[rows]];
}
- (void)refreshMenu {
    NSInteger flags=([currentSnapshot[@"stardew.mods.chests"] boolValue]?1:0)|([currentSnapshot[@"stardew.mods.info"] boolValue]?2:0)|([currentSnapshot[@"stardew.ready"] boolValue]?4:0);
    BOOL hideLandscape=[NSUserDefaults.standardUserDefaults boolForKey:@"StarDuo.HideLandscapePad"];
    if(!self.portrait)flags|=8;if(hideLandscape)flags|=16;
    NSInteger radiance=[currentSnapshot[@"stardew.mods.radiance"] integerValue];
    BOOL hasMoveIt=[currentSnapshot[@"stardew.moveIt.available"] boolValue];
    if(hasMoveIt)flags|=32;
    flags|=radiance<<6;
    if(flags==self.menuState)return;self.menuState=flags;__weak typeof(self) weak=self;
    NSMutableArray *entries=[NSMutableArray new];
    if(!self.portrait){
        UIAction *toggle=[UIAction actionWithTitle:hideLandscape?@"显示屏幕按键":@"隐藏屏幕按键"
            image:[UIImage systemImageNamed:hideLandscape?@"eye":@"eye.slash"] identifier:nil
            handler:^(UIAction *a){[weak toggleLandscapePad];}];
        [entries addObject:toggle];
        [entries addObject:farmHelpersMenu()];
    }
    if(hasMoveIt)[entries addObject:moveItMenu()];
    [entries addObject:[UIAction actionWithTitle:@"按键布局与慢走区域" image:[UIImage systemImageNamed:@"gamecontroller"] identifier:nil handler:^(UIAction *a){[weak editControls];}]];
    [entries addObject:[UIAction actionWithTitle:@"手柄按键映射" image:[UIImage systemImageNamed:@"arrow.left.arrow.right"] identifier:nil handler:^(UIAction *a){
        if(weak)starduo_controller_mapping_editor((__bridge void *)weak);
    }]];
    [entries addObject:[UIAction actionWithTitle:@"iPhone 副屏" image:[UIImage systemImageNamed:@"iphone"] identifier:nil handler:^(UIAction *a){dm_show_stardew_remote_host((__bridge void *)weak);}]];
    if(flags&1){
        UIAction *item=[UIAction actionWithTitle:@"随处开箱" image:[UIImage systemImageNamed:@"shippingbox"] identifier:nil handler:^(UIAction *a){dm_gamepad_reset();action(@"host.key.B",0);}];
        if(!(flags&4))item.attributes=UIMenuElementAttributesDisabled;[entries addObject:item];
    }
    if(flags&2){
        UIAction *item=[UIAction actionWithTitle:@"UI Info Suite 2 设置" image:[UIImage systemImageNamed:@"info.circle"] identifier:nil handler:^(UIAction *a){dm_gamepad_reset();action(@"mod.info_suite",0);}];
        if(!(flags&4))item.attributes=UIMenuElementAttributesDisabled;[entries addObject:item];
    }
    if(radiance){
        UIAction *item=[UIAction actionWithTitle:@"SDV 调色盘" image:[UIImage systemImageNamed:@"paintpalette"] identifier:nil
            handler:^(UIAction *a){dm_gamepad_reset();action(@"hud.radiance",0);}];
        if(radiance!=2)item.attributes=UIMenuElementAttributesDisabled;
        [entries addObject:item];
    }
    self.settings.menu=[UIMenu menuWithTitle:@"Stardew" children:entries];
}
- (void)viewDidLayoutSubviews {
    [super viewDidLayoutSubviews];CGSize size=self.view.bounds.size;
    BOOL supportsPortrait=(self.supportedInterfaceOrientations & UIInterfaceOrientationMaskPortrait)!=0;
    BOOL portrait=supportsPortrait && size.height>size.width;
    if(!CGSizeEqualToSize(size,self.lastSize)){NSLog(@"StarDuo canvas %@ portrait=%d",NSStringFromCGSize(size),portrait);self.lastSize=size;}
    self.portrait=portrait;CGFloat split=portrait?floor(size.height*.5):size.height;
    BOOL resized=!CGSizeEqualToSize(self.game.view.bounds.size,CGSizeMake(size.width,split));
    self.game.view.frame=CGRectMake(0,0,size.width,split);
    if (resized) [self.devices refreshPointer];
    // Give the hardware input method a visible, noninteractive candidate anchor.
    if (self.devices) self.textInput.frame = CGRectMake(floor(size.width / 2), MAX(0, split - 64), 2, 24);
    hudLandscape=size.width>size.height;
    phoneLandscape=!supportsPortrait && hudLandscape;
    CGRect gameBounds=self.game.view.bounds;
    CGRect safe=[self.game.view convertRect:self.view.safeAreaLayoutGuide.layoutFrame fromView:self.view];
    safe=CGRectIntersection(gameBounds,safe);
    if(CGRectIsEmpty(safe))safe=gameBounds;
    if(!CGRectIsEmpty(gameBounds)){
        BOOL phoneEdgesChanged=updatePhoneHudGeometry(self.game.view);
        CGRect unit=CGRectMake((CGRectGetMinX(safe)-CGRectGetMinX(gameBounds))/gameBounds.size.width,
            (CGRectGetMinY(safe)-CGRectGetMinY(gameBounds))/gameBounds.size.height,
            safe.size.width/gameBounds.size.width,safe.size.height/gameBounds.size.height);
        if(phoneEdgesChanged||!CGRectEqualToRect(hudSafeUnit,unit)||!CGSizeEqualToSize(hudCanvasSize,gameBounds.size)){
            hudCanvasSize=gameBounds.size;
            if(++hudRevision==0)hudRevision=1;
            hudActionsVisible=NO; // The next game draw supplies anchors for this safe area.
            hudHealthFraction=0;
            [self.pad setNeedsLayout];
        }
        hudSafeUnit=unit;
    }
    self.pad.hidden=self.hideDeviceControls || (!portrait && [NSUserDefaults.standardUserDefaults boolForKey:@"StarDuo.HideLandscapePad"]);
    [self refreshMenu];
    UIWindow *window=self.view.window;
    toolbarBottomFraction=0;
    if(!portrait && window && split>0){
        CGRect gameRect=[self.game.view convertRect:self.game.view.bounds toView:window];
        CGFloat clearance=MAX(18,window.safeAreaInsets.bottom+10);
        CGFloat overlap=CGRectGetMaxY(gameRect)-(CGRectGetMaxY(window.bounds)-clearance);
        toolbarBottomFraction=MIN(.25,MAX(0,overlap)/CGRectGetHeight(gameRect));
    }
    self.companion.view.frame=CGRectMake(0,split,size.width,size.height-split);self.companion.view.hidden=!portrait;
    self.pad.frame=self.view.bounds;dm_gamepad_presentation(portrait,NO);
    dm_gamepad_companion_frame(self.view,portrait?self.companion.view.frame:CGRectZero);
    updateHudControlBounds(self.pad,self.game.view,hudLandscape);
    [self layoutHudActions];
    self.settings.frame=dm_gamepad_settings_rect(self.view);
    self.settings.hidden=self.hideDeviceControls || CGRectIsEmpty(self.settings.frame);
    self.settings.layer.cornerRadius=self.settings.bounds.size.height/2;
    self.settings.backgroundColor=portrait?[UIColor colorWithRed:1 green:.98 blue:.88 alpha:1]:[UIColor colorWithWhite:0 alpha:.16];
    self.settings.tintColor=portrait?[UIColor colorWithRed:.28 green:.34 blue:.26 alpha:1]:[UIColor colorWithWhite:1 alpha:.7];
    [self.settings setPreferredSymbolConfiguration:[UIImageSymbolConfiguration configurationWithPointSize:dm_gamepad_settings_icon_size() weight:UIImageSymbolWeightRegular] forImageInState:UIControlStateNormal];
    starduo_companion_presentation(portrait);
    [[DMCompanion shared]setVisible:portrait];
    [[NSNotificationCenter defaultCenter]postNotificationName:@"StarDuoCanvasResized" object:nil];
}
- (void)viewSafeAreaInsetsDidChange {
    [super viewSafeAreaInsetsDidChange];
    [self.view setNeedsLayout];
}
- (void)layoutHudActions {
    UIView *game=self.game.view;
    CGSize size=game.bounds.size;
    BOOL valid=!self.hideDeviceControls && hudActions.halfWidth>0 && size.width>0 && size.height>0;
    self.journalButton.hidden=!valid||!hudActionsVisible||!hudActions.hasQuest;
    self.gameMenuButton.hidden=!valid||!hudActionsVisible;
    if(!valid){hudActionCorner=CGPointMake(1,0);return;}
    CGAffineTransform scale=CGAffineTransformMakeScale(size.width,size.height);
    CGRect safe=CGRectApplyAffineTransform(hudSafeUnit,scale);
    CGRect board=hudRect(hudActions.clock,size),plaques=CGRectNull;
    CGFloat w=MIN(safe.size.width,MAX(44,2*hudActions.halfWidth*size.width));
    CGFloat h=MIN(safe.size.height,MAX(44,2*hudActions.halfHeight*size.height));
    CGFloat seam=(hudActions.questY+hudActions.menuY)*size.height/2;
    for(UIButton *button in @[self.journalButton,self.gameMenuButton]){
        BOOL journal=button==self.journalButton;
        if(journal&&!hudActions.hasQuest)continue;
        CGFloat y=(journal?hudActions.questY:hudActions.menuY)*size.height-h/2;
        y=MAX(CGRectGetMinY(safe),MIN(CGRectGetMaxY(safe)-h,y));
        if(hudActions.hasQuest){
            y=journal?MIN(y,seam-h):MAX(y,seam);
        }
        CGRect band=safe;
        if(phoneLandscape)band.size.width=MAX(0,starduo_phone_hud_right(y/size.height,(y+h)/size.height)*size.width-CGRectGetMinX(band));
        CGFloat left=MAX(CGRectGetMinX(band),MIN(CGRectGetMaxX(band)-w,hudActions.x*size.width-w/2));
        CGRect hit=CGRectIntersection(band,CGRectMake(left,y,w,h));
        if(CGRectIsEmpty(hit)){button.hidden=YES;continue;}
        plaques=CGRectUnion(plaques,hit);
        CGRect frame=[game convertRect:hit toView:self.view];
        if(!CGRectEqualToRect(frame,button.frame))button.frame=frame;
    }
    // Include the 44-point targets and safe-area adjustments in game coordinates.
    hudActionCorner=CGRectIsNull(plaques)?CGPointMake(1,0):
        CGPointMake(CGRectGetMinX(plaques)/size.width,CGRectGetMaxY(plaques)/size.height);
    CGRect clock=[game convertRect:board toView:self.pad];
    CGRect buffs=CGRectNull;
    if(hudActions.buffs.width>0)buffs=[game convertRect:hudRect(hudActions.buffs,size) toView:self.pad];
    if(!CGRectIsNull(plaques))plaques=[game convertRect:plaques toView:self.pad];
    if(!CGRectEqualToRect(clock,hudClockFrame)||!CGRectEqualToRect(plaques,hudPlaqueFrame)||!CGRectEqualToRect(buffs,hudBuffFrame)){
        hudClockFrame=clock;hudPlaqueFrame=plaques;hudBuffFrame=buffs;[self.pad setNeedsLayout];
    }
}
@end
void starduo_mirror_navigation(int page,int64_t revision) {
    [(StarDuoCanvasController *)rootController setMirrorPage:page revision:revision];
}
void starduo_hud_layout(const HudActions *layout){
    if(layout->canvas && layout->canvas!=hudRevision)return;
    hudActionsVisible=layout->canvas!=0;
    // Keep the controls in place while a menu temporarily hides the plaques.
    if(hudActionsVisible)hudActions=*layout;
    StarDuoCanvasController *root=(StarDuoCanvasController *)rootController;
    if(root.isViewLoaded)[root layoutHudActions];
}
void starduo_pad_health_left(float fraction){
    if(fraction<=0 || fraction>1 || fabs(hudHealthFraction-fraction)<.0002)return;
    hudHealthFraction=fraction;
    StarDuoCanvasController *canvas=(StarDuoCanvasController *)rootController;
    [canvas.pad setNeedsLayout];
    if(canvas && UIDevice.currentDevice.userInterfaceIdiom==UIUserInterfaceIdiomPad)
        updateHudControlBounds(canvas.pad,canvas.game.view,hudLandscape);
}
CGFloat starduo_hud_health_edge(UIView *pad){
    if(hudHealthFraction>0)return pad.bounds.size.width*hudHealthFraction;
    CGFloat scale=MAX(1,(pad.window.screen ?: UIScreen.mainScreen).scale);
    CGFloat right=CGRectGetMaxX(hudSafeUnit),bottom=CGRectGetMaxY(hudSafeUnit);
    if(phoneLandscape && pad.bounds.size.height>0)
        right=starduo_phone_hud_right(bottom-240/(scale*pad.bounds.size.height),bottom-16/(scale*pad.bounds.size.height));
    return pad.bounds.size.width*right-112/scale;
}
// Keep A by the gauges. On a short canvas, first try moving down before
// moving the diamond left of a plaque that would cover one of its keys.
CGPoint starduo_hud_face_center(UIView *pad,CGPoint center,CGFloat gap,CGFloat radius){
    CGRect safe=UIEdgeInsetsInsetRect(pad.bounds,pad.gamepadInsets);
    CGFloat top=CGRectGetMinY(safe)+gap+radius,bottom=MAX(top,CGRectGetMaxY(safe)-gap-radius);
    center.y=MAX(top,MIN(center.y,bottom));
    CGRect obstacles[]={hudClockFrame,hudPlaqueFrame,hudBuffFrame};
    CGPoint keys[]={{gap,0},{0,gap},{0,-gap},{-gap,0}};
    CGFloat down=center.y,left=center.x;
    BOOL overlaps=NO;
    for(int i=0;i<3;i++){
        if(CGRectIsEmpty(obstacles[i]))continue;
        CGRect avoid=CGRectInset(obstacles[i],-radius-4,-radius-4);
        for(int k=0;k<4;k++){
            CGPoint key=CGPointMake(center.x+keys[k].x,center.y+keys[k].y);
            if(CGRectContainsPoint(avoid,key))overlaps=YES;
            // A vertical move must clear every key in the same column, even
            // one initially above the board. Apply the same rule horizontally.
            if(key.x>=CGRectGetMinX(avoid)&&key.x<CGRectGetMaxX(avoid)&&key.y<CGRectGetMaxY(avoid))
                down=MAX(down,CGRectGetMaxY(avoid)-keys[k].y);
            if(key.y>=CGRectGetMinY(avoid)&&key.y<CGRectGetMaxY(avoid)&&key.x>=CGRectGetMinX(avoid))
                left=MIN(left,CGRectGetMinX(avoid)-keys[k].x);
        }
    }
    if(overlaps){
        if(down<=bottom)center.y=down;
        else center.x=MIN(center.x,MAX(CGRectGetMinX(safe)+gap+radius,left));
    }
    return center;
}

// Solve for the outer shoulder of a pair. Mirror the same space on the left
// so both rows stay level, including when the clock moves on a small map.
CGPoint starduo_hud_shoulder_anchor(CGPoint outer,BOOL right,CGFloat step,CGFloat radius,CGRect safe,CGRect middle){
    CGFloat mid=CGRectGetMidX(safe);
    CGFloat maxX=CGRectGetMaxX(safe)-radius;
    CGFloat minX=MIN(maxX,mid+step+radius);
    CGFloat x=MAX(minX,MIN(maxX,right?outer.x:2*mid-outer.x));
    CGFloat minY=CGRectGetMinY(safe)+radius,maxY=MAX(minY,CGRectGetMaxY(safe)-radius);
    CGFloat y=MAX(minY,MIN(maxY,outer.y));
    CGRect clock=CGRectUnion(hudClockFrame,hudPlaqueFrame);
    if(!CGRectIsEmpty(clock))clock=CGRectInset(clock,-4,-4);
    CGRect buffs=CGRectIsEmpty(hudBuffFrame)?CGRectZero:CGRectInset(hudBuffFrame,-4,-4);
    CGFloat rows[]={y,CGRectGetMaxY(middle)+radius+1,CGRectGetMaxY(buffs)+radius+1,
        CGRectGetMaxY(clock)+radius+1,CGRectGetMinY(clock)-radius-1};
    CGFloat columns[]={x,CGRectGetMinX(clock)-radius-1,CGRectGetMaxX(clock)+step+radius+1,
        CGRectGetMaxX(middle)+step+radius+1,CGRectGetMinX(buffs)-radius-1,CGRectGetMaxX(buffs)+step+radius+1};
    for(size_t i=0;i<sizeof(rows)/sizeof(rows[0]);i++){
        if(rows[i]<minY||rows[i]>maxY)continue;
        CGFloat best=x,distance=CGFLOAT_MAX;
        for(size_t j=0;j<sizeof(columns)/sizeof(columns[0]);j++){
            CGFloat candidate=columns[j];
            if(candidate<minX||candidate>maxX||fabs(candidate-x)>=distance)continue;
            CGRect row=CGRectMake(candidate-step-radius,rows[i]-radius,step+2*radius,2*radius);
            if(CGRectIntersectsRect(row,clock)||CGRectIntersectsRect(row,middle)||CGRectIntersectsRect(row,buffs))continue;
            best=candidate;distance=fabs(candidate-x);
        }
        if(distance<CGFLOAT_MAX)return CGPointMake(right?best:2*mid-best,rows[i]);
    }
    return CGPointMake(right?x:2*mid-x,y);
}
// Previous releases measured horizontal ABXY offsets from the screen corner.
// Rebase that single coordinate once when switching to the health-bar anchor.
static void rebaseLandscapeFace(void) {
    NSUserDefaults *defaults=NSUserDefaults.standardUserDefaults;
    if([defaults boolForKey:@"StarDuo.HealthAnchoredFaceV1"])return;
    NSData *data=[defaults dataForKey:@"DmTouchLandscapeV1"];
    if(data){
        NSMutableDictionary *profile=[NSJSONSerialization JSONObjectWithData:data options:NSJSONReadingMutableContainers error:nil];
        NSMutableDictionary *face=[profile isKindOfClass:NSDictionary.class]&&[profile[@"offsets"] isKindOfClass:NSDictionary.class]?profile[@"offsets"][@"face"]:nil;
        if([face isKindOfClass:NSMutableDictionary.class]&&[face[@"x"] doubleValue]!=0){
            face[@"x"]=@0;
            NSData *updated=[NSJSONSerialization dataWithJSONObject:profile options:0 error:nil];
            if(updated)[defaults setObject:updated forKey:@"DmTouchLandscapeV1"];
        }
    }
    [defaults setBool:YES forKey:@"StarDuo.HealthAnchoredFaceV1"];
}
void starduo_native_attach(void *rawController) {
    UIViewController *game=(__bridge UIViewController *)rawController;UIWindow *window=game.view.window;
    if(!window)return;
    rebaseLandscapeFace();
    StarDuoCanvasController *existing=(StarDuoCanvasController *)rootController;
    if(existing && existing.game==game){
        if(window.rootViewController!=existing){
            NSLog(@"StarDuo restoring companion root after %@",NSStringFromClass(window.rootViewController.class));
            if(game.view.superview!=existing.view)[existing.view insertSubview:game.view atIndex:0];
            window.rootViewController=existing;[window makeKeyAndVisible];[existing.view setNeedsLayout];
        }
        return;
    }
    if(game.parentViewController){[game willMoveToParentViewController:nil];[game.view removeFromSuperview];[game removeFromParentViewController];}
    StarDuoCanvasController *root=[StarDuoCanvasController new];root.game=game;rootController=root;
    window.rootViewController=root;[window makeKeyAndVisible];[root restoreGameFocus];
}
void dm_gamepad_layout_editor(void){if(rootController)starduo_controls_editor((__bridge void *)rootController,((StarDuoCanvasController *)rootController).portrait);}
void starduo_device_controls(int hide) {
    StarDuoCanvasController *root=(StarDuoCanvasController *)rootController;
    if (root.hideDeviceControls == (hide != 0)) return;
    root.hideDeviceControls = hide != 0;
    [root.view setNeedsLayout];
    [root.devices refreshPointer];
}
void starduo_native_keyboard_focus(int64_t session,const char *text) {
    StarDuoCanvasController *root=(StarDuoCanvasController *)rootController;if(!root)return;
    if(session==0){
        root.textSession=0;[root.textInput resignFirstResponder];keyboardVisible=NO;
        [root restoreGameFocus];return;
    }
    if(root.textSession==session)return;
    root.textSession=session;
    root.committedText=[NSString stringWithUTF8String:text];
    root.textInput.text=root.committedText;
    keyboardVisible=YES;[root.textInput becomeFirstResponder];
}
