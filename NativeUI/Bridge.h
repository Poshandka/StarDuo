#import <UIKit/UIKit.h>
#import "companion_apple.h"
#import "RemoteLayout.h"
#import "companion_remote.h"
#import "TouchControlsBridge.h"
#import "save_sync_apple.h"
void dm_gamepad_pixel_theme(int enabled);
int starduo_physical_pad(void);
#import "ControllerMapping.h"
void starduo_request_pairing_display(NSString *hostID);
void starduo_begin_companion_client(void);
void starduo_start_tablet_host(void);
void dm_gamepad_pixel_art(CGImageRef image);
void dm_gamepad_pixel_label(NSString *text,CGImageRef image);

typedef void (*StarDuoAction)(const char *, int64_t);
typedef void (*StarDuoInput)(uint64_t, int32_t, int32_t, int32_t, int32_t);
typedef void (*StarDuoImageRequest)(const char *);
void starduo_native_callbacks(StarDuoAction action, StarDuoInput input, StarDuoImageRequest image);
void starduo_native_attach(void *controller);
void starduo_native_publish(const char *json);
void starduo_native_image(const char *key, const void *pixels, int width, int height, int64_t revision);
int starduo_reuse_inventory_preview(int64_t currentRevision, int64_t nextRevision);
void starduo_native_keyboard(int visible);
void starduo_native_notice(const char *message);
void dm_launch_transition(void);
typedef void (*StarDuoLauncherStart)(void);
typedef void *(*StarDuoLauncherMods)(int feedback);
typedef void *(*StarDuoLauncherHistory)(void);
typedef NS_ENUM(NSInteger, StarDuoLaunchDestination) {
    StarDuoLaunchDestinationTitle = 0,
    StarDuoLaunchDestinationLatest = 1,
    StarDuoLaunchDestinationPrevious = 2,
    StarDuoLaunchDestinationCheckpoint = 3
};
void starduo_native_resume_failure(int loadingStarted, StarDuoLauncherStart retry);
void starduo_launcher_callbacks(StarDuoLauncherStart start, StarDuoLauncherMods mods, StarDuoLauncherHistory history);
void starduo_launcher_start(void);
void *sd_cloud_controller(void);
uint64_t sd_cloud_active(void);
bool starduo_launcher_can_resume(void);
int64_t starduo_launcher_saved_at(void);
NSString *starduo_launcher_saved_location(void);
NSString *starduo_launcher_saved_farm(void);
bool starduo_launcher_is_packaged(void);
bool starduo_launcher_has_home(void);
NSString *starduo_launcher_history(void);
bool starduo_launcher_has_running_game(void);
bool starduo_launcher_can_sync(void);
void starduo_launcher_play_pressed(StarDuoLaunchDestination destination, NSString *checkpoint);
void starduo_launcher_play_cancelled(void);
void *starduo_launcher_mods(int feedback);
void starduo_watch_import_picker(UIDocumentPickerViewController *picker);
NSDictionary *starduo_native_pad_geometry(UIView *pad,UIView *owner);
void starduo_capture_remote_calendar(UIView *pad,UIView *owner);
CGSize starduo_remote_recess_size(UIView *view, BOOL face);
@interface DMCompanionRemote (StarDuoDirectAddress)
- (void)connectAddress:(NSString *)address code:(NSString *)code;
- (void)forgetHost:(NSString *)hostID;
@end
