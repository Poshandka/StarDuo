#pragma once
#include "companion_layout.h"

// Leave room for four controls across a short, narrow landscape window.
static inline CGFloat starduo_landscape_unit(CGFloat height, CGFloat width, CGFloat scale) {
    return fmin(fmin(height/430,1.3)*scale, fmax(1,width/560));
}

// The inventory accepts touches beyond its visible frame on both sides.
// Put each secondary control outside that area with room for its grab radius.
static inline CGPoint starduo_secondary_center(CGRect safe, CGFloat u, int right) {
    CGFloat height=safe.size.height;
    CGFloat y=fmin(CGRectGetMinY(safe)+height*.46,CGRectGetMaxY(safe)-242*u);
    // The camera inset already provides a margin. Adding the same thumb
    // clearance again sends the right arrow into the menu on narrow phones.
    CGFloat left=fmax(66*u,CGRectGetMinX(safe)+48*u+1);
    CGFloat x=right ? CGRectGetMaxX(safe)-74*u : left;
    if(y<CGRectGetMinY(safe)+156*u) {
        CGFloat column=fmin(255*u,safe.size.width*.38);
        x=right ? CGRectGetMaxX(safe)-column : CGRectGetMinX(safe)+column;
        y=CGRectGetMaxY(safe)-144*u;
    }
    return CGPointMake(x,y);
}

// Fit both rails into the lower pane without borrowing inventory or navigation
// space. Keep a slot reserved even when a control in that slot is hidden.
static inline dm_companion_pad_layout starduo_dual_pad(dm_companion_pad_layout p, CGFloat scale) {
    CGFloat rail=fmin(p.left.size.width,p.right.size.width);
    CGFloat height=fmin(p.left.size.height,p.right.size.height);
    if (rail<=0 || height<=0) return p;
    // The settings row and the menu's minimum tap height do not scale down.
    CGFloat unit=fmin(fmax(.65,fmin(1.35,scale)),fmin((rail-12)/166,(height-104)/408));
    CGFloat u=p.unit=fmax(.01,unit);
    p.primary_only=0;
    p.settings_visible=1;
    p.stick_grab=1.12;
    p.face_grab=1.10;
    p.stick_r=68*u; p.knob_r=32*u;
    p.right_r=56*u; p.dpad_r=52*u;
    p.face_r=28*u; p.face_gap=49*u; p.face_gap_y=52*u;
    p.shoulder_r=24*u; p.click_r=21*u;
    p.menu_size=CGSizeMake(58*u,39*u);
    p.swap_r=13;
    CGFloat shoulder=1.45*p.shoulder_r, primary=p.face_gap_y+p.face_r*p.face_grab;
    CGFloat action=fmax(22,1.35*p.click_r), secondary=p.right_r*1.4;
    CGFloat space=fmax(0,(height-48-2*(shoulder+primary+action+secondary))/6);
    CGFloat top=space+shoulder;
    CGFloat main=top+shoulder+space+primary;
    CGFloat buttons=main+primary+space+action;
    CGFloat lower=buttons+action+space+secondary;
    for (int right=0;right<=1;right++) {
        CGRect r=right?p.right:p.left;
        CGFloat x=CGRectGetMidX(r), y=r.origin.y, outward=(right?1:-1);
        CGFloat dx=outward*fmax(19,shoulder+4*u);
        p.shoulder[2*right]=CGPointMake(x+dx,y+top);
        p.shoulder[2*right+1]=CGPointMake(x-dx,y+top);
        p.menu[right]=CGPointMake(x+dx,y+buttons);
        p.click[right]=CGPointMake(x-dx,y+buttons);
        if (right) {
            p.face=CGPointMake(x,y+main);
            p.right_stick=CGPointMake(x,y+lower);
        } else {
            p.stick=CGPointMake(x,y+main);
            p.dpad=CGPointMake(x,y+lower);
            p.swap=CGPointMake(x,y+lower+secondary+space+24);
        }
    }
    return p;
}
