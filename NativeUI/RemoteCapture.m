// Device integration fixture. Uses Apple's controller notifications and the real paired UI.
#import "Bridge.h"
#import <GameController/GameController.h>
#import <QuartzCore/QuartzCore.h>

void starduo_capture_remote_calendar(UIView *pad, UIView *owner) {
    NSDictionary *flags=NSProcessInfo.processInfo.environment;
    if(![flags[@"STARDUO_REMOTE_UI_TEST"] isEqual:@"1"]||![flags[@"STARDUO_UI_TEST_CALENDAR"] isEqual:@"1"])return;
    NSURL *cache=[NSFileManager.defaultManager URLsForDirectory:NSCachesDirectory inDomains:NSUserDomainMask].firstObject;
    NSURL *report=[cache URLByAppendingPathComponent:@"StarDuoCalendarTest.json"];
    BOOL exercisePad=[flags[@"STARDUO_UI_TEST_CONTROLLER"] isEqual:@"1"];
    __weak UIView *surface=owner,*buttons=pad;
    __block GCVirtualController *accessory=nil;
    __block NSString *controllerError=nil;
    __block BOOL attempted=NO,detached=NO;
    __block CFTimeInterval readySince=0;
    CFTimeInterval start=CACurrentMediaTime();
    [NSTimer scheduledTimerWithTimeInterval:.5 repeats:YES block:^(NSTimer *timer){
        UIView *view=surface,*controls=buttons;
        CFTimeInterval now=CACurrentMediaTime();
        if(!view||!controls||now-start>125){[accessory disconnect];[timer invalidate];return;}
        NSDictionary *snapshot=DMCompanionRemote.shared.snapshot;
        BOOL ready=[snapshot[@"stardew.ready"] boolValue]&&[snapshot[@"stardew.page"] intValue]==3;
        if(ready&&!readySince)readySince=now;
        CFTimeInterval elapsed=readySince?now-readySince:0;
        if(exercisePad&&elapsed>=15&&!attempted){
            attempted=YES;
            GCVirtualControllerConfiguration *options=[GCVirtualControllerConfiguration new];
            options.elements=[NSSet setWithObjects:GCInputLeftThumbstick,GCInputButtonA,GCInputButtonB,GCInputButtonX,GCInputButtonY,nil];
            options.hidden=YES;
            accessory=[[GCVirtualController alloc]initWithConfiguration:options];
            [accessory connectWithReplyHandler:^(NSError *error){if(error)dispatch_async(dispatch_get_main_queue(),^{controllerError=error.localizedDescription;});}];
        }
        if(exercisePad&&elapsed>=38&&!detached){detached=YES;[accessory disconnect];}
        NSMutableDictionary *sample=[starduo_native_pad_geometry(controls,view) mutableCopy];
        sample[@"paired"]=@(DMCompanionRemote.shared.paired);
        sample[@"page"]=snapshot[@"stardew.page"]?:@(-1);
        sample[@"days"]=snapshot[@"stardew.notebook.count"]?:@0;
        sample[@"calendarSeconds"]=@(elapsed);
        sample[@"buttonsHidden"]=@(controls.isHidden);
        sample[@"landscape"]=@(UIInterfaceOrientationIsLandscape(view.window.windowScene.interfaceOrientation));
        sample[@"appleController"]=@(accessory.controller!=nil);
        sample[@"controllerError"]=controllerError?:@"";
        sample[@"time"]=@(NSDate.date.timeIntervalSince1970);
        NSData *json=[NSJSONSerialization dataWithJSONObject:sample options:0 error:nil];
        [json writeToURL:report atomically:YES];
    }];
}
