// SPDX-License-Identifier: GPL-3.0-or-later
#import "companion_remote.h"
#import "companion_apple.h"
#import "LanTransport.h"
#import "PairingStore.h"
#import "ControllerRumble.h"
#import <CommonCrypto/CommonHMAC.h>
#import <CommonCrypto/CommonDigest.h>
#import <ImageIO/ImageIO.h>
#import <QuartzCore/QuartzCore.h>
#include "dm_input.h"
#include <atomic>
#include <ifaddrs.h>
#include <arpa/inet.h>
#if TARGET_OS_IPHONE
#import <UIKit/UIKit.h>
extern "C" void dm_gamepad_reset(void);
#else
#import <AppKit/AppKit.h>
#endif

static NSString *const serviceType=@"starduo-screen";
static const NSUInteger packetLimit=12u<<20;
static std::atomic<bool> remoteClient;
// A route belongs to a single authenticated session and physical controller.
static std::atomic<uint32_t> remoteRumbleGeneration;
static std::atomic<uint64_t> lastGameRumble;
// Enabled only by the XCTest launcher. Each clock sample brackets a host
// timestamp between two readings from the same phone.
static BOOL timingEnabled(void){static BOOL enabled=getenv("STARDUO_REMOTE_TIMING")!=NULL;return enabled;}
static void timingRecord(const char *kind,double a,double b,double c){
    if(!timingEnabled())return;
    static FILE *file;
    if(!file){
        NSString *folder=NSSearchPathForDirectoriesInDomains(NSDocumentDirectory,NSUserDomainMask,YES).firstObject;
        file=fopen([folder stringByAppendingPathComponent:@"remote-timing.csv"].fileSystemRepresentation,"w");
    }
    if(file){fprintf(file,"%s,%.9f,%.9f,%.9f\n",kind,a,b,c);fflush(file);}
}
static NSData *encode(NSDictionary *packet) {
    return [NSPropertyListSerialization dataWithPropertyList:packet format:NSPropertyListBinaryFormat_v1_0 options:0 error:nil];
}
static NSDictionary *decode(NSData *data) {
    if(data.length>packetLimit)return nil;
    id value=[NSPropertyListSerialization propertyListWithData:data options:NSPropertyListImmutable format:nil error:nil];
    return [value isKindOfClass:NSDictionary.class]?value:nil;
}
static NSData *proof(NSString *code,NSData *nonce) {
    NSData *key=[code dataUsingEncoding:NSUTF8StringEncoding];unsigned char digest[CC_SHA256_DIGEST_LENGTH];
    CCHmac(kCCHmacAlgSHA256,key.bytes,key.length,nonce.bytes,nonce.length,digest);
    return [NSData dataWithBytes:digest length:sizeof digest];
}
static BOOL equalProof(NSData *a,NSData *b) {
    if(![a isKindOfClass:NSData.class]||![b isKindOfClass:NSData.class]||a.length!=CC_SHA256_DIGEST_LENGTH||b.length!=a.length)return NO;
    const unsigned char *x=(const unsigned char *)a.bytes,*y=(const unsigned char *)b.bytes;unsigned diff=0;
    for(NSUInteger n=0;n<a.length;n++)diff|=x[n]^y[n];return diff==0;
}
static NSData *png(CGImageRef image) {
    if(!image)return nil;NSMutableData *data=[NSMutableData new];
    CGImageDestinationRef dest=CGImageDestinationCreateWithData((__bridge CFMutableDataRef)data,CFSTR("public.png"),1,nil);
    if(!dest)return nil;CGImageDestinationAddImage(dest,image,nil);BOOL ok=CGImageDestinationFinalize(dest);CFRelease(dest);return ok?data:nil;
}
static CGImageRef fromPNG(NSData *data) {
    if(![data isKindOfClass:NSData.class]||data.length>packetLimit)return nil;
    CGImageSourceRef source=CGImageSourceCreateWithData((__bridge CFDataRef)data,nil);if(!source)return nil;
    NSDictionary *props=CFBridgingRelease(CGImageSourceCopyPropertiesAtIndex(source,0,nil));
    NSUInteger w=[props[(__bridge NSString *)kCGImagePropertyPixelWidth]unsignedIntegerValue],h=[props[(__bridge NSString *)kCGImagePropertyPixelHeight]unsignedIntegerValue];
    CGImageRef image=w&&h&&w<=4096&&h<=4096&&w*h<=12u*1024*1024?CGImageSourceCreateImageAtIndex(source,0,nil):nil;
    CFRelease(source);return image;
}
static BOOL allowedAction(NSString *name) {
    if(![name isKindOfClass:NSString.class]||!name.length||[name hasPrefix:@"test."])return NO;
    // These two bounded payloads are text fields, rather than command names.
    if([name hasPrefix:@"native_text/"]||[name hasPrefix:@"config.text/"])return name.length<=4096;
    if([name hasPrefix:@"mod.bulk.enable/"]||[name hasPrefix:@"mod.bulk.disable/"]){
        NSString *tokens=[name substringFromIndex:NSMaxRange([name rangeOfString:@"/"])];
        return tokens.length>0&&tokens.length<=20000&&[tokens rangeOfCharacterFromSet:
            [[NSCharacterSet characterSetWithCharactersInString:@"0123456789,"] invertedSet]].location==NSNotFound;
    }
    if(name.length>128)return NO;
    if([name hasPrefix:@"config.choice/"]||[name hasPrefix:@"config.number/"]){
        NSString *token=[name substringFromIndex:NSMaxRange([name rangeOfString:@"/"])];
        return token.length>0&&token.length<=19&&[token rangeOfCharacterFromSet:
            [[NSCharacterSet characterSetWithCharactersInString:@"0123456789"] invertedSet]].location==NSNotFound;
    }
    return [name rangeOfCharacterFromSet:[[NSCharacterSet characterSetWithCharactersInString:@"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.-+"]invertedSet]].location==NSNotFound;
}
static NSString *peerLabel(NSString *name) {
    if(![name isKindOfClass:NSString.class] || !name.length || [name caseInsensitiveCompare:@"StarDuo"]==NSOrderedSame)
        return @"Stardew";
    return name;
}
static NSString *displayName(void) {
#if TARGET_OS_IPHONE
    NSString *name=UIDevice.currentDevice.name;
#else
    NSString *name=NSProcessInfo.processInfo.hostName;
#endif
    NSMutableString *result=[NSMutableString new];
    [name enumerateSubstringsInRange:NSMakeRange(0,name.length) options:NSStringEnumerationByComposedCharacterSequences usingBlock:^(NSString *part,NSRange a,NSRange b,BOOL *stop){
        if([result lengthOfBytesUsingEncoding:NSUTF8StringEncoding]+[part lengthOfBytesUsingEncoding:NSUTF8StringEncoding]>48){*stop=YES;return;}[result appendString:part];
    }];return peerLabel(result);
}
static NSString *localAddress(uint16_t port){
    if(!port)return @"";
    struct ifaddrs *interfaces=NULL;if(getifaddrs(&interfaces))return @"";
    NSString *result=@"";
    for(struct ifaddrs *item=interfaces;item;item=item->ifa_next){
        if(!item->ifa_addr||item->ifa_addr->sa_family!=AF_INET||strncmp(item->ifa_name,"en",2))continue;
        char address[INET_ADDRSTRLEN];inet_ntop(AF_INET,&((struct sockaddr_in *)item->ifa_addr)->sin_addr,address,sizeof address);
        result=[NSString stringWithFormat:@"%s:%u",address,port];break;
    }freeifaddrs(interfaces);return result;
}
@interface DMCompanionRemote () <SDLanSessionDelegate,SDLanAdvertiserDelegate,SDLanBrowserDelegate> {
    SDLanSession *_session;SDLanAdvertiser *_advertiser;SDLanBrowser *_browser;
    SDLanBrowser *_promptBrowser;SDLanAdvertiser *_promptRequest;
    CFTimeInterval _lastPairingPrompt;
#if TARGET_OS_IPHONE
    UILabel *_codeBanner;
#endif
    SDPairingStore *_trust;
    NSDictionary *_savedHosts;
    NSMutableDictionary<NSString *,SDLanPeer *> *_trustedPeers;
    NSMutableDictionary<NSString *,SDLanAdvertiser *> *_trustedListeners;
    NSString *_hostID,*_channelKey;
    BOOL _resumeRequested;
    SDLanPeer *_peer,*_pairedPeer;NSMutableDictionary<NSString *,SDLanPeer *> *_peers;
    NSMutableDictionary<NSString *,NSDictionary *> *_peerInfo;
    NSString *_role,*_message,*_code,*_chosen,*_chosenName,*_sessionID,*_workspace;NSData *_nonce;
    SDLanPeer *_attemptPeer;
    BOOL _fresh;
    BOOL _timedMoving;
    CFTimeInterval _lastClockProbe;
    uint64_t _actionSequence,_actionReceived;
    BOOL _paired,_active,_busy,_awaitingFrame,_connecting;NSUInteger _attempts;uint64_t _sequence,_received,_inputSequence,_inputReceived;
    NSMutableOrderedSet<NSString *> *_hostImageKeys;
    NSString *_activeImageKey,*_activeImageSession;
    NSTimer *_timer;dispatch_queue_t _encoding;NSDictionary *_snapshot;
    CGImageRef _frame;int64_t _frameRevision,_frameImageRevision;CFTimeInterval _lastInput,_lastFrame,_lastConnect,_lastPhonePacket;
    uint64_t _buttons;int32_t _lx,_ly,_rx,_ry;
    NSCache<NSString *,NSDictionary *> *_images;NSMutableDictionary<NSString *,NSMutableArray *> *_imageRequests;
    NSUInteger _statePackets,_actionPackets,_inputPackets,_imagePackets,_previewSends,_previewReuses;
    CFTimeInterval _lastDiagnostic;
    uint32_t _phoneRumbleRoute, _nextRumbleGeneration;
    uint64_t _rumbleSequence, _rumbleReceived;
    uint16_t _wantedRumble, _sentRumble;
    CFTimeInterval _lastRumbleSend, _lastRumbleReceive;
}
- (void)gameRumble:(uint16_t)levels generation:(uint32_t)generation;
@end
@implementation DMCompanionRemote
+ (instancetype)shared {static DMCompanionRemote *r;static dispatch_once_t once;dispatch_once(&once,^{r=[self new];});return r;}
- (instancetype)init {
    if((self=[super init])){_role=@"idle";_message=@"Second screen";_snapshot=@{};_peers=[NSMutableDictionary new];_peerInfo=[NSMutableDictionary new];_images=[NSCache new];_images.totalCostLimit=64u<<20;_imageRequests=[NSMutableDictionary new];_hostImageKeys=[NSMutableOrderedSet orderedSet];_encoding=dispatch_queue_create("starduo.remote.encode",DISPATCH_QUEUE_SERIAL);_active=YES;}
    return self;
}
- (BOOL)clientMode {return remoteClient.load();}
- (BOOL)paired {@synchronized(self){return _paired;}}
- (NSDictionary *)snapshot {@synchronized(self){return _snapshot;}}
- (NSDictionary *)status {
    NSAssert(NSThread.isMainThread,@"Remote status belongs to the main thread");
    NSMutableArray *peers=[NSMutableArray new];
    NSMutableSet *ids=[NSMutableSet setWithArray:_peers.allKeys];if(_savedHosts)[ids addObjectsFromArray:_savedHosts.allKeys];
    for(NSString *key in [ids.allObjects sortedArrayUsingSelector:@selector(compare:)]){
        NSDictionary *saved=_savedHosts[key],*info=_peerInfo[key]?:saved;
        BOOL reachable=saved?_trustedPeers[saved[@"id"]]!=nil:_peers[key]!=nil;
        [peers addObject:@{@"id":key,@"name":peerLabel(info[@"name"]?:_peers[key].displayName),@"platform":info[@"platform"]?:@"",
            @"saved":saved?@"1":@"0",@"online":reachable?@"1":@"0",@"pairable":_peers[key]?@"1":@"0"}];
    }
    return @{@"role":_role,@"message":_message?:@"",@"paired":@(self.paired),@"workspace":_workspace?:@"",@"fresh":@(_fresh),@"code":[_role isEqual:@"host"]?(_code?:@""):@"",@"address":[_role isEqual:@"host"]?localAddress(_advertiser.port):@"",@"peers":peers,@"host":_chosenName?peerLabel(_chosenName):@"",@"session":_sessionID?:@""};
}
- (void)notify { [NSNotificationCenter.defaultCenter postNotificationName:@"StarDuoRemoteChanged" object:self]; }
- (void)makeSession {
    _active=YES;
    if(!_trust)_trust=[SDPairingStore new];
    _trustedPeers=[NSMutableDictionary new];_trustedListeners=[NSMutableDictionary new];
#if TARGET_OS_IPHONE
    // The remote screen is hosted inside UIKit. A SwiftUI scene phase is
    // not guaranteed to change when this controller goes to the lock screen.
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(suspending:) name:UIApplicationWillResignActiveNotification object:nil];
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(resuming:) name:UIApplicationDidBecomeActiveNotification object:nil];
#else
    [NSWorkspace.sharedWorkspace.notificationCenter addObserver:self selector:@selector(suspending:) name:NSWorkspaceWillSleepNotification object:nil];
    [NSWorkspace.sharedWorkspace.notificationCenter addObserver:self selector:@selector(resuming:) name:NSWorkspaceDidWakeNotification object:nil];
    [NSDistributedNotificationCenter.defaultCenter addObserver:self selector:@selector(suspending:) name:@"com.apple.screenIsLocked" object:nil];
    [NSDistributedNotificationCenter.defaultCenter addObserver:self selector:@selector(resuming:) name:@"com.apple.screenIsUnlocked" object:nil];
