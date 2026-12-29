#import "Bridge.h"
#import "DeviceInput.h"
#import "WorldDrag.h"
#include <math.h>
#include <stdlib.h>
#include <string.h>

// Only the game canvas owns this view. The original controls and companion
// retain their source, layout, hit regions, and input handling.
extern int starduo_native_pointer_mode(void);
extern BOOL starduo_moving_item(void);
extern void starduo_native_action(const char *name,int64_t argument);
extern NSDictionary *starduo_native_world_test_state(void);
static CGRect toolbarFirst;
static CGFloat toolbarStep;
static int toolbarCount;
static CGRect openMenuBounds;
static int openMenuToken;
typedef struct { float x,y,w,h; } SDRegion;
typedef struct { SDRegion top,bag,controls; int active; } SDChestRegions;
static SDChestRegions chestRegions;
void starduo_chest_regions(const SDChestRegions *regions){chestRegions=*regions;}
static BOOL chestRegionContains(SDRegion box,CGPoint p){
    return box.w>0&&box.h>0&&CGRectContainsPoint(CGRectMake(box.x,box.y,box.w,box.h),p);
}
static BOOL insideOpenMenu(CGPoint unit){
    if(!chestRegions.active)return CGRectContainsPoint(openMenuBounds,unit);
    return chestRegionContains(chestRegions.top,unit)||chestRegionContains(chestRegions.bag,unit)||chestRegionContains(chestRegions.controls,unit);
}
static __weak UIView *worldTouchSurface;
typedef int (*VirtualKeyboardHit)(float, float);
static VirtualKeyboardHit virtualKeyboardHit;
void starduo_virtual_keyboard_hits(VirtualKeyboardHit callback) { virtualKeyboardHit = callback; }
static BOOL virtualKeyAt(CGPoint unit) {
    return virtualKeyboardHit && virtualKeyboardHit((float)unit.x, (float)unit.y);
}
void starduo_menu_bounds(float left,float top,float right,float bottom,int token){
    openMenuBounds=CGRectMake(left,top,right-left,bottom-top);openMenuToken=token;
}
BOOL starduo_direct_menu_hit(UIView *controlSurface, CGPoint point) {
    UIView *world = worldTouchSurface;
    if((!openMenuToken && !virtualKeyboardHit) || !world.window || world.window != controlSurface.window)return NO;
    CGPoint local = [controlSurface convertPoint:point toView:world];
    CGRect bounds = world.bounds;
    if(CGRectIsEmpty(bounds) || !CGRectContainsPoint(bounds,local))return NO;
    CGPoint unit=CGPointMake((local.x-CGRectGetMinX(bounds))/CGRectGetWidth(bounds),
                             (local.y-CGRectGetMinY(bounds))/CGRectGetHeight(bounds));
    return (openMenuToken && insideOpenMenu(unit)) || virtualKeyAt(unit);
}
void starduo_toolbar_layout(float x,float y,float w,float h,float step,int count){
    toolbarFirst=CGRectMake(x,y,w,h);toolbarStep=step;toolbarCount=count;
}

