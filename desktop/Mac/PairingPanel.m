// SPDX-License-Identifier: GPL-3.0-or-later
#import <Cocoa/Cocoa.h>
#import "companion_apple.h"
extern uint64_t dm_companion_title_id(void);
@interface DMRemotePanel : NSObject <NSWindowDelegate>
@property NSPanel *panel;
@property NSTextField *code,*status;
@property NSButton *toggle;
@property NSTimer *timer;
@end
@implementation DMRemotePanel
- (void)show:(id)sender {
    if(!self.panel){
        self.panel=[[NSPanel alloc]initWithContentRect:NSMakeRect(0,0,440,290) styleMask:NSWindowStyleMaskTitled|NSWindowStyleMaskClosable|NSWindowStyleMaskUtilityWindow|NSWindowStyleMaskNonactivatingPanel backing:NSBackingStoreBuffered defer:NO];
        self.panel.title=@"Stardew — iPhone Second Screen";self.panel.delegate=self;
        self.panel.level=NSFloatingWindowLevel;
        self.panel.collectionBehavior=NSWindowCollectionBehaviorCanJoinAllSpaces|NSWindowCollectionBehaviorFullScreenAuxiliary;
        self.panel.hidesOnDeactivate=NO;
        NSTextField *detail=[NSTextField wrappingLabelWithString:@"On iPhone, open Stardew → Second screen. Select this Mac and enter the code. Keep both devices on the same local network."];
        detail.frame=NSMakeRect(28,176,384,78);[self.panel.contentView addSubview:detail];
        self.code=[NSTextField labelWithString:@""];self.code.alignment=NSTextAlignmentCenter;self.code.font=[NSFont monospacedDigitSystemFontOfSize:42 weight:NSFontWeightSemibold];self.code.frame=NSMakeRect(28,111,384,60);[self.panel.contentView addSubview:self.code];
        self.status=[NSTextField labelWithString:@""];self.status.alignment=NSTextAlignmentCenter;self.status.frame=NSMakeRect(20,76,400,24);[self.panel.contentView addSubview:self.status];
        self.toggle=[NSButton buttonWithTitle:@"Start sharing" target:self action:@selector(toggleSharing:)];self.toggle.frame=NSMakeRect(140,24,160,36);[self.panel.contentView addSubview:self.toggle];
        NSButton *done=[NSButton buttonWithTitle:@"Done" target:self action:@selector(closePanel:)];done.frame=NSMakeRect(332,24,80,36);[self.panel.contentView addSubview:done];
        [self.panel center];
    }
    [self refresh];[self.panel makeKeyAndOrderFront:nil];
    if(!self.timer)self.timer=[NSTimer scheduledTimerWithTimeInterval:.5 target:self selector:@selector(refresh) userInfo:nil repeats:YES];
}
- (void)refresh {
    NSDictionary *state=DMCompanionRemote.shared.status;BOOL hosting=[state[@"role"]isEqual:@"host"];
    self.code.stringValue=state[@"code"]?:@"";self.status.stringValue=state[@"message"]?:@"";self.toggle.title=hosting?@"Stop sharing":@"Start sharing";
}
- (void)toggleSharing:(id)sender {
    if([DMCompanionRemote.shared.status[@"role"]isEqual:@"host"])[DMCompanionRemote.shared stop];else[DMCompanionRemote.shared host];[self refresh];
}
- (void)closePanel:(id)sender { [self.panel close]; }
- (void)windowWillClose:(NSNotification *)note {[self.timer invalidate];self.timer=nil;}
@end
static DMRemotePanel *owner;
void starduo_show_pairing(void) { [owner show:nil]; }
void dm_companion_remote_mac_menu(void) {
    if(dm_companion_title_id()!=UINT64_C(0x0100E65002BB8000))return;
    owner=[DMRemotePanel new];
    [DMCompanionRemote.shared host];
    NSMenu *menu=NSApp.mainMenu.itemArray.firstObject.submenu;[menu addItem:NSMenuItem.separatorItem];
    NSMenuItem *item=[[NSMenuItem alloc]initWithTitle:@"iPhone Second Screen…" action:@selector(show:) keyEquivalent:@""];item.target=owner;[menu addItem:item];
}
