// The remote phone's content, wooden recesses and touch targets use the same safe-area layout.
#pragma once
#include "companion_layout.h"

static inline dm_companion_surface_layout starduo_companion_surface_make(CGSize size, int controls) {
    dm_companion_surface_layout surface = dm_companion_surface_make(size, controls);
    if (controls != 3 || CGRectIsEmpty(surface.body)) return surface;

    CGFloat width = size.width, height = surface.body.size.height;
    int portrait = size.height > size.width;
    CGFloat rail = portrait ? floor(width * .46) : floor(fmin(162, width * .20));
    CGFloat inset = fmin(8, rail * .05);
    CGFloat deck = portrait ? fmin(height * .50, fmax(273, fmin(300, height * .405))) : height;
    CGFloat top = height - deck;
    surface.left = CGRectMake(inset, top, rail - inset, deck);
    surface.right = CGRectMake(width - rail, top, rail - inset, deck);
    surface.content = portrait ? CGRectMake(6, 0, width - 12, top)
                               : CGRectMake(rail, 0, width - 2 * rail, height);
    surface.body_scale = fmax(.001, fmin(surface.content.size.width / 1240, surface.content.size.height / 968));
    surface.body_offset = CGPointMake(CGRectGetMidX(surface.content) - 620 * surface.body_scale,
                                      CGRectGetMidY(surface.content) - 484 * surface.body_scale);
    return surface;
}

static inline dm_companion_pad_layout starduo_remote_phone_pad(CGSize size, CGFloat scale, CGFloat rightGutter) {
    dm_companion_surface_layout surface = starduo_companion_surface_make(size, 3);
    dm_companion_pad_layout pad = dm_companion_pad_remote_phone(size, scale);
    pad.left = surface.left;
    pad.right = surface.right;
    // Each rail holds a horizontal shoulder pair with a gap between its hit regions.
    pad.shoulder_r = fmin(25, fmax(0, (surface.left.size.width - 16) / 5.8));
    pad = dm_companion_pad_primary_focus(pad, scale, 0);
    if (size.width <= size.height || pad.face_r <= 0) return pad;

    // Size one square diamond from the opposite thumbstick and the actual
    // space between the shoulder and menu touch targets.
    CGFloat shoulderBottom = pad.shoulder[2].y + fmax(22, pad.shoulder_r * 1.45);
    CGFloat menuTop = CGRectGetMinY(dm_companion_pad_menu_hit(pad, 1));
    CGFloat halfHeight = fmin(pad.face.y - shoulderBottom, menuTop - pad.face.y) - 5;
    CGFloat halfWidth = pad.right.size.width * .5 - 4;
    CGFloat extent = fmin(pad.stick_r * 1.20, fmin(halfWidth, halfHeight));
    if (extent <= 0) return pad;

    const CGFloat spacing = 1.72;
    pad.face_r = extent / (spacing + pad.face_grab);
    pad.face_gap = pad.face_gap_y = pad.face_r * spacing;
    // Keep the diamond aligned with R/ZR and + in either landscape direction.
    // At most six points of optical adjustment use the free outer edge.
    CGFloat extraWidth = fmin(12, fmax(0, rightGutter));
    pad.right.size.width += extraWidth;
    pad.face.x = CGRectGetMidX(pad.right);
    return pad;
}
