#import "save_sync_apple.h"
#import "companion_apple.h"
#import "TouchControlsBridge.h"

void dm_launch_transition(void);
// A companion may supply its own decoded menu tile and bitmap button glyphs.
void dm_gamepad_pixel_theme(int enabled);
void dm_gamepad_pixel_art(CGImageRef image);
void dm_gamepad_pixel_label(NSString *text, CGImageRef image);
