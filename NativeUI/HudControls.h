#pragma once
#import <UIKit/UIKit.h>

CGFloat starduo_hud_health_edge(UIView *pad);
CGPoint starduo_hud_face_center(UIView *pad,CGPoint center,CGFloat gap,CGFloat radius);
CGPoint starduo_hud_shoulder_anchor(CGPoint outer,BOOL right,CGFloat step,CGFloat radius,CGRect safe,CGRect middle);
