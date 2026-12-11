#import "DeviceInput.h"
#import <GameController/GameController.h>

SDInputCallback starduoDeviceEvent;
static BOOL pointerEnabled, hideSystemPointer;
void starduo_device_input(SDInputCallback callback, int pointer, int hidePointer) {
    starduoDeviceEvent = callback;
    pointerEnabled = callback && pointer && UIDevice.currentDevice.userInterfaceIdiom == UIUserInterfaceIdiomPad;
    hideSystemPointer = hidePointer != 0;
}

BOOL starduo_is_pointer(UITouch *touch) {
    return pointerEnabled && touch.type == UITouchTypeIndirectPointer;
}
BOOL starduo_pointer_event(UIEvent *event) {
    return pointerEnabled && (event.buttonMask != 0 || event.type == UIEventTypeHover ||
        event.type == UIEventTypeScroll || starduo_is_pointer(event.allTouches.anyObject));
}

// The world overlay is the hit view in normal play. Use the same client-space
// conversion as iOSGameView and keep mixed direct/indirect contact sets separate.
BOOL starduo_route_pointer(UIView *canvas, NSSet<UITouch *> *touches, UIEvent *event) {
    if (!pointerEnabled) return NO;
    BOOL onlyPointer = YES;
    for (UITouch *touch in touches) {
        if (!starduo_is_pointer(touch)) { onlyPointer = NO; continue; }
        CGPoint p = [touch locationInView:canvas];
        BOOL up = touch.phase == UITouchPhaseEnded || touch.phase == UITouchPhaseCancelled;
        UIEventButtonMask mask = event.buttonMask & (UIEventButtonMaskPrimary | UIEventButtonMaskSecondary);
        // Bit 2 carries the modifier at the click, even if the keyboard and
        // pointer callbacks arrive on opposite sides of a simulation tick.
        int buttons = (int)mask;
        if (!up && (mask & UIEventButtonMaskSecondary) && (event.modifierFlags & UIKeyModifierShift)) buttons |= 4;
        starduoDeviceEvent(SDPointer, up ? 0 : buttons, p.x, p.y);
    }
    return onlyPointer;
}

@implementation SDDeviceInput {
    __weak UIViewController *_owner;
    GCKeyboardInput *_keyboard;
    BOOL _receivedKey;
    BOOL _earlyKeys[232]; // Keyboard page through Right GUI, inclusive.
}

- (instancetype)initWithOwner:(UIViewController *)owner gameView:(UIView *)view {
    if ((self = [super init])) {
        _owner = owner;
        NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
        [center addObserver:self selector:@selector(keyboardConnected:) name:GCKeyboardDidConnectNotification object:nil];
        [center addObserver:self selector:@selector(keyboardDisconnected:) name:GCKeyboardDidDisconnectNotification object:nil];
        [center addObserver:self selector:@selector(resetDevices) name:UIApplicationWillResignActiveNotification object:nil];
        [center addObserver:self selector:@selector(resetDevices) name:UIApplicationDidEnterBackgroundNotification object:nil];
        [self connectKeyboard];

        // Observe the first real touch, including the companion. Never claim a gesture.
        UITapGestureRecognizer *observer = [UITapGestureRecognizer new];
        observer.delegate = self;
        observer.allowedPressTypes = @[];
        observer.cancelsTouchesInView = NO;
        [owner.view addGestureRecognizer:observer];
        if (pointerEnabled) {
            UIHoverGestureRecognizer *hover = [[UIHoverGestureRecognizer alloc] initWithTarget:self action:@selector(hover:)];
            hover.allowedTouchTypes = @[@(UITouchTypeIndirectPointer)];
            [view addGestureRecognizer:hover];
            UIPanGestureRecognizer *scroll = [[UIPanGestureRecognizer alloc] initWithTarget:self action:@selector(scroll:)];
            scroll.allowedScrollTypesMask = UIScrollTypeMaskAll;
            scroll.allowedTouchTypes = @[];
            scroll.cancelsTouchesInView = NO;
            [view addGestureRecognizer:scroll];
            if (hideSystemPointer)
                [view addInteraction:[[UIPointerInteraction alloc] initWithDelegate:self]];
            [center addObserver:self selector:@selector(pointerRemoved) name:GCMouseDidDisconnectNotification object:nil];
        }
    }
    return self;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)recognizer shouldReceiveTouch:(UITouch *)touch {
    if (touch.type != UITouchTypeIndirectPointer && starduoDeviceEvent) starduoDeviceEvent(SDTouch, 0, 0, 0);
    return NO;
}
- (void)hover:(UIHoverGestureRecognizer *)gesture {
    if (!pointerEnabled || (gesture.state != UIGestureRecognizerStateBegan && gesture.state != UIGestureRecognizerStateChanged)) return;
    CGPoint p = [gesture locationInView:gesture.view];
    if (CGRectContainsPoint(gesture.view.bounds, p)) starduoDeviceEvent(SDHover, 0, p.x, p.y);
}
- (void)scroll:(UIPanGestureRecognizer *)gesture {
    if (!pointerEnabled || gesture.state == UIGestureRecognizerStateCancelled || gesture.state == UIGestureRecognizerStateFailed) return;
    CGPoint change = [gesture translationInView:gesture.view];
    [gesture setTranslation:CGPointZero inView:gesture.view];
    if (change.y != 0) starduoDeviceEvent(SDScroll, 0, 0, change.y);
}
- (UIPointerStyle *)pointerInteraction:(UIPointerInteraction *)interaction styleForRegion:(UIPointerRegion *)region {
    return pointerEnabled && hideSystemPointer ? UIPointerStyle.hiddenPointerStyle : nil;
}
- (void)pointerRemoved {
    if (pointerEnabled) starduoDeviceEvent(SDPointerRemoved, 0, 0, 0);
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
