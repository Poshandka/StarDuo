#pragma once
#import <Foundation/Foundation.h>
#import <CoreGraphics/CoreGraphics.h>
#include "companion_layout.h"
// Main-thread UI bridge; the module ABI does not receive these capabilities.
void dm_companion_ui_activity(int source,int busy);
NS_ASSUME_NONNULL_BEGIN
@interface DMCompanion : NSObject
+ (instancetype)shared;
@property(readonly) BOOL supported;
@property(readonly) BOOL adaptivePresentationSupported;
@property(readonly) NSDictionary *touchWalkCalibration;
@property(readonly) NSDictionary *snapshot;
- (void)start;
- (void)setVisible:(BOOL)visible;
// Native game rendering can continue while the companion panel is hidden.
// Zero releases the presentation request on suspension.
- (void)setPresentationAspect:(double)aspect;
- (void)setPresentationSuspended:(BOOL)suspended;
- (void)action:(NSString *)name argument:(int64_t)argument;
- (void)image:(NSString *)key completion:(void (^)(NSData * _Nullable pixels,NSUInteger width,NSUInteger height))completion;
- (void)framePreview:(BOOL)enabled hold:(BOOL)hold;
- (nullable CGImageRef)copyGameFrameForRevision:(int64_t)revision CF_RETURNS_RETAINED NS_SWIFT_NAME(copyGameFrame(revision:));
@end
NS_ASSUME_NONNULL_END