#endif
    _peer=[[SDLanPeer alloc]initWithDisplayName:displayName()];
    _session=[[SDLanSession alloc]initWithPeer:_peer securityIdentity:nil encryptionPreference:SDLanEncryptionRequired];_session.delegate=self;_session.pairingCode=_code;
    _timer=[NSTimer timerWithTimeInterval:1.0/15 repeats:YES block:^(NSTimer *timer){[self tick];}];
    [NSRunLoop.mainRunLoop addTimer:_timer forMode:NSRunLoopCommonModes];
}
- (void)host {
    if([_role isEqual:@"host"])return;
    [self stop];if(!DMCompanion.shared.supported)return;
    _role=@"host";_message=@"Waiting for iPhone";_code=[NSString stringWithFormat:@"%06u",arc4random_uniform(1000000)];
    [self makeSession];
    _hostID=_trust.deviceID?:NSUUID.UUID.UUIDString;_sessionID=_hostID;
#if TARGET_OS_IPHONE
    NSString *platform=@"iPad";
#else
    NSString *platform=@"Mac";
#endif
    _advertiser=[[SDLanAdvertiser alloc]initWithPeer:_peer discoveryInfo:@{@"name":displayName(),@"platform":platform,@"id":_hostID,@"protocol":@"1"} serviceType:serviceType];
    _advertiser.delegate=self;_advertiser.pairingCode=_code;[_advertiser startAdvertisingPeer];[self notify];
#if TARGET_OS_IPHONE
    if(UIDevice.currentDevice.userInterfaceIdiom==UIUserInterfaceIdiomPad){
        _promptBrowser=[[SDLanBrowser alloc]initWithPeer:_peer serviceType:serviceType];
        _promptBrowser.delegate=self;[_promptBrowser startBrowsingForPeers];
    }
#endif
    for(NSDictionary *ticket in _trust.trustedPhones.allValues)[self advertiseTicket:ticket];
}
- (void)advertiseTicket:(NSDictionary *)ticket {
    NSString *token=ticket[@"id"];if(!token||_trustedListeners[token])return;
    SDLanAdvertiser *listener=[[SDLanAdvertiser alloc]initWithPeer:_peer discoveryInfo:@{@"id":token,@"protocol":@"trusted-1"} serviceType:serviceType];
    listener.pairingCode=ticket[@"key"];listener.delegate=self;_trustedListeners[token]=listener;[listener startAdvertisingPeer];
}
- (void)browse {
#if TARGET_OS_IPHONE
    starduo_rumble_settings();
#endif
    [self stop];_role=@"client";remoteClient=true;_message=@"Looking for Mac or iPad";[self makeSession];
    _savedHosts=_trust.savedHosts;
    _browser=[[SDLanBrowser alloc]initWithPeer:_peer serviceType:serviceType];_browser.delegate=self;[_browser startBrowsingForPeers];[self notify];
}
- (void)beginPhoneSession {
    [self browse];
    if(_savedHosts.count==1)[self connect:_savedHosts.allKeys.firstObject code:@""];
}
- (void)requestPairingDisplay:(NSString *)hostID {
    [_promptRequest stopAdvertisingPeer];_promptRequest=nil;
    if(!self.clientMode||!_active||!_peers[hostID]||self.paired)return;
    SDLanAdvertiser *request=[[SDLanAdvertiser alloc]initWithPeer:_peer discoveryInfo:@{@"protocol":@"display-1",@"id":NSUUID.UUID.UUIDString,@"target":hostID} serviceType:serviceType];
    request.pairingCode=NSUUID.UUID.UUIDString;
    _promptRequest=request;[request startAdvertisingPeer];
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW,10*NSEC_PER_SEC),dispatch_get_main_queue(),^{
        if(self->_promptRequest==request){[request stopAdvertisingPeer];self->_promptRequest=nil;}
    });
}
#if TARGET_OS_IPHONE
- (void)showPairingDisplay {
    if(!_active||self.paired||_code.length!=6||CACurrentMediaTime()-_lastPairingPrompt<8)return;
    UIWindow *window=nil;
    for(UIScene *scene in UIApplication.sharedApplication.connectedScenes)
        if([scene isKindOfClass:UIWindowScene.class]&&scene.activationState==UISceneActivationStateForegroundActive)
            for(UIWindow *candidate in ((UIWindowScene *)scene).windows)if(candidate.isKeyWindow)window=candidate;
    if(!window)return;
    _lastPairingPrompt=CACurrentMediaTime();[_codeBanner removeFromSuperview];
    UILabel *label=[UILabel new];_codeBanner=label;label.translatesAutoresizingMaskIntoConstraints=NO;
    label.text=[NSString stringWithFormat:@"  iPhone 副屏配对码  %@  ",_code];label.textColor=UIColor.whiteColor;
    label.backgroundColor=[UIColor colorWithWhite:.12 alpha:.92];label.font=[UIFont monospacedDigitSystemFontOfSize:19 weight:UIFontWeightSemibold];
    label.layer.cornerRadius=8;label.clipsToBounds=YES;label.textAlignment=NSTextAlignmentCenter;
    label.accessibilityIdentifier=@"StarDuoPairingCode";[window addSubview:label];
    [NSLayoutConstraint activateConstraints:@[[label.centerXAnchor constraintEqualToAnchor:window.centerXAnchor],
        [label.topAnchor constraintEqualToAnchor:window.safeAreaLayoutGuide.topAnchor constant:8],
        [label.heightAnchor constraintEqualToConstant:38]]];
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW,30*NSEC_PER_SEC),dispatch_get_main_queue(),^{[label removeFromSuperview];if(self->_codeBanner==label)self->_codeBanner=nil;});
}
#endif
- (void)connect:(NSString *)peerID code:(NSString *)code {
    if(_connecting||self.paired||![_role isEqual:@"client"])return;
    NSDictionary *saved=_savedHosts[peerID];BOOL resume=code.length==0;
    if(resume&&!saved)return;
    if(!resume&&(code.length!=6||[code rangeOfCharacterFromSet:
        [[NSCharacterSet characterSetWithCharactersInString:@"0123456789"] invertedSet]].location!=NSNotFound))return;
    SDLanPeer *endpoint=resume?_trustedPeers[saved[@"id"]]:_peers[peerID];
    _resumeRequested=resume;_chosen=[peerID copy];_code=resume?nil:[code copy];
    _chosenName=_peerInfo[peerID][@"name"]?:saved[@"name"]?:endpoint.displayName;
    if(!endpoint){_message=@"等待主机开启共享";[self notify];return;}
    _connecting=YES;_attemptPeer=endpoint;_channelKey=resume?saved[@"key"]:_code;_session.pairingCode=_channelKey;
    _message=@"Connecting";_lastConnect=CACurrentMediaTime();
    [_browser invitePeer:endpoint toSession:_session withContext:encode(@{@"protocol":@1}) timeout:15];[self notify];
}
- (void)forgetHost:(NSString *)hostID {
    if(!self.clientMode||![_trust forgetHost:hostID])return;
    if([_chosen isEqual:hostID]){[self browse];return;}
    _savedHosts=_trust.savedHosts;[self notify];
}
- (void)connectAddress:(NSString *)address code:(NSString *)code{
    if(address.length>255)return;
    NSURLComponents *parts=[NSURLComponents componentsWithString:[@"starduo://" stringByAppendingString:address]];
    if(!parts.host.length||parts.port.intValue<1||parts.port.intValue>65535||parts.user||parts.password||parts.query||parts.fragment||parts.path.length)return;
    NSString *key=[@"manual:" stringByAppendingString:address];
    SDLanPeer *peer=[[SDLanPeer alloc]initWithDisplayName:address];peer.endpoint=nw_endpoint_create_host(parts.host.UTF8String,parts.port.stringValue.UTF8String);
    _peers[key]=peer;_peerInfo[key]=@{@"name":address,@"platform":@""};[self connect:key code:code];
}
- (BOOL)send:(NSDictionary *)packet to:(SDLanPeer *)peer session:(SDLanSession *)session reliable:(BOOL)reliable {
    if(!peer||session!=_session||![session.connectedPeers containsObject:peer])return NO;
    if(self.paired&&[peer isEqual:_pairedPeer]&&!packet[@"session"]){NSMutableDictionary *scoped=[packet mutableCopy];scoped[@"session"]=_sessionID;packet=scoped;}
    NSData *data=encode(packet);if(!data||data.length>packetLimit)return NO;
    return [session sendData:data toPeers:@[peer] withMode:reliable?SDLanSendReliable:SDLanSendUnreliable error:nil];
}
- (void)stop {
    [_hostImageKeys removeAllObjects];
    NSAssert(NSThread.isMainThread,@"Remote lifecycle belongs to the main thread");
    [self resetRumble];
    [NSNotificationCenter.defaultCenter removeObserver:self];
    [_promptRequest stopAdvertisingPeer];_promptRequest=nil;
    _promptBrowser.delegate=nil;[_promptBrowser stopBrowsingForPeers];_promptBrowser=nil;
#if TARGET_OS_IPHONE
    [_codeBanner removeFromSuperview];_codeBanner=nil;
#endif
#if !TARGET_OS_IPHONE
    [NSWorkspace.sharedWorkspace.notificationCenter removeObserver:self];
    [NSDistributedNotificationCenter.defaultCenter removeObserver:self];
#endif
    [_timer invalidate];_timer=nil;_advertiser.delegate=nil;[_advertiser stopAdvertisingPeer];_advertiser=nil;_browser.delegate=nil;[_browser stopBrowsingForPeers];_browser=nil;
    for(SDLanAdvertiser *listener in _trustedListeners.allValues){listener.delegate=nil;[listener stopAdvertisingPeer];}
    _trustedListeners=nil;_trustedPeers=nil;_savedHosts=nil;_hostID=nil;_channelKey=nil;_resumeRequested=NO;
    _session.delegate=nil;[_session disconnect];_session=nil;
    if([_role isEqual:@"host"]){[DMCompanion.shared setRemotePresented:NO];dm_input_remote_reset();}
    remoteClient=false;_role=@"idle";_message=@"Second screen";_pairedPeer=nil;_paired=NO;_nonce=nil;_code=nil;_chosen=nil;_chosenName=nil;_sessionID=nil;
    _sequence=_received=_inputSequence=_inputReceived=0;_attempts=0;_busy=NO;_awaitingFrame=NO;_connecting=NO;_buttons=0;_lx=_ly=_rx=_ry=0;_lastInput=_lastFrame=0;
    _attemptPeer=nil;_workspace=nil;_fresh=NO;_actionSequence=_actionReceived=0;
    [_peers removeAllObjects];[_peerInfo removeAllObjects];[_images removeAllObjects];
    for(NSArray *callbacks in _imageRequests.allValues)for(void(^callback)(NSData *,NSUInteger,NSUInteger) in callbacks)callback(nil,0,0);[_imageRequests removeAllObjects];
    @synchronized(self){_snapshot=@{};if(_frame)CGImageRelease(_frame);_frame=nil;_frameRevision=_frameImageRevision=0;}[self notify];
}
- (void)lostConnection {
    [_hostImageKeys removeAllObjects];
    [self resetRumble];
    _paired=NO;_fresh=NO;_pairedPeer=nil;_attemptPeer=nil;_nonce=nil;_inputReceived=0;_awaitingFrame=NO;_connecting=NO;_busy=NO;_lastPhonePacket=0;
    if([_role isEqual:@"host"]){dm_input_remote_reset();[DMCompanion.shared setRemotePresented:NO];_message=@"Waiting for iPhone";}
    else{
        _buttons=0;_lx=_ly=_rx=_ry=0;
#if TARGET_OS_IPHONE
        dm_gamepad_reset();
#endif
        _message=(_resumeRequested||_code)?@"Connection lost. Reconnecting":@"Pairing code did not match";
        for(NSArray *callbacks in _imageRequests.allValues)for(void(^callback)(NSData *,NSUInteger,NSUInteger) in callbacks)callback(nil,0,0);
        [_imageRequests removeAllObjects];
    }
    [self notify];
}
- (void)suspending:(NSNotification *)note {[self active:NO];}
- (void)resuming:(NSNotification *)note {[self active:YES];}
- (void)active:(BOOL)active {
    if(active==_active)return;
    _active=active;
    if(!active){
        [self resetRumble];
        if(self.clientMode)_fresh=NO;
#if TARGET_OS_IPHONE
        [_codeBanner removeFromSuperview];_codeBanner=nil;
#endif
        _buttons=0;_lx=_ly=_rx=_ry=0;
        if(self.clientMode)[self sendInput];else if([_role isEqual:@"host"])dm_input_remote_reset();
        SDLanPeer *peer=_pairedPeer?:_attemptPeer;
        if(peer)[_session cancelConnectPeer:peer];
    }else if(self.clientMode){
        _lastConnect=0;[self tick];
    }
    [self notify];
}
- (void)releaseSilentPhone {
    // The client sends input heartbeats even at rest. Wi-Fi can leave a dead
    // TCP connection apparently open long after the phone process has exited.
    if(!_active||![_role isEqual:@"host"]||!self.paired||CACurrentMediaTime()-_lastPhonePacket<8)return;
    SDLanPeer *old=_pairedPeer;
    [_session cancelConnectPeer:old];
    if(old==_pairedPeer)[self lostConnection];
}
- (void)tick {
    [self releaseSilentPhone];
    CFTimeInterval now=CACurrentMediaTime();
    if (_active && self.paired && _phoneRumbleRoute && (_wantedRumble || _sentRumble))
        [self flushRumble:now];
#if TARGET_OS_IPHONE
    if (self.clientMode && _lastRumbleReceive && now - _lastRumbleReceive > .65) {
        starduo_local_rumble_play(0); _lastRumbleReceive=0;
    }
#endif
    const char *diagnostic=getenv("STARDUO_REMOTE_TEST_REPORT");
    if(diagnostic&&CACurrentMediaTime()-_lastDiagnostic>.5){
        _lastDiagnostic=CACurrentMediaTime();NSMutableDictionary *record=[self.status mutableCopy];
        record[@"statePackets"]=@(_statePackets);record[@"actionPackets"]=@(_actionPackets);record[@"inputPackets"]=@(_inputPackets);record[@"imagePackets"]=@(_imagePackets);
#if TARGET_OS_IPHONE
        record[@"pairingCodeVisible"]=@(_codeBanner.window!=nil);
#endif
        record[@"previewSends"]=@(_previewSends);record[@"previewReuses"]=@(_previewReuses);
        record[@"snapshot"]=self.clientMode?self.snapshot:DMCompanion.shared.snapshot;
#if TARGET_OS_IPHONE
        record[@"controllerRumble"]=starduo_local_rumble_status();
#endif
        record[@"rumbleSent"]=@(_rumbleSequence);record[@"rumbleReceived"]=@(_rumbleReceived);
        NSString *path=[NSString stringWithUTF8String:diagnostic];
        if([path isEqualToString:@"documents"]){
            BOOL isolated=getenv("STARDUO_ISOLATED_DEVICE_TEST")&&getenv("STARDUO_INTEGRATION_TEST");
            NSURL *directory=[NSFileManager.defaultManager URLsForDirectory:isolated?NSCachesDirectory:NSDocumentDirectory inDomains:NSUserDomainMask].firstObject;
            if(isolated)directory=[directory URLByAppendingPathComponent:@"StarDuoDeviceValidation/TestResults" isDirectory:YES];
            path=[directory URLByAppendingPathComponent:@"remote-status.json"].path;
        }
        NSData *data=[NSJSONSerialization dataWithJSONObject:record options:0 error:nil];[data writeToFile:path atomically:YES];
    }
    if(self.clientMode){
        if(self.paired){
            if(_active&&_awaitingFrame&&CACurrentMediaTime()-_lastFrame>4){[_session cancelConnectPeer:_pairedPeer];return;}
            if(_active&&CACurrentMediaTime()-_lastInput>=.1)[self sendInput];
            // One outstanding frame bounds queued bytes when Wi-Fi is slow.
            if(!_awaitingFrame&&_active){
                NSDictionary *request=@{@"type":@"frame"};
                @synchronized(self){if(_fresh&&_frame)request=@{@"type":@"frame",@"knownFrame":@(_frameRevision),@"knownImage":@(_frameImageRevision)};}
                _awaitingFrame=[self send:request to:_pairedPeer session:_session reliable:YES];
            }
        }else if(_connecting&&CACurrentMediaTime()-_lastConnect>10){
            [_session cancelConnectPeer:_attemptPeer];
        }else if(_active&&!_connecting&&_chosen&&CACurrentMediaTime()-_lastConnect>1){
            NSDictionary *saved=_savedHosts[_chosen];
            if(_resumeRequested&&saved&&_trustedPeers[saved[@"id"]])[self connect:_chosen code:@""];
            else if(!_resumeRequested&&_code&&_peers[_chosen])[self connect:_chosen code:_code];
        }
    }
}
- (void)sendInput {
    if(!self.paired)return;_lastInput=CACurrentMediaTime();
    if(timingEnabled()&&_lastInput-_lastClockProbe>.5){
        _lastClockProbe=_lastInput;
        [self send:@{@"type":@"testClock",@"phone":@(_lastInput)} to:_pairedPeer session:_session reliable:YES];
    }
    uint32_t route = 0;
#if TARGET_OS_IPHONE
    if (_active) route=starduo_local_rumble_route();
#endif
    [self send:@{@"type":@"input",@"sequence":@(++_inputSequence),@"rumbleRoute":@(route),@"buttons":@(_active?_buttons:0),@"axes":@[@(_active?_lx:0),@(_active?_ly:0),@(_active?_rx:0),@(_active?_ry:0)]} to:_pairedPeer session:_session reliable:YES];
}
- (void)resetRumble {
    remoteRumbleGeneration.store(0); lastGameRumble.store(0);
    _phoneRumbleRoute=0; _wantedRumble=_sentRumble=0;
    _lastRumbleSend=_lastRumbleReceive=0; _rumbleSequence=_rumbleReceived=0;
#if TARGET_OS_IPHONE
    if (self.clientMode) starduo_local_rumble_play(0);
#endif
}
- (void)setPhoneRumbleRoute:(uint32_t)route {
    if (route==_phoneRumbleRoute) return;
    remoteRumbleGeneration.store(0); lastGameRumble.store(0);
    _phoneRumbleRoute=route; _wantedRumble=_sentRumble=0; _lastRumbleSend=0;
    if (route) {
        if (++_nextRumbleGeneration==0) ++_nextRumbleGeneration;
        remoteRumbleGeneration.store(_nextRumbleGeneration);
    }
}
- (void)gameRumble:(uint16_t)levels generation:(uint32_t)generation {
    if (generation!=remoteRumbleGeneration.load() || !_phoneRumbleRoute || !self.paired || !_active) return;
    _wantedRumble=levels;
    [self flushRumble:CACurrentMediaTime()];
}
- (void)flushRumble:(CFTimeInterval)now {
    // Send both edges immediately. Limit fades to 30 updates/s and renew held
    // vibrations so the phone can silence its motors if the link goes away.
    if (!_wantedRumble && !_sentRumble) return;
    if (_wantedRumble && _sentRumble && now-_lastRumbleSend < (_wantedRumble==_sentRumble ? .18 : 1./30)) return;
    if ([self send:@{@"type":@"rumble",@"route":@(_phoneRumbleRoute),@"sequence":@(++_rumbleSequence),@"levels":@(_wantedRumble)}
              to:_pairedPeer session:_session reliable:YES]) {
        _sentRumble=_wantedRumble; _lastRumbleSend=now;
    }
}
- (void)input:(uint64_t)buttons lx:(int32_t)lx ly:(int32_t)ly rx:(int32_t)rx ry:(int32_t)ry {
    if(!_active||!self.paired||!_fresh)return;
    if(_buttons==(buttons&0xffff)&&_lx==lx&&_ly==ly&&_rx==rx&&_ry==ry)return;
    if(timingEnabled()){
        BOOL moving=(int64_t)lx*lx+(int64_t)ly*ly>8192LL*8192;
        if(moving!=_timedMoving){
            _timedMoving=moving;
            timingRecord(moving?"press":"release",CACurrentMediaTime(),[_snapshot[@"stardew.page"]doubleValue],[_snapshot[@"stardew.ui.chest"]doubleValue]);
        }
    }
    _buttons=buttons&0xffff;_lx=lx;_ly=ly;_rx=rx;_ry=ry;[self sendInput];
}
- (void)action:(NSString *)name argument:(int64_t)argument {
    if(self.paired&&_fresh&&_active&&allowedAction(name))[self send:@{@"type":@"action",@"name":name,@"value":@(argument),@"actionID":@(++_actionSequence)} to:_pairedPeer session:_session reliable:YES];
}
- (void)image:(NSString *)key completion:(void (^)(NSData *,NSUInteger,NSUInteger))completion {
    dispatch_async(dispatch_get_main_queue(),^{
        NSDictionary *cached=[self->_images objectForKey:key];if(cached){completion(cached[@"data"],[cached[@"w"]unsignedIntegerValue],[cached[@"h"]unsignedIntegerValue]);return;}
        if(!self.paired || ![key hasPrefix:@"module:stardew/"] || key.length>4096){completion(nil,0,0);return;}
        NSMutableArray *callbacks=self->_imageRequests[key];if(callbacks){[callbacks addObject:[completion copy]];return;}
        self->_imageRequests[key]=[NSMutableArray arrayWithObject:[completion copy]];
        if(![self send:@{@"type":@"image",@"key":key} to:self->_pairedPeer session:self->_session reliable:YES]){[self->_imageRequests removeObjectForKey:key];completion(nil,0,0);}
    });
}
- (CGImageRef)copyFrame:(int64_t)revision {@synchronized(self){return _frame&&revision==_frameRevision?CGImageRetain(_frame):nil;}}
- (void)sendFrame:(SDLanPeer *)peer session:(SDLanSession *)session knownFrame:(id)knownFrame knownImage:(id)knownImage {
    if(_busy){[self send:@{@"type":@"busy"} to:peer session:session reliable:YES];return;}
    _busy=YES;uint64_t sequence=++_sequence;NSString *identity=_sessionID;
    // The backend publishes on the game/main thread. Retain one coherent
    // snapshot and frame there, then encode without touching live game state.
    NSDictionary *state=DMCompanion.shared.snapshot;int64_t revision=[state[@"present.previewRevision"]longLongValue];
    BOOL cached=[knownFrame isKindOfClass:NSNumber.class]&&revision>0&&[knownFrame longLongValue]==revision;
    NSNumber *imageRevision=state[@"present.previewImageRevision"];
    if(imageRevision.longLongValue>0 && [knownImage isKindOfClass:NSNumber.class] && [imageRevision isEqual:knownImage])cached=YES;
    CGImageRef frame=cached?NULL:[DMCompanion.shared copyGameFrameForRevision:revision];
    if(cached)++_previewReuses;
    dispatch_async(_encoding,^{@autoreleasepool{
        NSData *data=png(frame);if(frame)CGImageRelease(frame);
        NSMutableDictionary *packet=[@{@"type":@"state",@"sequence":@(sequence),@"snapshot":state,@"revision":@(revision),@"session":identity?:@""}mutableCopy];if(data)packet[@"png"]=data;
        dispatch_async(dispatch_get_main_queue(),^{
            if(session!=self->_session||peer!=self->_pairedPeer||![identity isEqual:self->_sessionID])return;
            self->_busy=NO;
            if(self.paired&&[identity isEqual:self->_sessionID]&&[self send:packet to:peer session:session reliable:YES]&&data)
                ++self->_previewSends;
        });
    }});
}
// Queue keys, not pixel buffers. The frame encoder can run between two ordinary images.
- (void)sendNextImage {
    if(_activeImageKey || !self.paired || ![_role isEqual:@"host"] || !_hostImageKeys.count)return;
    NSString *key=_hostImageKeys.firstObject,*identity=_sessionID;
    [_hostImageKeys removeObjectAtIndex:0];
    SDLanSession *session=_session;
    SDLanPeer *peer=_pairedPeer;
    _activeImageKey=key;_activeImageSession=identity;
    [DMCompanion.shared image:key completion:^(NSData *pixels,NSUInteger w,NSUInteger h){
        // The bridge owns an immutable RGBA snapshot. Game textures stay on the game thread.
        NSData *rgba=(w && h && w<=4096 && h<=4096 && pixels.length==w*h*4)?[pixels copy]:nil;
        dispatch_async(self->_encoding,^{ @autoreleasepool{
            NSData *encoded=nil;
            if(rgba){
                CGDataProviderRef provider=CGDataProviderCreateWithCFData((__bridge CFDataRef)rgba);
                CGColorSpaceRef rgb=CGColorSpaceCreateDeviceRGB();
                CGImageRef image=(provider&&rgb)?CGImageCreate(w,h,8,32,w*4,rgb,kCGImageAlphaPremultipliedLast,provider,nil,false,kCGRenderingIntentDefault):NULL;
                if(image){encoded=png(image);CGImageRelease(image);}
                if(rgb)CGColorSpaceRelease(rgb);
                if(provider)CGDataProviderRelease(provider);
            }
            NSDictionary *empty=@{@"type":@"image",@"key":key,@"session":identity};
            NSData *packet=nil;
            if(encoded && encoded.length<packetLimit){
                NSMutableDictionary *response=[empty mutableCopy];
                response[@"png"]=encoded;
                packet=encode(response);
            }
            // Complete the client's pending key even when a mod texture exceeds the wire limit.
            if(!packet || packet.length>packetLimit)packet=encode(empty);
            dispatch_async(dispatch_get_main_queue(),^{
                self->_activeImageKey=nil;self->_activeImageSession=nil;
                if(self.paired && session==self->_session && peer==self->_pairedPeer && [identity isEqual:self->_sessionID])
                    [session sendData:packet toPeers:@[peer] withMode:SDLanSendReliable error:nil];
                [self sendNextImage];
            });
        }});
    }];
}
- (void)receive:(NSDictionary *)packet peer:(SDLanPeer *)peer session:(SDLanSession *)session {
    if(session!=_session||!packet)return;NSString *type=packet[@"type"];if(![type isKindOfClass:NSString.class])return;
    if([_role isEqual:@"host"]&&[type isEqual:@"proof"]&&!self.paired&&[peer isEqual:_pairedPeer]){
        if(_nonce.length==32&&_channelKey.length&&equalProof(packet[@"proof"],proof(_channelKey,_nonce))){
            _sessionID=NSUUID.UUID.UUIDString;
            _paired=YES;_lastPhonePacket=CACurrentMediaTime();_message=@"iPhone connected";_attempts=0;_inputReceived=_actionReceived=0;
#if TARGET_OS_IPHONE
            [_codeBanner removeFromSuperview];_codeBanner=nil;
#endif
            // On Mac, start sampling without creating a local panel lease.
            [DMCompanion.shared setRemotePresented:YES];[DMCompanion.shared start];
            [DMCompanion.shared framePreview:YES hold:NO];
            NSMutableDictionary *welcome=[@{@"type":@"welcome",@"session":_sessionID,@"protocol":@1,@"host":displayName(),@"hostID":_hostID} mutableCopy];
            if([_channelKey isEqual:_code]&&_trust.deviceID&&[SDPairingStore validID:packet[@"remember"]]){
                NSDictionary *ticket=[_trust ticketForPhone:packet[@"remember"]];
                if(ticket){[self advertiseTicket:ticket];welcome[@"ticket"]=ticket;}
            }
            [self send:welcome to:peer session:session reliable:YES];[self notify];
        }else{
            _message=@"Pairing code did not match";[self send:@{@"type":@"denied"} to:peer session:session reliable:YES];[_session cancelConnectPeer:peer];_pairedPeer=nil;
            if(++_attempts>=5){[self stop];_message=@"Start sharing again to get a new code";}[self notify];
        }return;
    }
    if(self.clientMode&&[type isEqual:@"challenge"]){
        if(!_connecting||peer!=_attemptPeer||!_channelKey.length)return;NSData *nonce=packet[@"nonce"];
        if(![nonce isKindOfClass:NSData.class]||nonce.length!=32)return;
        NSMutableDictionary *reply=[@{@"type":@"proof",@"proof":proof(_channelKey,nonce)} mutableCopy];
        if(!_resumeRequested&&_trust.deviceID)reply[@"remember"]=_trust.deviceID;
        [self send:reply to:peer session:session reliable:YES];return;
    }
    if(self.clientMode&&[type isEqual:@"welcome"]){
        if(!_connecting||peer!=_attemptPeer||[packet[@"protocol"]intValue]!=1||![packet[@"session"]isKindOfClass:NSString.class])return;
        if(_resumeRequested&&![packet[@"hostID"]isEqual:_chosen]){[_session cancelConnectPeer:peer];return;}
        if(!_resumeRequested&&[packet[@"hostID"]isEqual:_chosen]&&
           [_trust saveHost:_chosen name:_chosenName platform:_peerInfo[_chosen][@"platform"] ticket:packet[@"ticket"]]){
            _savedHosts=_trust.savedHosts;_resumeRequested=YES;_code=nil;
        }
        _workspace=_chosen;_fresh=NO;_actionSequence=0;_lastFrame=CACurrentMediaTime();
        _pairedPeer=peer;_paired=YES;_connecting=NO;_sessionID=packet[@"session"];if([packet[@"host"]isKindOfClass:NSString.class]&&[packet[@"host"]length]<=64)_chosenName=packet[@"host"];_message=@"Connected";_received=_inputSequence=0;_awaitingFrame=NO;[self notify];return;
    }
    if(self.clientMode&&peer==_attemptPeer&&[type isEqual:@"denied"]){_code=nil;_workspace=nil;_message=@"Pairing code did not match";[self notify];return;}
    if(!self.paired||![peer isEqual:_pairedPeer])return;
    if(![packet[@"session"]isEqual:_sessionID])return;
    if([_role isEqual:@"host"])_lastPhonePacket=CACurrentMediaTime();
    if(timingEnabled()&&[packet[@"phone"]isKindOfClass:NSNumber.class]){
        if([_role isEqual:@"host"]&&[type isEqual:@"testClock"]){
            [self send:@{@"type":@"testClockReply",@"phone":packet[@"phone"],@"host":@(CACurrentMediaTime())} to:peer session:session reliable:YES];return;
        }
        if(self.clientMode&&[type isEqual:@"testClockReply"]&&[packet[@"host"]isKindOfClass:NSNumber.class]){
            timingRecord("clock",[packet[@"phone"]doubleValue],[packet[@"host"]doubleValue],CACurrentMediaTime());return;
        }
    }
    if([_role isEqual:@"host"]){
        if([type isEqual:@"frame"]){[self sendFrame:peer session:session knownFrame:packet[@"knownFrame"] knownImage:packet[@"knownImage"]];return;}
        if([type isEqual:@"action"]&&_active&&allowedAction(packet[@"name"])&&[packet[@"value"]isKindOfClass:NSNumber.class]){
            NSNumber *serial=packet[@"actionID"];
            if(serial){
                if(![serial isKindOfClass:NSNumber.class]||serial.longLongValue<=0||serial.unsignedLongLongValue<=_actionReceived)return;
                _actionReceived=serial.unsignedLongLongValue;
            }
            ++_actionPackets;[DMCompanion.shared action:packet[@"name"] argument:[packet[@"value"]longLongValue]];return;
        }
        if([type isEqual:@"input"]&&_active){
            uint64_t seq=[packet[@"sequence"]unsignedLongLongValue];NSArray *a=packet[@"axes"];
            if(seq<=_inputReceived||![a isKindOfClass:NSArray.class]||a.count!=4)return;
            for(id value in a)if(![value isKindOfClass:NSNumber.class]||[value longLongValue]<-32767||[value longLongValue]>32767)return;
            NSNumber *route=packet[@"rumbleRoute"];
            [self setPhoneRumbleRoute:([route isKindOfClass:NSNumber.class] && route.unsignedLongLongValue<=UINT32_MAX) ? route.unsignedIntValue : 0];
            ++_inputPackets;_inputReceived=seq;dm_input_remote_set([packet[@"buttons"]unsignedLongLongValue]&0xffff,[a[0]intValue],[a[1]intValue],[a[2]intValue],[a[3]intValue]);return;
        }
        if([type isEqual:@"image"]){
            NSString *key=packet[@"key"];
            if(![key isKindOfClass:NSString.class]||![key hasPrefix:@"module:stardew/"]||key.length>4096)return;
            if(([_activeImageSession isEqual:_sessionID] && [_activeImageKey isEqual:key]) || [_hostImageKeys containsObject:key])return;
            if(_hostImageKeys.count>=96){
                [self send:@{@"type":@"image",@"key":key} to:peer session:session reliable:YES];
                return;
            }
            [_hostImageKeys addObject:key];
            [self sendNextImage];
            return;
        }
    }else if([type isEqual:@"rumble"]){
#if TARGET_OS_IPHONE
        NSNumber *sequence=packet[@"sequence"], *route=packet[@"route"], *levels=packet[@"levels"];
        if (!_active || ![sequence isKindOfClass:NSNumber.class] || sequence.longLongValue<=0 || sequence.unsignedLongLongValue<=_rumbleReceived ||
            ![levels isKindOfClass:NSNumber.class] || levels.unsignedLongLongValue>UINT16_MAX ||
            ![route isKindOfClass:NSNumber.class] || !route.unsignedLongLongValue || route.unsignedLongLongValue!=starduo_local_rumble_route()) return;
        _rumbleReceived=sequence.unsignedLongLongValue;
        _lastRumbleReceive=levels.unsignedShortValue ? CACurrentMediaTime() : 0;
        starduo_local_rumble_play(levels.unsignedShortValue);
#endif
        return;
    }else if([type isEqual:@"busy"]){_awaitingFrame=NO;return;
    }else if([type isEqual:@"state"]){
        _awaitingFrame=NO;uint64_t sequence=[packet[@"sequence"]unsignedLongLongValue];
        if(sequence<=_received||![packet[@"session"]isEqual:_sessionID]||![packet[@"snapshot"]isKindOfClass:NSDictionary.class])return;
        NSDictionary *state=packet[@"snapshot"];if(state.count>20000)return;
        ++_statePackets;_received=sequence;_lastFrame=CACurrentMediaTime();
        // A reconnect can get a frame before the game has processed the
        // presentation change. Keep the page and dialogue from the last
        // visible snapshot until the new presentation has been published.
        NSNumber *presented=state[@"stardew.host.remotePresented"];
        if(!_active||([presented isKindOfClass:NSNumber.class]&&!presented.boolValue))return;
        CGImageRef image=fromPNG(packet[@"png"]);int64_t revision=[packet[@"revision"]longLongValue];
        BOOL padChanged=[_snapshot[@"stardew.host.controller"] boolValue]!=[state[@"stardew.host.controller"] boolValue];
        int64_t imageRevision=[state[@"present.previewImageRevision"]longLongValue]?:revision;
        @synchronized(self){
            if(image){if(_frame)CGImageRelease(_frame);_frame=image;_frameRevision=revision;_frameImageRevision=imageRevision;}
            else if(_frame && _frameImageRevision==imageRevision){_frameRevision=revision;}
            _snapshot=state;
        }
        if(!_fresh||padChanged){_fresh=YES;[self notify];}return;
    }else if([type isEqual:@"image"]){
        NSString *key=packet[@"key"];if(![key isKindOfClass:NSString.class])return;NSArray *callbacks=[_imageRequests[key]copy];if(!callbacks)return;[_imageRequests removeObjectForKey:key];
        CGImageRef image=fromPNG(packet[@"png"]);NSMutableData *pixels=nil;NSUInteger w=0,h=0;
        if(image){w=CGImageGetWidth(image);h=CGImageGetHeight(image);pixels=[NSMutableData dataWithLength:w*h*4];CGColorSpaceRef rgb=CGColorSpaceCreateDeviceRGB();CGContextRef ctx=CGBitmapContextCreate(pixels.mutableBytes,w,h,8,w*4,rgb,kCGImageAlphaPremultipliedLast);CGColorSpaceRelease(rgb);if(ctx){CGContextDrawImage(ctx,CGRectMake(0,0,w,h),image);CGContextRelease(ctx);}else pixels=nil;CGImageRelease(image);}
        if(pixels){++_imagePackets;[_images setObject:@{@"data":pixels,@"w":@(w),@"h":@(h)} forKey:key cost:pixels.length];}
        for(void(^callback)(NSData *,NSUInteger,NSUInteger) in callbacks)callback(pixels,w,h);
    }
}
- (void)advertiser:(SDLanAdvertiser *)advertiser didReceiveInvitationFromPeer:(SDLanPeer *)peer withContext:(NSData *)context invitationHandler:(void (^)(BOOL,SDLanSession *))reply {
    dispatch_async(dispatch_get_main_queue(),^{
        [self releaseSilentPhone];
        if((advertiser!=self->_advertiser&&![self->_trustedListeners.allValues containsObject:advertiser])||!self->_active||self.paired||self->_pairedPeer||[decode(context)[@"protocol"]intValue]!=1){reply(NO,nil);return;}
        self->_channelKey=advertiser.pairingCode;
        self->_pairedPeer=peer;reply(YES,self->_session);
        SDLanSession *session=self->_session;
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW,10*NSEC_PER_SEC),dispatch_get_main_queue(),^{
            if(session==self->_session&&!self.paired&&[peer isEqual:self->_pairedPeer]){[session cancelConnectPeer:peer];self->_pairedPeer=nil;self->_nonce=nil;}
        });
    });
}
- (void)advertiser:(SDLanAdvertiser *)advertiser didNotStartAdvertisingPeer:(NSError *)error {dispatch_async(dispatch_get_main_queue(),^{if(advertiser==self->_advertiser){self->_message=@"Local network unavailable. Check permission and Wi-Fi";[self notify];}});}
- (void)browser:(SDLanBrowser *)browser foundPeer:(SDLanPeer *)peer withDiscoveryInfo:(NSDictionary<NSString *,NSString *> *)info {
    dispatch_async(dispatch_get_main_queue(),^{
#if TARGET_OS_IPHONE
        if(browser==self->_promptBrowser){
            if([info[@"protocol"] isEqual:@"display-1"]&&[info[@"target"] isEqual:self->_hostID])[self showPairingDisplay];
            return;
        }
#endif
        if(browser!=self->_browser||![SDPairingStore validID:info[@"id"]])return;
        if([info[@"protocol"]isEqual:@"trusted-1"])self->_trustedPeers[info[@"id"]]=peer;
        else if([info[@"protocol"]isEqual:@"1"]){self->_peers[info[@"id"]]=peer;self->_peerInfo[info[@"id"]]=info;}
        [self notify];
    });
}
- (void)browser:(SDLanBrowser *)browser lostPeer:(SDLanPeer *)peer {
    dispatch_async(dispatch_get_main_queue(),^{
        if(browser!=self->_browser)return;
        for(NSString *key in [self->_peers allKeysForObject:peer]){[self->_peers removeObjectForKey:key];[self->_peerInfo removeObjectForKey:key];}
        [self->_trustedPeers removeObjectsForKeys:[self->_trustedPeers allKeysForObject:peer]];
        [self notify];
    });
}
- (void)browser:(SDLanBrowser *)browser didNotStartBrowsingForPeers:(NSError *)error {dispatch_async(dispatch_get_main_queue(),^{if(browser==self->_browser){self->_message=@"Local network unavailable. Check permission and Wi-Fi";[self notify];}});}
- (void)session:(SDLanSession *)session peer:(SDLanPeer *)peer didChangeState:(SDLanState)state {
    if(session!=_session)return;
        if(state==SDLanStateConnected&&[self->_role isEqual:@"host"]&&[peer isEqual:self->_pairedPeer]){
            unsigned char bytes[32];arc4random_buf(bytes,sizeof bytes);self->_nonce=[NSData dataWithBytes:bytes length:sizeof bytes];
            [self send:@{@"type":@"challenge",@"nonce":self->_nonce} to:peer session:session reliable:YES];
        }else if(state==SDLanStateNotConnected&&(peer==_pairedPeer||peer==_attemptPeer)){
            if([self->_role isEqual:@"host"]&&!self.paired&&[self->_channelKey isEqual:self->_code]&&++self->_attempts>=5){[self stop];self->_message=@"Start sharing again to get a new code";[self notify];return;}
            [self lostConnection];
        }
}
- (void)session:(SDLanSession *)session didReceiveData:(NSData *)data fromPeer:(SDLanPeer *)peer {[self receive:decode(data) peer:peer session:session];}
- (void)session:(SDLanSession *)session didReceiveStream:(NSInputStream *)stream withName:(NSString *)name fromPeer:(SDLanPeer *)peer {[stream close];}
- (void)session:(SDLanSession *)session didStartReceivingResourceWithName:(NSString *)name fromPeer:(SDLanPeer *)peer withProgress:(NSProgress *)progress {[progress cancel];}
- (void)session:(SDLanSession *)session didFinishReceivingResourceWithName:(NSString *)name fromPeer:(SDLanPeer *)peer atURL:(NSURL *)url withError:(NSError *)error {}
@end
extern "C" void starduo_remote_test_start(void){
    const char *role=getenv("STARDUO_REMOTE_TEST_ROLE");
    if(role&&!strcmp(role,"host"))[DMCompanionRemote.shared host];
}
extern "C" void starduo_begin_companion_client(void){[DMCompanionRemote.shared beginPhoneSession];}

