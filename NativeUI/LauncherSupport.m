#import "Bridge.h"

static StarDuoLauncherStart startCallback;
static StarDuoLauncherMods modsCallback;

// .NET keeps its own environment table. Foundation/C startup code needs the
// paths published through libc before the shared Swift launcher is created.
void starduo_launcher_paths(const char *root, const char *save) {
    NSCAssert(root && root[0] && save && save[0], @"Launcher paths are required");
    setenv("DM_ROOT", root, 1);
    setenv("DM_SAVE", save, 1);
    setenv("DM_LANG", "zh-Hans", 1);
}
const char *starduo_launcher_language(void) { return getenv("DM_LANG"); }

// The PC host owns its save path. The shared save-center implementation uses
// this observer only for completed transactions, never for raw game resources.
void (*dm_fs_save_observer)(const char *path);

void starduo_launcher_callbacks(StarDuoLauncherStart start, StarDuoLauncherMods mods) {
    startCallback = start;
    modsCallback = mods;
}
void starduo_launcher_start(void) { if (startCallback) startCallback(); }
void *starduo_launcher_mods(void) { return modsCallback ? modsCallback() : NULL; }
void starduo_launcher_close_mods(void) {
    [NSNotificationCenter.defaultCenter postNotificationName:@"StarDuoLauncherCloseMods" object:nil];
}
void dm_launch_transition(void) {
    extern void dm_gamepad_reset(void);
    dm_gamepad_reset();
    UIApplication.sharedApplication.idleTimerDisabled = YES;
}
