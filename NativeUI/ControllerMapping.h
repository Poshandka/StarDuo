#pragma once
#import <Foundation/NSString.h>
#include <stdbool.h>

int starduo_controller_target(int source);
int starduo_controller_default_target(int source);
NSString * _Nullable starduo_controller_game_label(int target);
void starduo_controller_bind(int source,int target);
void starduo_controller_restore(void);
int starduo_controller_dead_zone(void);
void starduo_set_controller_dead_zone(int percent);
void starduo_controller_editor_visible(bool visible);
