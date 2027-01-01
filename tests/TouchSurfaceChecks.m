// Simulator-only fixture. Link the production DmGamepad object, stub the
// external game and HUD callbacks, and keep preferences in a separate app.
#import <UIKit/UIKit.h>
#import <GameController/GameController.h>
#import "TouchControlsBridge.h"
#import "companion_layout.h"
#import "front.h"
#import "HudControls.h"
extern void dm_gamepad_native_surface(BOOL);
void dm_input_set(uint64_t b, int32_t x, int32_t y, int32_t r, int32_t t) {}
int dm_companion_remote_input(uint64_t b, int32_t x, int32_t y, int32_t r, int32_t t) { return 0; }
int dm_opmode(void) { return 0; }
void dm_stardew_manual_walk_input(int a) {}
void dm_touch_set(const dm_touch *t, int n) {}
unsigned dm_view_touch_context(void) { return 0; }
int front_controls_full_canvas(void) { return 1; }
int front_native_keyboard_controls_hidden(unsigned c) { return 0; }
void front_native_ui_context(unsigned c) {}
BOOL starduo_direct_menu_hit(UIView *v, CGPoint p) { return NO; }
BOOL starduo_hardware_input_enabled(void) { return NO; }
CGPoint starduo_hud_face_center(UIView *p, CGPoint c, CGFloat g, CGFloat r) { return c; }
CGFloat starduo_hud_health_edge(UIView *p) { return p.bounds.size.width * .94; }
CGPoint starduo_hud_shoulder_anchor(CGPoint p, BOOL r, CGFloat s, CGFloat radius, CGRect safe, CGRect mid) {
    return p;
}
void starduo_pad_changed(BOOL b) {}
BOOL starduo_pointer_event(UIEvent *e) { return NO; }
void starduo_select_controller(GCController *c) {}
@interface UIView (Check)
- (dm_companion_pad_layout)sideGeometry;
- (CGPoint)stickHome;
- (CGPoint)rightHome;
- (CGPoint)facePos:(int)b;
- (CGPoint)dropCenter:(int)b;
- (CGPoint)clickCenter:(int)b;
- (CGRect)pillRect:(int)b;
- (CGPoint)dpadCenter;
- (CGFloat)dpadR;
- (CGRect)settingsRect;
- (int)btnAt:(CGPoint)p;
- (uint64_t)faceAt:(CGPoint)p;
- (uint64_t)dpadAt:(CGPoint)p;
@end
static int checks, errors;
static void verify(BOOL ok, NSString *message) {
    checks++;
    if (!ok) {
        fprintf(stderr, "FAIL %s\n", message.UTF8String);
        errors++;
    }
}
static void load(UIView *pad, UIView *preview, BOOL portrait, NSDictionary *profile) {
    NSData *data = [NSJSONSerialization dataWithJSONObject:profile options:0 error:nil];
    [NSUserDefaults.standardUserDefaults setObject:data
                                            forKey:portrait ? @"DmTouchPortraitV1" : @"DmTouchLandscapeV1"];
    [NSNotificationCenter.defaultCenter postNotificationName:@"DmTouchProfileChanged" object:nil];
    dm_touch_controls_configure(preview, profile, portrait);
    [pad layoutIfNeeded];
    [preview layoutIfNeeded];
}
static CGPoint center(CGRect r) { return CGPointMake(CGRectGetMidX(r), CGRectGetMidY(r)); }
static void check(UIView *host, UIView *pad, CGSize size, double scale) {
    BOOL portrait = size.width < size.height;
    host.frame = pad.frame = (CGRect){CGPointZero, size};
    dm_gamepad_presentation(portrait, NO);
    CGFloat split = floor(size.height / 2);
    dm_gamepad_companion_frame(host,
                               portrait ? CGRectMake(0, split, size.width, size.height - split) : CGRectZero);
    UIView *preview = dm_touch_controls_preview(portrait);
    preview.frame = pad.frame;
    // HID indices sorted by the Xbox legend in the PC host.
    NSArray *ids = @[
        @"B", @"A", @"Y", @"X", @"LS", @"RS", @"LB", @"RB", @"LT", @"RT", @"Menu", @"View", @"left", @"up",
        @"right", @"down", @"leftStick", @"rightStick", @"layout"
    ];
    load(pad, preview, portrait, @{@"scale" : @(scale)});
    NSArray *compact = dm_touch_controls_handles(pad);
    NSArray *groups = @[ @"leftStick", @"face", @"shoulderL", @"shoulderR", @"minus", @"plus" ];
    verify([[compact valueForKey:@"id"] isEqual:groups], @"Legacy layout shows only primary controls");
    NSMutableArray *draft = [dm_touch_controls_handles(preview) mutableCopy];
    verify([draft.lastObject[@"id"] isEqual:@"layout"], @"Settings is available by default");
    if (draft.count) [draft removeLastObject];
    verify([compact isEqual:draft], @"Default preview matches the game");
    if (portrait) {
        dm_companion_pad_layout p = [pad sideGeometry];
        verify(p.primary_only && p.settings_visible, @"Default portrait uses the original primary rows");
    }
    NSArray *extras = @[ @"rightStick", @"LS", @"RS", @"left", @"up", @"right", @"down" ];
    load(pad, preview, portrait, @{@"scale" : @(scale), @"hiddenControls" : extras});
    verify([compact isEqual:dm_touch_controls_handles(pad)], @"Hiding the extras restores the same frames");
    NSMutableArray *hiddenExceptRight = extras.mutableCopy;
    [hiddenExceptRight removeObject:@"rightStick"];
    load(pad, preview, portrait, @{@"scale" : @(scale), @"hiddenControls" : hiddenExceptRight});
    NSArray *withRight = [dm_touch_controls_handles(pad) valueForKey:@"id"];
    verify(withRight.count == groups.count + 1 && [withRight containsObject:@"rightStick"] &&
               [pad pointInside:[pad rightHome] withEvent:nil], @"Right stick can be enabled by itself");
    if (portrait) verify(![pad sideGeometry].primary_only, @"Portrait makes space for the right stick");
    load(pad, preview, portrait, @{@"scale" : @(scale), @"hiddenControls" : @[]});
    CGPoint positions[19];
    for (int k = 0; k < 19; k++) {
        if (k < 4)
            positions[k] = [pad facePos:k];
        else if (k < 6)
            positions[k] = [pad clickCenter:k];
        else if (k < 10)
            positions[k] = [pad dropCenter:k];
        else if (k < 12)
            positions[k] = center([pad pillRect:k]);
        else if (k < 16) {
            CGPoint c = [pad dpadCenter];
            CGFloat d = [pad dpadR] * .74;
            positions[k] = CGPointMake(c.x + (k == 12   ? -d
                                              : k == 14 ? d
                                                        : 0),
                                       c.y + (k == 13   ? -d
                                              : k == 15 ? d
                                                        : 0));
        } else
            positions[k] = k == 16 ? [pad stickHome] : k == 17 ? [pad rightHome] : center([pad settingsRect]);
    }
    for (int k = -1; k <= 19; k++) {
        NSArray *hidden = k == -1 ? @[] : k == 19 ? ids : @[ ids[k] ];
        load(pad, preview, portrait, @{@"scale" : @(scale), @"hiddenControls" : hidden});
        NSArray *live = dm_touch_controls_handles(pad), *draft = dm_touch_controls_handles(preview);
        NSMutableArray *adjusted = draft.mutableCopy;
        // A separate UIKit button presents Settings in play. Only the editor
        // has a draggable handle for this control.
        BOOL settings = [adjusted.lastObject[@"id"] isEqual:@"layout"];
        if (settings)
            [adjusted removeLastObject];
        NSString *scenario =
            [NSString stringWithFormat:@"%@ %.2f hidden=%d", NSStringFromCGSize(size), scale, k];
        verify(settings == ![hidden containsObject:@"layout"] &&
                   CGRectEqualToRect([pad settingsRect], [preview settingsRect]),
               [scenario stringByAppendingString:@" settings"]);
        verify([live isEqual:adjusted], [scenario stringByAppendingString:@" preview frames"]);
        for (int j = 0; j < 19; j++) {
            BOOL visible = k != j && k != 19;
            CGPoint point = positions[j];
            BOOL hit = j == 18 ? !CGRectIsEmpty([pad settingsRect]) : [pad pointInside:point withEvent:nil];
            BOOL matches = hit;
            if (j < 4)
                matches = ([pad faceAt:point] & (1ull << j)) != 0;
            else if (j < 12)
                matches = [pad btnAt:point] == j;
            else if (j < 16)
                matches = ([pad dpadAt:point] & (1ull << j)) != 0;
            verify(visible == hit && visible == matches,
                   [scenario stringByAppendingFormat:@" %@ hit=%d matches=%d at %@", ids[j], hit, matches,
                                                     NSStringFromCGPoint(point)]);
        }
    }
    fprintf(stderr, "Checked %s at %.2f (%d errors)\n", NSStringFromCGSize(size).UTF8String, scale, errors);
}
@interface Host : UIResponder <UIApplicationDelegate>
@end
@implementation Host
- (UISceneConfiguration *)application:(UIApplication *)app
    configurationForConnectingSceneSession:(UISceneSession *)session
                                   options:(UISceneConnectionOptions *)options {
    UISceneConfiguration *c = [[UISceneConfiguration alloc] initWithName:@"Checks" sessionRole:session.role];
    c.delegateClass = NSClassFromString(@"SurfaceScene");
    return c;
}
@end
@interface SurfaceScene : UIResponder <UIWindowSceneDelegate>
@property(strong, nonatomic) UIWindow *window;
@end
@implementation SurfaceScene
- (void)scene:(UIScene *)scene
    willConnectToSession:(UISceneSession *)session
                 options:(UISceneConnectionOptions *)options {
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    self.window.rootViewController = [UIViewController new];
    [self.window makeKeyAndVisible];
    dispatch_async(dispatch_get_main_queue(), ^{
      UIView *host = [[UIView alloc] initWithFrame:CGRectMake(0, 0, 1210, 834)];
      UIView *pad = dm_gamepad_view(host.bounds);
      [host addSubview:pad];
      dm_gamepad_native_surface(YES);
      CGSize sizes[] = {{1210, 834}, {834, 1210}, {874, 402}, {667, 375}};
      for (int n = 0; n < 4; n++)
          for (int s = 65; s <= 135; s += 35)
              @autoreleasepool {
                  check(host, pad, sizes[n], s / 100.0);
              }
      // Only the game gets these insets. A sheet must still produce the same frames.
      UIViewController *controller = self.window.rootViewController;
      controller.additionalSafeAreaInsets = UIEdgeInsetsMake(0, 62, 21, 62);
      [controller.view addSubview:host];
      host.frame = pad.frame = CGRectMake(0, 0, 1210, 834);
      [self.window layoutIfNeeded];
      [controller.view layoutIfNeeded];
      [host layoutIfNeeded];
      [pad layoutIfNeeded];
      fprintf(stderr, "insets %s\n", NSStringFromUIEdgeInsets(pad.safeAreaInsets).UTF8String);
      verify(pad.safeAreaInsets.left > 0, @"inset not applied");
      for (int s = 65; s <= 135; s += 35)
          @autoreleasepool {
              check(host, pad, CGSizeMake(1210, 834), s / 100.0);
          }
      fprintf(stderr, "RESULT %d checks, %d errors\n", checks, errors);
      fflush(stderr);
    });
}
@end
int main(int argc, char **argv) {
    @autoreleasepool {
        return UIApplicationMain(argc, argv, nil, @"Host");
    }
}
@interface DMCompanion : NSObject
@end
@implementation DMCompanion
+ (id)shared {
    return nil;
}
@end
