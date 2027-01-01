#import "Bridge.h"
#import <QuartzCore/QuartzCore.h>
#include <stdlib.h>

#import "InterpreterPolicy.h"
#include "MonoGcTrace.h"

__attribute__((constructor))
static void starduo_interpreter_policy(void) {
    starduo_gc_trace_init();
    if (getenv("MONO_INTERPRETER_OPTIONS") != NULL) return;
    @autoreleasepool {
        NSUserDefaults *settings = NSUserDefaults.standardUserDefaults;
        if (starduo_first_use([settings stringForKey:@"launcher.DM_EARLY_INTERP"],
                              [settings boolForKey:@"StarDuo.LoadMods"],
                              NSProcessInfo.processInfo.environment, NSHomeDirectory()))
            setenv("MONO_INTERPRETER_OPTIONS", "-tiering", 0);
    }
}

static StarDuoLauncherStart startCallback;
static StarDuoLauncherMods modsCallback;
static StarDuoLauncherHistory historyCallback;
static bool canResume;
static int64_t savedAt;
static NSString *savedLocation;
static NSString *savedFarm;
static bool packagedHost;
static bool hasHome;
static NSString *selectedCheckpoint;
static bool hasRunningGame;
static bool canSync;
static int resumeSelection=-1;
static CFTimeInterval playPressedAt;

// .NET keeps its own environment table. Foundation/C startup code needs the
// paths published through libc before the shared Swift launcher is created.
void starduo_launcher_paths(const char *root, const char *save) {
    NSCAssert(root && root[0] && save && save[0], @"Launcher paths are required");
    setenv("DM_ROOT", root, 1);
    setenv("DM_SAVE", save, 1);
    setenv("DM_LANG", "zh-Hans", 0);
}
const char *starduo_launcher_language(void) { return getenv("DM_LANG"); }

// The PC host owns its save path. The shared save-center implementation uses
// this observer only for completed transactions, never for raw game resources.
void (*dm_fs_save_observer)(const char *path);

void starduo_launcher_callbacks(StarDuoLauncherStart start, StarDuoLauncherMods mods, StarDuoLauncherHistory history) {
    startCallback = start;
    modsCallback = mods;
    historyCallback = history;
}
NSString *starduo_launcher_history(void) {
    // The callback returns a retained NSString. Swift runs this off the UI thread.
    return historyCallback ? CFBridgingRelease(historyCallback()) : nil;
}
void starduo_launcher_start(void) { if (startCallback) startCallback(); }
void starduo_launcher_resume_available(int latest, const char *location, int running, int allowSync,
                                       int64_t timestamp, int packaged, const char *farm, int home) {
    hasHome = home != 0;
    packagedHost = packaged != 0;
    canSync = allowSync != 0;
    canResume=latest!=0;
    savedAt = canResume ? timestamp : 0;
    savedLocation = location ? [NSString stringWithUTF8String:location] : nil;
    savedFarm = canResume && farm ? [NSString stringWithUTF8String:farm] : nil;
    hasRunningGame=running!=0;
    starduo_launcher_play_cancelled();
}
bool starduo_launcher_can_resume(void) { return canResume; }
int64_t starduo_launcher_saved_at(void) { return savedAt; }
NSString *starduo_launcher_saved_location(void) { return savedLocation; }
NSString *starduo_launcher_saved_farm(void) { return savedFarm; }
bool starduo_launcher_is_packaged(void) { return packagedHost; }
bool starduo_launcher_has_home(void) { return hasHome; }
const char *starduo_launcher_checkpoint_id(void) { return selectedCheckpoint.UTF8String; }
bool starduo_launcher_can_sync(void) { return canSync; }
bool starduo_launcher_has_running_game(void) { return hasRunningGame; }
void starduo_launcher_play_pressed(StarDuoLaunchDestination destination, NSString *checkpoint) {
    playPressedAt=CACurrentMediaTime();
    resumeSelection=(int)destination;
    selectedCheckpoint = destination == StarDuoLaunchDestinationCheckpoint ? [checkpoint copy] : nil;
}
void starduo_launcher_play_cancelled(void) {
    selectedCheckpoint = nil;
    playPressedAt=0;
    resumeSelection=-1;
}
int starduo_launcher_resume_selection(void) { return resumeSelection; }
double starduo_launcher_play_elapsed_ms(void) {
    return playPressedAt>0?(CACurrentMediaTime()-playPressedAt)*1000:-1;
}
void *starduo_launcher_mods(int feedback) { return modsCallback ? modsCallback(feedback) : NULL; }
void starduo_launcher_close_mods(void) {
    [NSNotificationCenter.defaultCenter postNotificationName:@"StarDuoLauncherCloseMods" object:nil];
}
void dm_launch_transition(void) {
    extern void dm_gamepad_reset(void);
    dm_gamepad_reset();
    UIApplication.sharedApplication.idleTimerDisabled = YES;
}