@interface StarDuoWorldTouchView : UIView<UIGestureRecognizerDelegate>
@end
@implementation StarDuoWorldTouchView {
    NSMutableArray<UITouch *> *_active;
    UITouch *_primary;
    CGPoint _start,_last;
    SDDragHistory _dragHistory;
    NSTimer *_holdTimer;
    UIPinchGestureRecognizer *_pinch;
    int _mode;
    int _menuToken;
    CGRect _toolbarRow;
    CGFloat _toolbarPitch,_toolbarWidth;
    int _toolbarSlots;
    BOOL _dragging,_holding,_pinching,_cameraActive,_suppressRemaining,_testMode;
    NSUInteger _pinchCount,_pinchChanges,_maxPinchTouches,_maxDirectTouches;
    NSUInteger _quickReleases,_settledReleases;
    CGFloat _lastScale;
    UIEventType _lastEventType;
    NSString *_pinchPhase;
}
- (instancetype)initWithFrame:(CGRect)frame {
    if((self=[super initWithFrame:frame])) {
        self.multipleTouchEnabled=YES;self.backgroundColor=UIColor.clearColor;
        self.autoresizingMask=UIViewAutoresizingFlexibleWidth|UIViewAutoresizingFlexibleHeight;
        _active=[NSMutableArray new];_lastScale=1;_pinchPhase=@"idle";
        _pinch=[[UIPinchGestureRecognizer alloc]initWithTarget:self action:@selector(pinchChanged:)];
        _pinch.delegate=self;
        // Recognition must not cancel walking or synthesize a single-finger
        // target when either pinch finger lifts.
        _pinch.cancelsTouchesInView=NO;
        _pinch.delaysTouchesBegan=NO;_pinch.delaysTouchesEnded=NO;
        [self addGestureRecognizer:_pinch];
        [[NSNotificationCenter defaultCenter]addObserver:self selector:@selector(resetInput)
            name:UIApplicationWillResignActiveNotification object:nil];
        const char *test=getenv("STARDUO_PINCH_UI_TEST"),*companionTest=getenv("STARDUO_COMPANION_UI_TEST"),*editorTest=getenv("STARDUO_EDITOR_UI_TEST");
        _testMode=(test&&strcmp(test,"1")==0)||(companionTest&&strcmp(companionTest,"1")==0)||(editorTest&&strcmp(editorTest,"1")==0);
        if(_testMode){self.isAccessibilityElement=YES;self.accessibilityIdentifier=@"StarDuoWorldCanvas";self.accessibilityLabel=@"Game canvas";}
    }
    return self;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)gesture shouldReceiveTouch:(UITouch *)touch {
    // A resting palm next to a Pencil is not a second zoom finger.
    return touch.type!=UITouchTypePencil && _primary.type!=UITouchTypePencil && !starduo_is_pointer(touch);
}
- (BOOL)gestureRecognizerShouldBegin:(UIGestureRecognizer *)recognizer {
    return recognizer!=_pinch||(_mode!=3&&_mode!=7&&starduo_native_pointer_mode()==1);
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)recognizer shouldReceiveEvent:(UIEvent *)event {
    if(recognizer==_pinch)_lastEventType=event.type;
    return YES;
}
- (void)pinchChanged:(UIPinchGestureRecognizer *)gesture {
    CGFloat scale=gesture.scale;
    if(!isfinite(scale)||scale<=0)scale=_lastScale;
    _lastScale=scale;_maxPinchTouches=MAX(_maxPinchTouches,gesture.numberOfTouches);
    if(gesture.state==UIGestureRecognizerStateBegan) {
        [self endHold];_pinching=_cameraActive=YES;_suppressRemaining=YES;
        _pinchCount++;_pinchPhase=@"began";
        starduo_native_action("camera.begin",1000000);
        starduo_native_action("camera.change",(int64_t)llround(scale*1000000));
    } else if(gesture.state==UIGestureRecognizerStateChanged&&_cameraActive) {
        _pinchChanges++;_pinchPhase=@"changed";
        starduo_native_action("camera.change",(int64_t)llround(scale*1000000));
    } else if(_cameraActive&&(gesture.state==UIGestureRecognizerStateEnded||
              gesture.state==UIGestureRecognizerStateCancelled||gesture.state==UIGestureRecognizerStateFailed)) {
        BOOL cancelled=gesture.state!=UIGestureRecognizerStateEnded;
        _pinchPhase=cancelled?@"cancelled":@"ended";
        starduo_native_action(cancelled?"camera.cancel":"camera.end",(int64_t)llround(scale*1000000));
        _cameraActive=_pinching=NO;_suppressRemaining=_active.count>0;
    }
}
- (NSString *)accessibilityValue {
    if(!_testMode)return [super accessibilityValue];
    NSDictionary *state=@{@"nativePinches":@(_pinchCount),@"nativeChanges":@(_pinchChanges),
        @"maxPinchTouches":@(_maxPinchTouches),@"maxDirectTouches":@(_maxDirectTouches),
        @"eventType":@(_lastEventType),@"phase":_pinchPhase,@"scale":@(_lastScale),
        @"quickDragReleases":@(_quickReleases),@"settledDragReleases":@(_settledReleases),
        @"toolbar":@[@(toolbarFirst.origin.x),@(toolbarFirst.origin.y),@(toolbarFirst.size.width),@(toolbarFirst.size.height),@(toolbarStep),@(toolbarCount)],
        @"game":starduo_native_world_test_state()};
    NSData *data=[NSJSONSerialization dataWithJSONObject:state options:0 error:nil];
    return [[NSString alloc]initWithData:data encoding:NSUTF8StringEncoding];
}
- (int64_t)packed:(CGPoint)point {
    CGFloat w=MAX(1,self.bounds.size.width),h=MAX(1,self.bounds.size.height);
    uint32_t x=(uint32_t)llround(fmin(1,fmax(0,point.x/w))*65535);
    uint32_t y=(uint32_t)llround(fmin(1,fmax(0,point.y/h))*65535);
    return ((int64_t)x<<32)|y;
}
- (void)send:(const char *)name point:(CGPoint)point {starduo_native_action(name,[self packed:point]);}
- (void)menuTouch:(const char *)name {
    uint64_t coords=(uint64_t)[self packed:_last];
    uint64_t gesture=((uint64_t)(uint32_t)_menuToken<<32)|((coords>>32)<<16)|(coords&0xffff);
    starduo_native_action(name,(int64_t)gesture);
}
- (BOOL)outsideMenu:(CGPoint)point {
    CGSize size=self.bounds.size;
    if(!openMenuToken||size.width<=0||size.height<=0||!CGRectContainsPoint(self.bounds,point))return NO;
    return !insideOpenMenu(CGPointMake(point.x/size.width,point.y/size.height));
}
- (int)toolbarSlot:(CGPoint)p {
    if(!CGRectContainsPoint(_toolbarRow,p)||_toolbarPitch<=0)return -1;
    CGFloat dx=p.x-CGRectGetMinX(_toolbarRow);
    int index=(int)floor(dx/_toolbarPitch);
    return index<_toolbarSlots&&dx-index*_toolbarPitch<_toolbarWidth?index:-1;
}
- (BOOL)allowsToolbarTouches {
    CGSize windowSize=self.window.bounds.size;
    return windowSize.width>windowSize.height || UIDevice.currentDevice.userInterfaceIdiom==UIUserInterfaceIdiomPad;
}
- (void)endHold {
    [_holdTimer invalidate];_holdTimer=nil;
    if(_holding)starduo_native_action("world.hold_end",0);
    _holding=NO;
}
static CGPoint sdContactPoint(UITouch *touch, UIView *view) {
    return touch.type==UITouchTypePencil ? [touch preciseLocationInView:view] : [touch locationInView:view];
}
- (void)touchesBegan:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event {
    if (starduo_route_pointer(self.superview, touches, event)) return;
    // Maintain ownership through lift. Do not steal a live two-finger gesture.
    if(_primary.type==UITouchTypePencil)return;
    if(!_primary && !_suppressRemaining && !_active.count)
        for(UITouch *touch in touches)
            if(touch.type==UITouchTypePencil){[_active addObject:touch];break;}
    for (UITouch *touch in touches)
        if (touch.type!=UITouchTypePencil && _active.firstObject.type!=UITouchTypePencil &&
            !starduo_is_pointer(touch) && ![_active containsObject:touch]) [_active addObject:touch];
    if(!_active.count)return;
    _maxDirectTouches=MAX(_maxDirectTouches,_active.count);
    BOOL started=!_primary&&!_suppressRemaining;
    if(started){
        _primary=_active.firstObject;_start=_last=sdContactPoint(_primary,self);_mode=starduo_native_pointer_mode();_dragging=_holding=NO;
        _dragHistory=(SDDragHistory){0};
        sd_drag_sample(&_dragHistory,_start,_primary.timestamp);
        CGSize size = self.bounds.size;
        if(size.width>0 && size.height>0 && virtualKeyAt(CGPointMake(_start.x/size.width,_start.y/size.height)))_mode=7;
    }
    // A key owns its pointer through release, even if an Edit drag leaves the button.
    if(_mode==7){if(started)[self send:"native_pointer" point:_start];return;}
    if(started&&_mode==1&&[self allowsToolbarTouches]&&toolbarCount>0){
        CGSize size=self.bounds.size;
        _toolbarPitch=toolbarStep*size.width;_toolbarWidth=toolbarFirst.size.width*size.width;_toolbarSlots=toolbarCount;
        _toolbarRow=CGRectMake(toolbarFirst.origin.x*size.width,toolbarFirst.origin.y*size.height,
                              _toolbarPitch*(_toolbarSlots-1)+_toolbarWidth,toolbarFirst.size.height*size.height);
        int slot=[self toolbarSlot:_start];
        if(slot>=0){_mode=3;starduo_native_action("toolbar.begin",slot);}
    }
    if(started&&openMenuToken){
        _menuToken=openMenuToken;
        // CJB's upper item list gets deferred taps and wheel gestures. Leave
        // the player bag, trash, OK button and ordinary chests on raw input.
        CGSize size=self.bounds.size;
        BOOL upperList = chestRegions.active == 2 && size.width > 0 && size.height > 0 &&
            chestRegionContains(chestRegions.top, CGPointMake(_start.x/size.width, _start.y/size.height));
        _mode=[self outsideMenu:_start]?4:((!chestRegions.active || upperList)?5:0);
    }
    if(_mode==5){
        if(_active.count>1&&!_suppressRemaining){[self menuTouch:"menu.touch.cancel"];_suppressRemaining=YES;}
        else if(started&&!_suppressRemaining)[self menuTouch:"menu.touch.begin"];
        return;
    }
    if(_mode==4){if(_active.count>1)_suppressRemaining=YES;return;}
    if(_mode==3){
        if(_active.count>1){_suppressRemaining=YES;starduo_native_action("toolbar.cancel",0);}
        return;
    }
    if(_active.count>=2&&_mode==1) {
        starduo_native_action("world.preview_cancel",0);
        [self endHold];_pinching=YES;_suppressRemaining=YES;return;
    }
    if(_mode==6){
        if(_active.count>1)_suppressRemaining=YES;
        if(started)starduo_native_action("native_question_begin",0);
        return;
    }
    if(!started||_suppressRemaining||_active.count!=1)return;
    if(_mode==0){[self send:"native_pointer" point:_last];return;}
    if(_mode==2)return;
    [self send:"world.preview" point:_start];
    __weak typeof(self) weak=self;
    _holdTimer=[NSTimer scheduledTimerWithTimeInterval:.45 repeats:NO block:^(NSTimer *timer){
        StarDuoWorldTouchView *owner=weak;
        if(owner&&owner->_active.count==1&&!owner->_dragging&&!owner->_pinching) {
            owner->_holding=YES;[owner send:"world.hold" point:owner->_primary.type==UITouchTypePencil?owner->_start:owner->_last];
        }
    }];
    [NSRunLoop.mainRunLoop addTimer:_holdTimer forMode:NSRunLoopCommonModes];
}
- (void)touchesMoved:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event {
    if (starduo_route_pointer(self.superview, touches, event)) return;
    if(_pinching||!_primary||_suppressRemaining||(_primary.type==UITouchTypePencil&&![touches containsObject:_primary]))return;
    _last=sdContactPoint(_primary,self);
    if(_mode==6){
        if(hypot(_last.x-_start.x,_last.y-_start.y)>8)_dragging=YES;
        return;
    }
    if(_mode==5){
        if(hypot(_last.x-_start.x,_last.y-_start.y)>=6)_dragging=YES;
        [self menuTouch:_dragging?"menu.touch.drag":"menu.touch.move"];
        return;
    }
    if(_mode==4){if(hypot(_last.x-_start.x,_last.y-_start.y)>8)_dragging=YES;return;}
    if(_mode==3){
        if(hypot(_last.x-_start.x,_last.y-_start.y)>=8)_dragging=YES;
        if(_dragging)[self send:"toolbar.drag" point:_last];
        return;
    }
    if(_mode==0||_mode==7){[self send:"native_pointer" point:_last];return;}
    if(_mode!=1)return;
    for(UITouch *sample in [event coalescedTouchesForTouch:_primary])
        sd_drag_sample(&_dragHistory,sdContactPoint(sample,self),sample.timestamp);
    sd_drag_sample(&_dragHistory,_last,_primary.timestamp);
    if(_dragging||hypot(_last.x-_start.x,_last.y-_start.y)>=8) {
        [self endHold];_dragging=YES;[self send:"world.drag" point:_last];
    }
}
- (void)finishTouches:(NSSet<UITouch *> *)touches cancelled:(BOOL)cancelled {
    BOOL primaryEnded=_primary&&[touches containsObject:_primary];
    if(primaryEnded&&_primary)_last=sdContactPoint(_primary,self);
    if(primaryEnded) {
        if(_mode==3){
            int hit=[self toolbarSlot:_last];
            BOOL safe=[self allowsToolbarTouches]&&CGRectContainsPoint(self.bounds,_last)
                &&toolbarCount==_toolbarSlots&&fabs(toolbarFirst.origin.y*self.bounds.size.height-_toolbarRow.origin.y)<2
                &&fabs(toolbarFirst.origin.x*self.bounds.size.width-_toolbarRow.origin.x)<2
                &&fabs(toolbarStep*self.bounds.size.width-_toolbarPitch)<.5;
            if(cancelled||_suppressRemaining||!safe)starduo_native_action("toolbar.cancel",0);
            else if(!_dragging&&hit==[self toolbarSlot:_start])starduo_native_action("toolbar.select",hit);
            else if(_dragging&&hit>=0)starduo_native_action("toolbar.move",hit);
            else if(_dragging&&!CGRectContainsPoint(CGRectInset(_toolbarRow,-22,-22),_last))starduo_native_action("toolbar.drop",0);
            else starduo_native_action("toolbar.cancel",0);
        }else if(_mode==4){
            if(!cancelled&&!_suppressRemaining&&!_dragging&&hypot(_last.x-_start.x,_last.y-_start.y)<=8&&_menuToken==openMenuToken&&[self outsideMenu:_last])
                starduo_native_action("hud.dismiss",_menuToken);
        }else if(_mode==5){
            if(!_suppressRemaining)[self menuTouch:cancelled?"menu.touch.cancel":"menu.touch.end"];
        }else if(_mode==6){
            if(!cancelled&&!_suppressRemaining&&!_dragging&&hypot(_last.x-_start.x,_last.y-_start.y)<=8)
                [self send:"native_question_choose" point:_last];
            else starduo_native_action("native_question_cancel",0);
        }else if(_mode==0||_mode==7)starduo_native_action("native_pointer_release",0);
        else if(_mode==1&&_dragging&&!_suppressRemaining) {
            // The lift can occur after the camera moves. Keep the last live
            // drag target, or brake a flick, without issuing another world target.
            BOOL brake=cancelled||sd_drag_quick_release(&_dragHistory,_last,_primary.timestamp);
            if(_testMode&&!cancelled){if(brake)_quickReleases++;else _settledReleases++;}
            // Only the explicit Move It tool needs the actual lift position.
            // A cancelled gesture or an off-canvas release must never place.
            if(!cancelled && starduo_moving_item() && CGRectContainsPoint(self.bounds,_last))
                [self send:"world.move_release" point:_last];
            else starduo_native_action("world.drag_end",brake?1:0);
        }else if(!_suppressRemaining&&!cancelled) {
            if(_mode==2)starduo_native_action("native_dialogue_button",0);
            else if(!_holding) {
                CGPoint point = _primary.type==UITouchTypePencil ? _start : _last;
                if(_primary.type!=UITouchTypePencil || CGRectContainsPoint(self.bounds,_last))
                    [self send:"world.tap" point:point];
            }
        }
        if(_mode==1)starduo_native_action("world.preview_cancel",0);
        [self endHold];_primary=nil;
    }
    [_active removeObjectsInArray:touches.allObjects];
    if(primaryEnded&&_mode==7&&_active.count>0)_suppressRemaining=YES;
    if(_active.count==0){_mode=0;_suppressRemaining=_dragging=NO;if(!_cameraActive)_pinching=NO;}
}
- (void)touchesEnded:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event {
    if (!starduo_route_pointer(self.superview, touches, event)) [self finishTouches:touches cancelled:NO];
}
- (void)touchesCancelled:(NSSet<UITouch *> *)touches withEvent:(UIEvent *)event {
    if (!starduo_route_pointer(self.superview, touches, event)) [self finishTouches:touches cancelled:YES];
}
- (void)resetInput {
    if(_mode==1)starduo_native_action("world.preview_cancel",0);
    if(_mode==1&&_dragging&&!_suppressRemaining)starduo_native_action("world.drag_end",1);
    [self endHold];_pinch.enabled=NO;_pinch.enabled=YES;
    if(_mode==0||_mode==7)starduo_native_action("native_pointer_release",0);
    if(_mode==3)starduo_native_action("toolbar.cancel",0);
    if(_mode==6)starduo_native_action("native_question_cancel",0);
    if(_mode==5)[self menuTouch:"menu.touch.cancel"];
    [_active removeAllObjects];_primary=nil;_mode=0;
    _pinching=_dragging=_suppressRemaining=NO;
}
- (void)dealloc {[_holdTimer invalidate];[[NSNotificationCenter defaultCenter]removeObserver:self];}
@end

UIView *starduo_world_touch_view(CGRect bounds) {
    UIView *surface=[[StarDuoWorldTouchView alloc]initWithFrame:bounds];
    worldTouchSurface=surface;
    openMenuToken=0;
    return surface;
}
