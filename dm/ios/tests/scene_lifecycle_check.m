// Compile the production scene callback against observable resource owners.
#import <Foundation/Foundation.h>
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

@interface FocusApplication : NSObject
@property BOOL idleTimerDisabled;
@property NSInteger applicationState;
+ (instancetype)sharedApplication;
@end
@implementation FocusApplication
+ (instancetype)sharedApplication { static id app; if (!app) app = [self new]; return app; }
@end
#define UIApplication FocusApplication
@interface FocusScreen : NSObject
@property double brightness;
@end
@implementation FocusScreen @end
@interface FocusScene : NSObject
@property NSInteger activationState;
@end
@implementation FocusScene @end
@interface FocusWindow : NSObject
@property FocusScreen *screen;
@property FocusScene *windowScene;
@end
@implementation FocusWindow @end
@interface FocusView : NSObject
@property FocusWindow *window;
- (void)setNeedsLayout;
- (void)cancelNativeTouches;
@end
@implementation FocusView
- (void)setNeedsLayout {}
- (void)cancelNativeTouches {}
@end
@interface FocusRoot : NSObject
@property FocusView *game;
@property FocusView *view;
- (void)companionActivity:(int)kind busy:(BOOL)busy;
- (void)refreshCompanionControls;
@end
@implementation FocusRoot
- (void)companionActivity:(int)kind busy:(BOOL)busy { (void)kind; (void)busy; }
- (void)refreshCompanionControls {}
@end
static int presentation_suspended;
@interface DMCompanion : NSObject
+ (instancetype)shared;
- (void)action:(NSString *)name argument:(int)value;
- (void)setVisible:(BOOL)value;
- (void)setPresentationSuspended:(BOOL)value;
@end
@implementation DMCompanion
+ (instancetype)shared { static DMCompanion *companion; if(!companion)companion=[self new];return companion; }
- (void)action:(NSString *)name argument:(int)value { (void)name; (void)value; }
- (void)setVisible:(BOOL)value { (void)value; }
- (void)setPresentationSuspended:(BOOL)value { presentation_suspended=value; }
@end
enum { DM_UI_TOUCH };
static int g_layer = 1, g_audio_bg, g_audio_intr, g_session_off;
static FocusRoot *g_root;
static int scene_event, lan_background, gfx_suspended, clock_frozen;
static int resumed, premature_resume;
#define LOG(...) do { fprintf(stderr, __VA_ARGS__); fputc('\n', stderr); } while (0)
static void dm_gamepad_reset(void) {}
static void dm_focus_set(int value) { (void)value; }
static void front_ios_audio_session(void) { g_session_off = 0; }
static void front_ios_audio_apply(void) {}
static void dm_lan_set_background(int value) { lan_background = value; }
static void guest_clock_freeze_for(int owner, int value) { assert(owner == 1); clock_frozen = value; }
static void dm_gfx_suspend(int value) {
    gfx_suspended = value;
    if (!value) { resumed++; premature_resume += scene_event != 3 || lan_background; }
}

// The harness inserts front_ios_focus_event from front_ios.m here.
/* PRODUCTION_SCENE_CALLBACK */

static void event(int value) { scene_event = value; front_ios_focus_event(value); }
int main(void) {
    @autoreleasepool {
        unsetenv("DM_NET_LOG"); unsetenv("DM_NET_TRACE");
        g_root = [FocusRoot new]; g_root.game = [FocusView new]; g_root.view = [FocusView new];
        event(3); assert(!lan_background && !clock_frozen && !gfx_suspended);
        event(0); assert(!lan_background && !clock_frozen && !gfx_suspended && !presentation_suspended);
        event(1); assert(lan_background && clock_frozen && gfx_suspended && presentation_suspended);
        int before = resumed;
        event(2); // Foreground preparation is not permission to run the guest.
        assert(lan_background && clock_frozen && gfx_suspended && presentation_suspended && resumed == before);
        event(0); event(1); event(2); // An interrupted return must stay suspended.
        assert(lan_background && clock_frozen && gfx_suspended && presentation_suspended && resumed == before);
        event(3); assert(!lan_background && !clock_frozen && !gfx_suspended && !presentation_suspended && resumed == before + 1);
        assert(!premature_resume);
        event(0); event(3); // Temporary inactivity does not leave membership.
        assert(!lan_background && !clock_frozen && !gfx_suspended);
        puts("Scene lifecycle: foreground preparation stays suspended; active resumes LAN before guest PASS");
    }
}
