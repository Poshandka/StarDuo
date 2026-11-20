#import "LanTransport.h"
#import <Security/SecProtocolOptions.h>
#import <Security/CipherSuite.h>
#import <CommonCrypto/CommonDigest.h>
#import <arpa/inet.h>

// TLS authenticates the session code before any game command or image is read.
// Framing is bounded independently of the application's property-list decoder.
static nw_parameters_t parameters(NSString *code){
    NSData *secret=[[@"StarDuo LAN v1/" stringByAppendingString:code?:@""]dataUsingEncoding:NSUTF8StringEncoding];
    unsigned char digest[CC_SHA256_DIGEST_LENGTH];CC_SHA256(secret.bytes,(CC_LONG)secret.length,digest);
    NSData *key=[NSData dataWithBytes:digest length:sizeof digest];
    nw_parameters_t result=nw_parameters_create_secure_tcp(^(nw_protocol_options_t tls){
        sec_protocol_options_t options=nw_tls_copy_sec_protocol_options(tls);
        dispatch_data_t psk=dispatch_data_create(key.bytes,key.length,dispatch_get_main_queue(),^{(void)key;});
        const char *identity="StarDuo LAN v1";
        dispatch_data_t name=dispatch_data_create(identity,strlen(identity),dispatch_get_main_queue(),DISPATCH_DATA_DESTRUCTOR_DEFAULT);
        sec_protocol_options_add_pre_shared_key(options,psk,name);
        // Apple's external-PSK API caps this configuration at TLS 1.2.
        // Asking for 1.3 leaves no enabled version and prevents the handshake.
        sec_protocol_options_set_min_tls_protocol_version(options,tls_protocol_version_TLSv12);
        sec_protocol_options_set_max_tls_protocol_version(options,tls_protocol_version_TLSv12);
        sec_protocol_options_append_tls_ciphersuite(options,(tls_ciphersuite_t)TLS_PSK_WITH_AES_128_GCM_SHA256);
    },^(nw_protocol_options_t tcp){
        nw_tcp_options_set_no_delay(tcp,true);
    });
    nw_parameters_set_include_peer_to_peer(result,true);
    if(@available(macOS 14.0,iOS 17.0,*))nw_parameters_set_prefer_no_proxy(result,true);
    return result;
}
static NSError *failure(nw_error_t error){return [NSError errorWithDomain:@"StarDuo.LAN" code:error?nw_error_get_error_code(error):-1 userInfo:nil];}
@implementation SDLanPeer
- (instancetype)initWithDisplayName:(NSString *)name{if((self=[super init]))_displayName=[name copy];return self;}
@end
@interface SDLanChannel:NSObject
@property(nonatomic,strong)nw_connection_t connection;
@property(nonatomic,strong)SDLanPeer *peer;
@property(nonatomic,strong)NSMutableData *buffer;
@property(nonatomic)BOOL ready,closed;
@end
@implementation SDLanChannel @end
@interface SDLanSession ()
@property(nonatomic,strong)NSMutableArray<SDLanChannel *> *channels;
@end
@implementation SDLanSession
- (instancetype)initWithPeer:(SDLanPeer *)peer securityIdentity:(NSArray *)identity encryptionPreference:(NSInteger)preference{
    if((self=[super init]))_channels=[NSMutableArray new];return self;
}
- (NSArray *)connectedPeers{NSMutableArray *result=[NSMutableArray new];for(SDLanChannel *channel in self.channels)if(channel.ready&&!channel.closed)[result addObject:channel.peer];return result;}
- (void)closed:(SDLanChannel *)channel{
    if(channel.closed)return;channel.closed=YES;[self.channels removeObject:channel];nw_connection_set_state_changed_handler(channel.connection,NULL);nw_connection_cancel(channel.connection);
    [self.delegate session:self peer:channel.peer didChangeState:SDLanStateNotConnected];
}
- (void)receive:(SDLanChannel *)channel{
    __weak typeof(self) weak=self;
    nw_connection_receive(channel.connection,1,65536,^(dispatch_data_t data,nw_content_context_t context,bool complete,nw_error_t error){
        typeof(self) owner=weak;if(!owner||channel.closed)return;
        if(data)dispatch_data_apply(data,^bool(dispatch_data_t region,size_t offset,const void *bytes,size_t size){[channel.buffer appendBytes:bytes length:size];return true;});
        while(channel.buffer.length>=4){
            uint32_t length;memcpy(&length,channel.buffer.bytes,4);length=ntohl(length);
            if(length==0||length>(12u<<20)){[owner closed:channel];return;}
            if(channel.buffer.length<length+4)break;
            NSData *packet=[channel.buffer subdataWithRange:NSMakeRange(4,length)];
            [channel.buffer replaceBytesInRange:NSMakeRange(0,length+4) withBytes:NULL length:0];
            [owner.delegate session:owner didReceiveData:packet fromPeer:channel.peer];
            if(channel.closed)return;
        }
        if(error||complete){[owner closed:channel];return;}[owner receive:channel];
    });
}
- (void)accept:(nw_connection_t)connection peer:(SDLanPeer *)peer{
    SDLanChannel *channel=[SDLanChannel new];channel.peer=peer;channel.connection=connection;channel.buffer=[NSMutableData new];
    [self.channels addObject:channel];__weak typeof(self) weak=self;
    nw_connection_set_queue(connection,dispatch_get_main_queue());
    nw_connection_set_state_changed_handler(connection,^(nw_connection_state_t state,nw_error_t error){
        typeof(self) owner=weak;if(!owner||channel.closed)return;
        if(getenv("STARDUO_REMOTE_TEST_REPORT"))NSLog(@"[StarDuo LAN] connection state %d error %d",(int)state,error?nw_error_get_error_code(error):0);
        if(state==nw_connection_state_ready){channel.ready=YES;[owner.delegate session:owner peer:peer didChangeState:SDLanStateConnected];[owner receive:channel];}
        else if(state==nw_connection_state_failed||state==nw_connection_state_cancelled||
                (state==nw_connection_state_waiting&&error&&nw_error_get_error_domain(error)==nw_error_domain_tls))
            [owner closed:channel];
    });nw_connection_start(connection);
}
- (void)connect:(SDLanPeer *)peer{if(!peer.endpoint)return;[self accept:nw_connection_create(peer.endpoint,parameters(self.pairingCode)) peer:peer];}
- (BOOL)sendData:(NSData *)data toPeers:(NSArray<SDLanPeer *> *)peers withMode:(SDLanSendMode)mode error:(NSError **)error{
    if(data.length==0||data.length>(12u<<20))return NO;
    for(SDLanPeer *peer in peers){
        SDLanChannel *channel=nil;for(SDLanChannel *value in self.channels)if(value.peer==peer&&value.ready&&!value.closed){channel=value;break;}
        if(!channel)return NO;
        uint32_t length=htonl((uint32_t)data.length);NSMutableData *frame=[NSMutableData dataWithBytes:&length length:4];[frame appendData:data];
        dispatch_data_t bytes=dispatch_data_create(frame.bytes,frame.length,dispatch_get_main_queue(),^{(void)frame;});
        __weak typeof(self) weak=self;nw_connection_send(channel.connection,bytes,NW_CONNECTION_DEFAULT_MESSAGE_CONTEXT,true,^(nw_error_t issue){if(issue)[weak closed:channel];});
    }return YES;
}
- (void)cancelConnectPeer:(SDLanPeer *)peer{for(SDLanChannel *channel in [self.channels copy])if(channel.peer==peer)[self closed:channel];}
- (void)disconnect{for(SDLanChannel *channel in [self.channels copy])[self closed:channel];}
@end
@interface SDLanAdvertiser ()
@property(nonatomic,strong)NSDictionary *info;
@property(nonatomic,strong)nw_listener_t listener;
@end
@implementation SDLanAdvertiser
- (uint16_t)port{return self.listener?nw_listener_get_port(self.listener):0;}
- (instancetype)initWithPeer:(SDLanPeer *)peer discoveryInfo:(NSDictionary *)info serviceType:(NSString *)type{if((self=[super init]))_info=[info copy];return self;}
- (void)startAdvertisingPeer{
    nw_listener_t listener=nw_listener_create(parameters(self.pairingCode));self.listener=listener;
    if(!listener){[self.delegate advertiser:self didNotStartAdvertisingPeer:failure(NULL)];return;}
    nw_advertise_descriptor_t service=nw_advertise_descriptor_create_bonjour_service([self.info[@"id"]UTF8String],"_starduo-lan._tcp","local.");
    // TXT record APIs take NSData values; build the string metadata explicitly.
    NSMutableDictionary *records=[NSMutableDictionary new];for(NSString *key in self.info)records[key]=[self.info[key]dataUsingEncoding:NSUTF8StringEncoding];
    NSData *txt=[NSNetService dataFromTXTRecordDictionary:records];nw_advertise_descriptor_set_txt_record(service,txt.bytes,txt.length);
    nw_listener_set_advertise_descriptor(listener,service);nw_listener_set_queue(listener,dispatch_get_main_queue());__weak typeof(self) weak=self;
    nw_listener_set_state_changed_handler(listener,^(nw_listener_state_t state,nw_error_t error){if(state==nw_listener_state_failed)[weak.delegate advertiser:weak didNotStartAdvertisingPeer:failure(error)];});
    nw_listener_set_new_connection_handler(listener,^(nw_connection_t connection){
        typeof(self) owner=weak;if(!owner.delegate){nw_connection_cancel(connection);return;}
        if(getenv("STARDUO_REMOTE_TEST_REPORT"))NSLog(@"[StarDuo LAN] accepted TCP connection");
        SDLanPeer *peer=[[SDLanPeer alloc]initWithDisplayName:@"iPhone"];
        NSData *context=[NSPropertyListSerialization dataWithPropertyList:@{@"protocol":@1} format:NSPropertyListBinaryFormat_v1_0 options:0 error:nil];
        [owner.delegate advertiser:owner didReceiveInvitationFromPeer:peer withContext:context invitationHandler:^(BOOL accept,SDLanSession *session){if(accept)[session accept:connection peer:peer];else nw_connection_cancel(connection);}];
    });nw_listener_start(listener);
}
- (void)stopAdvertisingPeer{if(self.listener)nw_listener_cancel(self.listener);self.listener=nil;}
@end
@interface SDLanBrowser ()
@property(nonatomic,strong)nw_browser_t browser;
@property(nonatomic,strong)NSMutableDictionary<NSString *,SDLanPeer *> *peers;
@end
@implementation SDLanBrowser
- (instancetype)initWithPeer:(SDLanPeer *)peer serviceType:(NSString *)type{if((self=[super init]))_peers=[NSMutableDictionary new];return self;}
- (void)startBrowsingForPeers{
    nw_parameters_t params=nw_parameters_create();nw_parameters_set_include_peer_to_peer(params,true);
    nw_browse_descriptor_t descriptor=nw_browse_descriptor_create_bonjour_service("_starduo-lan._tcp","local.");
    nw_browse_descriptor_set_include_txt_record(descriptor,true);
    self.browser=nw_browser_create(descriptor,params);
    nw_browser_set_queue(self.browser,dispatch_get_main_queue());__weak typeof(self) weak=self;
    nw_browser_set_state_changed_handler(self.browser,^(nw_browser_state_t state,nw_error_t error){if(state==nw_browser_state_failed)[weak.delegate browser:weak didNotStartBrowsingForPeers:failure(error)];});
    nw_browser_set_browse_results_changed_handler(self.browser,^(nw_browse_result_t old,nw_browse_result_t next,bool complete){
        typeof(self) owner=weak;if(!owner)return;
        if(old&&!next){NSString *key=@(nw_endpoint_get_bonjour_service_name(nw_browse_result_copy_endpoint(old)));SDLanPeer *peer=owner.peers[key];if(peer){[owner.delegate browser:owner lostPeer:peer];[owner.peers removeObjectForKey:key];}return;}
        if(!next)return;nw_endpoint_t endpoint=nw_browse_result_copy_endpoint(next);NSString *key=@(nw_endpoint_get_bonjour_service_name(endpoint));
        nw_txt_record_t record=nw_browse_result_copy_txt_record_object(next);NSMutableDictionary *info=[NSMutableDictionary new];
        if(record)nw_txt_record_apply(record,^bool(const char *name,nw_txt_record_find_key_t found,const uint8_t *bytes,size_t count){if(bytes)info[@(name)]=[[NSString alloc]initWithBytes:bytes length:count encoding:NSUTF8StringEncoding]?:@"";return true;});
        if(![info[@"protocol"]isEqual:@"1"]&&![info[@"protocol"]isEqual:@"trusted-1"]&&![info[@"protocol"]isEqual:@"display-1"])return;
        SDLanPeer *peer=owner.peers[key];if(!peer){peer=[[SDLanPeer alloc]initWithDisplayName:info[@"name"]?:key];owner.peers[key]=peer;}
        peer.endpoint=endpoint;[owner.delegate browser:owner foundPeer:peer withDiscoveryInfo:info];
    });nw_browser_start(self.browser);
}
- (void)stopBrowsingForPeers{if(self.browser)nw_browser_cancel(self.browser);self.browser=nil;[self.peers removeAllObjects];}
- (void)invitePeer:(SDLanPeer *)peer toSession:(SDLanSession *)session withContext:(NSData *)context timeout:(NSTimeInterval)timeout{
    // The owner times the entire attempt, including the application handshake.
    // A timeout for a previous attempt must never cancel a retry to the same peer.
    [session connect:peer];
}
@end
