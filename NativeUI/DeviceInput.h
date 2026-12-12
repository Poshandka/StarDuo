#import <UIKit/UIKit.h>

// Keep the event ids in sync with PcCompanion.DeviceEvent. No text or key codes are logged.
typedef NS_ENUM(int, SDDeviceEvent) {
    SDKeyUp, SDKeyDown, SDKeyboardRemoved, SDResetDevices, SDTouch,
    SDPointer, SDHover, SDScroll, SDPointerRemoved, SDEscapeCommand, SDHoverEnded, SDHoverRegion
};
typedef void (*SDInputCallback)(SDDeviceEvent event, int value, float x, float y);
extern SDInputCallback starduoDeviceEvent;

BOOL starduo_route_pointer(UIView *canvas, NSSet<UITouch *> *touches, UIEvent *event);
BOOL starduo_is_pointer(UITouch *touch);
BOOL starduo_pointer_event(UIEvent *event);

@interface SDDeviceInput : NSObject <UIGestureRecognizerDelegate, UIPointerInteractionDelegate>
- (instancetype)initWithOwner:(UIViewController *)owner gameView:(UIView *)view touchView:(UIView *)touchView;
- (void)connectKeyboard;
- (void)refreshPointer;
- (void)observePresses:(NSSet<UIPress *> *)presses down:(BOOL)down;
@end
