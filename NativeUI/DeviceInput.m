#import "DeviceInput.h"
#import <GameController/GameController.h>

SDInputCallback starduoDeviceEvent;
static BOOL pointerEnabled, hideSystemPointer;
// Some adapters report a button mask on a touch without IndirectPointer.
// Keep that single contact on the pointer path through its maskless release.
static __weak UITouch *maskedContact;
static void recognizeMaskedContact(UIEvent *event) {
    if (!pointerEnabled || !(event.buttonMask & (UIEventButtonMaskPrimary | UIEventButtonMaskSecondary)) ||
        event.allTouches.count != 1) return;
    UITouch *touch = event.allTouches.anyObject;
    if (touch.phase == UITouchPhaseBegan && touch.type == UITouchTypeDirect) maskedContact = touch;
}
void starduo_device_input(SDInputCallback callback, int pointer, int hidePointer) {
    starduoDeviceEvent = callback;
    pointerEnabled = callback && pointer && UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPad;
    hideSystemPointer = hidePointer != 0;
}

BOOL starduo_is_pointer(UITouch *touch) {
    return pointerEnabled && touch && (touch.type == UITouchTypeIndirectPointer || touch == maskedContact);
}
BOOL starduo_hardware_input_enabled(void) {
    return starduoDeviceEvent != NULL;
}

BOOL starduo_pointer_event(UIEvent *event) {
    return pointerEnabled && (event.buttonMask != 0 || event.type == UIEventTypeHover ||
        event.type == UIEventTypeScroll || starduo_is_pointer(event.allTouches.anyObject));
}

// UIKit reports one system cursor for all pointing devices. Associate a press
// only when exactly one GameController device can account for its buttons.
static __weak GCMouse *buttonOwner;
static unsigned mouseButtons(GCMouse *mouse) {
    GCMouseInput *input = mouse.mouseInput;
    return (input.leftButton.isPressed ? 1u : 0u) | (input.rightButton.isPressed ? 2u : 0u);
}
static void trackButtonOwner(UITouchPhase phase, unsigned buttons) {
    if (phase == UITouchPhaseEnded || phase == UITouchPhaseCancelled) {
        buttonOwner = nil;
    } else if (phase == UITouchPhaseBegan && buttons) {
        GCMouse *match = nil;
        for (GCMouse *mouse in GCMouse.mice) {
            if ((mouseButtons(mouse) & buttons) != buttons) continue;
            if (match) { match = nil; break; }
            match = mouse;
        }
        buttonOwner = match;
    }
}

// The world overlay is the hit view in normal play. Use the same client-space
// conversion as iOSGameView and keep mixed direct/indirect contact sets separate.
BOOL starduo_route_pointer(UIView *canvas, NSSet<UITouch *> *touches, UIEvent *event) {
    if (!pointerEnabled) return NO;
    recognizeMaskedContact(event);
    BOOL onlyPointer = YES;
    for (UITouch *touch in touches) {
        if (!starduo_is_pointer(touch)) { onlyPointer = NO; continue; }
        CGPoint p = [touch locationInView:canvas];
        BOOL up = touch.phase == UITouchPhaseEnded || touch.phase == UITouchPhaseCancelled;
        UIEventButtonMask mask = event.buttonMask & (UIEventButtonMaskPrimary | UIEventButtonMaskSecondary);
        trackButtonOwner(touch.phase, (unsigned)mask);
        // Retain Shift and Option at the click, even if the keyboard and
        // pointer callbacks arrive on opposite sides of a simulation tick.
        int buttons = (int)mask;
        if (!up && mask && (event.modifierFlags & UIKeyModifierShift)) buttons |= 4;
        if (!up && mask && (event.modifierFlags & UIKeyModifierAlternate)) buttons |= 32;
        // HostedInputDevices.ContinuingContact distinguishes a maskless move
        // from a real release. An explicit end or cancellation always wins.
        if (touch.phase == UITouchPhaseMoved || touch.phase == UITouchPhaseStationary) buttons |= 8;
        // A cancelled drag must never drop the item on the slot below it.
        starduoDeviceEvent(SDPointer, touch.phase == UITouchPhaseCancelled ? 16 : up ? 0 : buttons, p.x, p.y);
        if (up && touch == maskedContact) maskedContact = nil;
    }
    return onlyPointer;
}

