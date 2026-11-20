#import <Foundation/Foundation.h>
#import <Network/Network.h>

@class SDLanSession,SDLanAdvertiser,SDLanBrowser;
typedef NS_ENUM(NSInteger,SDLanState){SDLanStateNotConnected,SDLanStateConnecting,SDLanStateConnected};
typedef NS_ENUM(NSInteger,SDLanSendMode){SDLanSendReliable,SDLanSendUnreliable};
static const NSInteger SDLanEncryptionRequired=2;
@interface SDLanPeer:NSObject
@property(nonatomic,readonly)NSString *displayName;
@property(nonatomic,strong)nw_endpoint_t endpoint;
- (instancetype)initWithDisplayName:(NSString *)name;
@end
@protocol SDLanSessionDelegate<NSObject>
- (void)session:(SDLanSession *)session peer:(SDLanPeer *)peer didChangeState:(SDLanState)state;
- (void)session:(SDLanSession *)session didReceiveData:(NSData *)data fromPeer:(SDLanPeer *)peer;
@end
@interface SDLanSession:NSObject
@property(nonatomic,weak)id<SDLanSessionDelegate>delegate;
@property(nonatomic,copy)NSString *pairingCode;
@property(nonatomic,readonly)NSArray<SDLanPeer *> *connectedPeers;
- (instancetype)initWithPeer:(SDLanPeer *)peer securityIdentity:(NSArray *)identity encryptionPreference:(NSInteger)preference;
- (BOOL)sendData:(NSData *)data toPeers:(NSArray<SDLanPeer *> *)peers withMode:(SDLanSendMode)mode error:(NSError **)error;
- (void)cancelConnectPeer:(SDLanPeer *)peer;
- (void)disconnect;
- (void)connect:(SDLanPeer *)peer;
- (void)accept:(nw_connection_t)connection peer:(SDLanPeer *)peer;
@end
@protocol SDLanAdvertiserDelegate<NSObject>
- (void)advertiser:(SDLanAdvertiser *)advertiser didNotStartAdvertisingPeer:(NSError *)error;
- (void)advertiser:(SDLanAdvertiser *)advertiser didReceiveInvitationFromPeer:(SDLanPeer *)peer withContext:(NSData *)context invitationHandler:(void(^)(BOOL,SDLanSession *))reply;
@end
@interface SDLanAdvertiser:NSObject
@property(nonatomic,weak)id<SDLanAdvertiserDelegate>delegate;
@property(nonatomic,copy)NSString *pairingCode;
- (uint16_t)port;
- (instancetype)initWithPeer:(SDLanPeer *)peer discoveryInfo:(NSDictionary *)info serviceType:(NSString *)type;
- (void)startAdvertisingPeer;
- (void)stopAdvertisingPeer;
@end
@protocol SDLanBrowserDelegate<NSObject>
- (void)browser:(SDLanBrowser *)browser foundPeer:(SDLanPeer *)peer withDiscoveryInfo:(NSDictionary *)info;
- (void)browser:(SDLanBrowser *)browser lostPeer:(SDLanPeer *)peer;
- (void)browser:(SDLanBrowser *)browser didNotStartBrowsingForPeers:(NSError *)error;
@end
@interface SDLanBrowser:NSObject
@property(nonatomic,weak)id<SDLanBrowserDelegate>delegate;
- (instancetype)initWithPeer:(SDLanPeer *)peer serviceType:(NSString *)type;
- (void)startBrowsingForPeers;
- (void)stopBrowsingForPeers;
- (void)invitePeer:(SDLanPeer *)peer toSession:(SDLanSession *)session withContext:(NSData *)context timeout:(NSTimeInterval)timeout;
@end
