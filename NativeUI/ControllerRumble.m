#import "ControllerRumble.h"
#import "haptics_apple.h"
#include <stdatomic.h>
#include <math.h>

static GCController *selected;
static uint32_t nextRoute;
static atomic_uint currentRoute, nonzeroOutputs, zeroOutputs;
static _Atomic(float) gain = 1;

void starduo_rumble_settings(void) {
    NSUserDefaults *prefs = NSUserDefaults.standardUserDefaults;
    const char *toggle = getenv("DM_RUMBLE"), *strength = getenv("DM_RUMBLE_GAIN");
    NSString *savedToggle = [prefs stringForKey:@"launcher.DM_RUMBLE"];
    NSString *savedGain = [prefs stringForKey:@"launcher.DM_RUMBLE_GAIN"];
    BOOL enabled = toggle ? atoi(toggle) != 0 : ![savedToggle isEqual:@"0"];
    float level = strength ? strtof(strength,NULL) : (savedGain ? savedGain.floatValue : 1);
    atomic_store(&gain, enabled && isfinite(level) ? fminf(3,fmaxf(0,level)) : 0);
}

float starduo_rumble_gain(void) { return atomic_load(&gain); }

// The input view selects the physical pad whose input drives the hosted player.
// Changing devices retires pending packets, even for two identical controllers.
void starduo_select_controller(GCController *controller) {
    @synchronized(GCController.class) {
        if (selected == controller) return;
        atomic_store(&currentRoute,0);
        dm_haptics_apple_init();
        dm_haptics_apple_controller(0,controller);
        selected = controller;
        if (controller.haptics.supportedLocalities.count && (dm_haptics_available() & 1)) {
            if (++nextRoute == 0) ++nextRoute;
            atomic_store(&currentRoute,nextRoute);
        }
    }
}

uint32_t starduo_local_rumble_route(void) {
    return starduo_rumble_gain() > 0 ? atomic_load(&currentRoute) : 0;
}

void starduo_local_rumble_play(uint16_t levels) {
    if (!atomic_load(&currentRoute)) return;
    if (starduo_rumble_gain() <= 0) levels = 0;
    dm_vibration_update pair[] = {
        {0,0,{(levels >> 8)/255.f,110,0,320}},
        {0,1,{0,160,(levels & 255)/255.f,260}}
    };
    dm_haptics_send(pair,2);
}

// Called on the haptic queue after Core Haptics accepts the player/parameters.
void starduo_rumble_engine_level(float intensity) {
    if (intensity > 0) atomic_fetch_add(&nonzeroOutputs,1);
    else atomic_fetch_add(&zeroOutputs,1);
}

NSDictionary *starduo_local_rumble_status(void) {
    @synchronized(GCController.class) {
        return @{@"controller":selected.productCategory ?: @"",@"name":selected.vendorName ?: @"",
            @"localities":[selected.haptics.supportedLocalities.allObjects sortedArrayUsingSelector:@selector(compare:)] ?: @[],
            @"route":@(starduo_local_rumble_route()),@"acceptedNonzero":@(atomic_load(&nonzeroOutputs)),
            @"acceptedZero":@(atomic_load(&zeroOutputs)),@"gain":@(starduo_rumble_gain())};
    }
}