static unsigned motorByte(float level,float trigger,float gain) {
    float value=fmaxf(isfinite(level)?level:0,isfinite(trigger)?trigger:0)*gain;
    return (unsigned)lroundf(fminf(1,fmaxf(0,value))*255);
}
int starduo_controller_can_rumble(int index) {
    if (index!=0) return 0;
#if TARGET_OS_IPHONE
    if (starduo_rumble_gain()<=0) return 0;
    if (starduo_local_rumble_route()) return 1;
#endif
    return remoteRumbleGeneration.load()!=0;
}
int starduo_controller_vibration(int index,float left,float right,float leftTrigger,float rightTrigger) {
    if (index!=0) return 0;
    float gain=1;
    bool local=false;
#if TARGET_OS_IPHONE
    gain=starduo_rumble_gain();
    local=starduo_local_rumble_route()!=0;
#endif
    uint32_t generation=remoteRumbleGeneration.load();
    if (!local && !generation) return 0;
    uint16_t levels=(motorByte(left,leftTrigger,gain)<<8)|motorByte(right,rightTrigger,gain);
#if TARGET_OS_IPHONE
    if (local) starduo_local_rumble_play(levels);
#endif
    if (generation) {
        // A pad connected to the host takes precedence. Stop the old phone
        // route immediately if the handoff happens during a sustained effect.
        uint16_t remote=local ? 0 : levels;
        uint64_t value=((uint64_t)generation<<16)|remote;
        if (lastGameRumble.exchange(value)!=value) {
            void (^deliver)(void)=^{ [DMCompanionRemote.shared gameRumble:remote generation:generation]; };
            if (NSThread.isMainThread) deliver(); else dispatch_async(dispatch_get_main_queue(),deliver);
        }
    }
    return gain>0;
}
extern "C" void starduo_request_pairing_display(NSString *hostID){[DMCompanionRemote.shared requestPairingDisplay:hostID];}
extern "C" void starduo_start_tablet_host(void){
#if TARGET_OS_IPHONE
    if(UIDevice.currentDevice.userInterfaceIdiom==UIUserInterfaceIdiomPad&&[DMCompanionRemote.shared.status[@"role"] isEqual:@"idle"])
        [DMCompanionRemote.shared host];
#endif
}
int dm_companion_remote_input(uint64_t buttons,int32_t lx,int32_t ly,int32_t rx,int32_t ry) {
    if(!remoteClient.load())return 0;
    if(NSThread.isMainThread){[DMCompanionRemote.shared input:buttons lx:lx ly:ly rx:rx ry:ry];return 1;}
    dispatch_async(dispatch_get_main_queue(),^{[DMCompanionRemote.shared input:buttons lx:lx ly:ly rx:rx ry:ry];});return 1;
}