@implementation SDDeviceInput {
    __weak UIViewController *_owner;
    GCKeyboardInput *_keyboard;
    __weak UIView *_canvas;
    UIPointerInteraction *_canvasPointer, *_touchPointer;
    UIPointerRegion *_canvasRegion, *_touchRegion;
    BOOL _pointerPresent;
    BOOL _receivedKey;
    BOOL _earlyKeys[232]; // Keyboard page through Right GUI, inclusive.
}

- (instancetype)initWithOwner:(UIViewController *)owner gameView:(UIView *)view touchView:(UIView *)touchView {
    if ((self = [super init])) {
        _owner = owner;
        NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
        [center addObserver:self selector:@selector(keyboardConnected:) name:GCKeyboardDidConnectNotification object:nil];
        [center addObserver:self selector:@selector(keyboardDisconnected:) name:GCKeyboardDidDisconnectNotification object:nil];
        [center addObserver:self selector:@selector(resetDevices) name:UIApplicationWillResignActiveNotification object:nil];
        [center addObserver:self selector:@selector(resetDevices) name:UIApplicationDidEnterBackgroundNotification object:nil];
        [self connectKeyboard];

        // The canvas includes the world overlay but not the sibling companion.
        // Tapping its inventory or map must not release WASD or a mouse hold.
        // Pad controls take ownership separately through their actual input.
        UITapGestureRecognizer *observer = [UITapGestureRecognizer new];
        observer.delegate = self;
        observer.allowedPressTypes = @[];
        observer.cancelsTouchesInView = NO;
        [view addGestureRecognizer:observer];
        if (pointerEnabled) {
            UIHoverGestureRecognizer *hover = [[UIHoverGestureRecognizer alloc] initWithTarget:self action:@selector(hover:)];
            hover.allowedTouchTypes = @[@(UITouchTypeIndirectPointer)];
            [view addGestureRecognizer:hover];
            for (int i = 0; i < 2; ++i) {
                UIPanGestureRecognizer *scroll = [[UIPanGestureRecognizer alloc] initWithTarget:self action:@selector(scroll:)];
                scroll.allowedScrollTypesMask = i ? UIScrollTypeMaskDiscrete : UIScrollTypeMaskContinuous;
                scroll.allowedTouchTypes = @[];
                scroll.cancelsTouchesInView = NO;
                [view addGestureRecognizer:scroll];
            }
            _canvas = view;
            _pointerPresent = GCMouse.mice.count != 0;
            [center addObserver:self selector:@selector(pointerConnected:) name:GCMouseDidConnectNotification object:nil];
            _canvasPointer = [[UIPointerInteraction alloc] initWithDelegate:self];
            _touchPointer = [[UIPointerInteraction alloc] initWithDelegate:self];
            [view addInteraction:_canvasPointer];
            [touchView addInteraction:_touchPointer];
            [center addObserver:self selector:@selector(pointerRemoved:) name:GCMouseDidDisconnectNotification object:nil];
        }
    }
    return self;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)recognizer shouldReceiveEvent:(UIEvent *)event {
    recognizeMaskedContact(event);
    return YES;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)recognizer shouldReceiveTouch:(UITouch *)touch {
    if (!starduo_is_pointer(touch) && starduoDeviceEvent) starduoDeviceEvent(SDTouch, 0, 0, 0);
    return NO;
}
- (void)hover:(UIHoverGestureRecognizer *)gesture {
    if (!pointerEnabled || !starduoDeviceEvent) return;
    if (gesture.state == UIGestureRecognizerStateBegan || gesture.state == UIGestureRecognizerStateChanged) {
        CGPoint p = [gesture locationInView:gesture.view];
        if (CGRectContainsPoint(gesture.view.bounds, p)) {
            _pointerPresent = YES; // Some system trackpads expose only UIKit events.
            starduoDeviceEvent(SDHover, 0, p.x, p.y);
            return;
        }
    }
    starduoDeviceEvent(SDHoverEnded, 0, 0, 0);
}
- (void)scroll:(UIPanGestureRecognizer *)gesture {
    if (!pointerEnabled || gesture.state == UIGestureRecognizerStateCancelled || gesture.state == UIGestureRecognizerStateFailed) return;
    CGPoint change = [gesture translationInView:gesture.view];
    [gesture setTranslation:CGPointZero inView:gesture.view];
    if (change.y != 0) starduoDeviceEvent(SDScroll, gesture.allowedScrollTypesMask == UIScrollTypeMaskDiscrete, 0, change.y);
}
- (void)refreshPointer {
    if (pointerEnabled && starduoDeviceEvent) starduoDeviceEvent(SDHoverEnded, 0, 0, 0);
    _canvasRegion = _touchRegion = nil;
    [_canvasPointer invalidate];
    [_touchPointer invalidate];
}
- (UIPointerRegion *)pointerInteraction:(UIPointerInteraction *)interaction
                       regionForRequest:(UIPointerRegionRequest *)request
                          defaultRegion:(UIPointerRegion *)region {
    UIView *view = interaction.view;
    UIView *canvas = _canvas;
    if (!pointerEnabled || !canvas || !view.window.isKeyWindow || view.hidden ||
        UIApplication.sharedApplication.applicationState != UIApplicationStateActive ||
        _owner.presentedViewController || !CGRectContainsPoint(view.bounds, request.location)) return nil;
    CGPoint p = [view convertPoint:request.location toView:canvas];
    if (!CGRectContainsPoint(canvas.bounds, p)) return nil;
    // UIKit may request a region on the touch overlay before the canvas hover
    // recognizer changes. Both locations use the same canvas coordinate space.
    if (_pointerPresent && starduoDeviceEvent) starduoDeviceEvent(SDHoverRegion, 0, p.x, p.y);
    UIPointerRegion *cached = interaction == _canvasPointer ? _canvasRegion : _touchRegion;
    if (cached && CGRectContainsPoint(cached.rect, request.location)) return cached;
    const CGFloat step = 16;
    CGRect cell = CGRectMake(floor(request.location.x / step) * step, floor(request.location.y / step) * step, step, step);
    UIPointerRegion *result = [UIPointerRegion regionWithRect:CGRectIntersection(view.bounds, cell) identifier:nil];
    if (interaction == _canvasPointer) _canvasRegion = result;
    else _touchRegion = result;
    return result;
}
- (UIPointerStyle *)pointerInteraction:(UIPointerInteraction *)interaction styleForRegion:(UIPointerRegion *)region {
    return pointerEnabled && hideSystemPointer ? UIPointerStyle.hiddenPointerStyle : nil;
}
- (void)pointerConnected:(NSNotification *)note {
    _pointerPresent = YES;
}
- (void)pointerRemoved:(NSNotification *)note {
    if (!pointerEnabled || !starduoDeviceEvent) return;
    // The notification may arrive before the removed mouse leaves +mice.
    int remaining = 0;
    for (GCMouse *mouse in GCMouse.mice) {
        if (mouse == note.object) continue;
        remaining |= 1;
        if (mouse == buttonOwner) remaining |= (int)(mouseButtons(mouse) << 1);
    }
    _pointerPresent = remaining != 0;
    if (!(remaining >> 1)) buttonOwner = nil;
    starduoDeviceEvent(SDPointerRemoved, remaining, 0, 0);
}
- (BOOL)canAcceptKey {
    UIViewController *canvas = _owner;
    return starduoDeviceEvent && canvas.viewIfLoaded.window.isKeyWindow && !canvas.presentedViewController &&
        UIApplication.sharedApplication.applicationState == UIApplicationStateActive;
}
- (void)attachKeyboard:(GCKeyboard *)keyboard newlyConnected:(BOOL)fresh {
    GCKeyboardInput *profile = keyboard.keyboardInput;
    if (!profile || _keyboard == profile) return;
    if (_keyboard) [self disconnectKeyboard];
    keyboard.handlerQueue = dispatch_get_main_queue();
    _keyboard = profile;
    __weak SDDeviceInput *weak = self;
    _keyboard.keyChangedHandler = ^(GCKeyboardInput *input, GCDeviceButtonInput *button, GCKeyCode code, BOOL down) {
        SDDeviceInput *owner = weak;
        if (!owner || owner->_keyboard != input || !starduoDeviceEvent) return;
        if (down && ![owner canAcceptKey]) return;
        owner->_receivedKey = YES;
        starduoDeviceEvent(down ? SDKeyDown : SDKeyUp, (int)code, 0, 0);
    };
    // On hot-plug the first make can precede handler registration. Do not
    // replay held keys when restoring focus or returning from the background.
    if (fresh && [self canAcceptKey] && profile.anyKeyPressed) {
        // Read modifiers first so a newly connected Command shortcut stays filtered.
        for (int n = 0; n < 232; ++n) {
            int code = (n + 224) % 232;
            if (code >= 4 && [profile buttonForKeyCode:(GCKeyCode)code].isPressed)
                starduoDeviceEvent(SDKeyDown, code, 0, 0);
        }
    }
}
- (void)connectKeyboard {
    [self attachKeyboard:GCKeyboard.coalescedKeyboard newlyConnected:NO];
}
- (void)keyboardConnected:(NSNotification *)note {
    [self attachKeyboard:note.object newlyConnected:YES];
}
- (void)keyboardDisconnected:(NSNotification *)note {
    GCKeyboard *removed = note.object;
    if (_keyboard && removed.keyboardInput && _keyboard != removed.keyboardInput) return;
    [self disconnectKeyboard];
}
- (void)observePresses:(NSSet<UIPress *> *)presses down:(BOOL)down {
    // UIKit may own Escape even after other keys have reached GameController.
    // For other usages only bridge the interval before the first GCKeyboard event.
    if (!starduoDeviceEvent || (down && ![self canAcceptKey])) return;
    for (UIPress *press in presses) {
        UIKey *key = press.key;
        NSUInteger code = key.keyCode;
        if (!key || code < 4 || code >= sizeof(_earlyKeys) / sizeof(_earlyKeys[0])) continue;
        if (down) {
            if (_receivedKey && code != UIKeyboardHIDUsageKeyboardEscape) continue;
            BOOL command = (key.modifierFlags & UIKeyModifierCommand) != 0;
            BOOL commandKey = code == GCKeyCodeLeftGUI || code == GCKeyCodeRightGUI;
            BOOL period = code == UIKeyboardHIDUsageKeyboardPeriod &&
                (_earlyKeys[GCKeyCodeLeftGUI] || _earlyKeys[GCKeyCodeRightGUI]);
            if (command && !commandKey && !period) continue;
            _earlyKeys[code] = YES;
        } else {
            if (!_earlyKeys[code]) continue;
            _earlyKeys[code] = NO;
        }
        starduoDeviceEvent(down ? SDKeyDown : SDKeyUp, (int)code, 0, 0);
    }
}
- (void)disconnectKeyboard {
    _keyboard.keyChangedHandler = nil;
    _keyboard = nil;
    _receivedKey = NO;
    memset(_earlyKeys, 0, sizeof(_earlyKeys));
    if (starduoDeviceEvent) starduoDeviceEvent(SDKeyboardRemoved, 0, 0, 0);
}
- (void)resetDevices {
    memset(_earlyKeys, 0, sizeof(_earlyKeys));
    if (starduoDeviceEvent) starduoDeviceEvent(SDResetDevices, 0, 0, 0);
}
- (void)dealloc {
    [NSNotificationCenter.defaultCenter removeObserver:self];
    _keyboard.keyChangedHandler = nil;
}
@end
