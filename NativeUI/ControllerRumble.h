#pragma once
#import <Foundation/Foundation.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
void starduo_rumble_settings(void);
float starduo_rumble_gain(void);
uint32_t starduo_local_rumble_route(void);
void starduo_local_rumble_play(uint16_t levels);
NSDictionary *starduo_local_rumble_status(void);
int starduo_controller_can_rumble(int index);
int starduo_controller_vibration(int index,float left,float right,float leftTrigger,float rightTrigger);
#ifdef __cplusplus
}
#endif
