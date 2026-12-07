#import <UIKit/UIKit.h>

// Files can dismiss its view service without delivering a selection. Observe the
// actual dismissal, never the time spent browsing or downloading a cloud file.
@interface StardewImportObserver : UIView <UIDocumentPickerDelegate>
@property(nonatomic, weak) UIDocumentPickerViewController *picker;
@property(nonatomic, strong) id<UIDocumentPickerDelegate> recipient;
@property(nonatomic) BOOL wasVisible;
@property(nonatomic) BOOL reportedMissing;
@end

@implementation StardewImportObserver
- (void)documentPicker:(UIDocumentPickerViewController *)picker didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls {
    id<UIDocumentPickerDelegate> recipient = self.recipient;
    if (urls.count == 0) {
        if (self.reportedMissing) return;
        self.reportedMissing = YES;
    } else {
        self.recipient = nil;
    }
    [recipient documentPicker:picker didPickDocumentsAtURLs:urls];
}
- (void)documentPicker:(UIDocumentPickerViewController *)picker didPickDocumentAtURL:(NSURL *)url {
    [self documentPicker:picker didPickDocumentsAtURLs:url ? @[url] : @[]];
}
- (void)documentPickerWasCancelled:(UIDocumentPickerViewController *)picker {
    id<UIDocumentPickerDelegate> recipient = self.recipient;
    self.recipient = nil;
    if (!self.reportedMissing) [recipient documentPickerWasCancelled:picker];
}
- (void)didMoveToWindow {
    [super didMoveToWindow];
    if (self.window) { self.wasVisible = YES; return; }
    UIDocumentPickerViewController *picker = self.picker;
    if (!self.wasVisible || !self.recipient || !picker) return;
    void (^afterDismissal)(void) = ^{
        if (!self.window && !picker.presentedViewController &&
            (!picker.presentingViewController || picker.isBeingDismissed)) {
            [self documentPicker:picker didPickDocumentsAtURLs:@[]];
        }
    };
    id<UIViewControllerTransitionCoordinator> transition = picker.transitionCoordinator;
    if (![transition animateAlongsideTransition:nil completion:^(id<UIViewControllerTransitionCoordinatorContext> context) {
        if (!context.isCancelled) dispatch_async(dispatch_get_main_queue(), afterDismissal);
    }]) dispatch_async(dispatch_get_main_queue(), afterDismissal);
}
@end

void starduo_watch_import_picker(UIDocumentPickerViewController *picker) {
    StardewImportObserver *observer = [[StardewImportObserver alloc] initWithFrame:CGRectZero];
    observer.picker = picker;
    observer.recipient = picker.delegate;
    observer.userInteractionEnabled = NO;
    observer.accessibilityElementsHidden = YES;
    [picker.view addSubview:observer];
    picker.delegate = observer;
}
