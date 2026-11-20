// SPDX-License-Identifier: GPL-3.0-or-later
#import "PairingStore.h"
#import <TargetConditionals.h>

@implementation SDPairingStore {
    NSURL *_folder;
    NSString *_deviceID;
}
+ (BOOL)validID:(id)value {
    return [value isKindOfClass:NSString.class] && [value length]==36 && [[NSUUID alloc] initWithUUIDString:value]!=nil;
}
+ (BOOL)validTicket:(NSDictionary *)value {
    if(![value isKindOfClass:NSDictionary.class] || ![self validID:value[@"id"]] || ![value[@"key"] isKindOfClass:NSString.class])return NO;
    NSData *bytes=[[NSData alloc] initWithBase64EncodedString:value[@"key"] options:0];
    return bytes.length==32;
}
- (instancetype)init {
    if((self=[super init])){
        NSFileManager *fm=NSFileManager.defaultManager;
        NSURL *base=[fm URLsForDirectory:NSApplicationSupportDirectory inDomains:NSUserDomainMask].firstObject;
#if TARGET_OS_IPHONE
        NSDictionary *flags=NSProcessInfo.processInfo.environment;
        NSString *suite=flags[@"STARDUO_UI_TEST_PAIR_STORE"];
        if([flags[@"STARDUO_REMOTE_UI_TEST"] isEqual:@"1"]&&[SDPairingStore validID:suite]){
            NSURL *cache=[fm URLsForDirectory:NSCachesDirectory inDomains:NSUserDomainMask].firstObject;
            base=[[cache URLByAppendingPathComponent:@"StarDuoPairingTests" isDirectory:YES] URLByAppendingPathComponent:suite isDirectory:YES];
        }
#else
        if(getenv("STARDUO_INTEGRATION_TEST") && getenv("STARDUO_MAC_PROFILE"))
            base=[NSURL fileURLWithPath:[NSString stringWithUTF8String:getenv("STARDUO_MAC_PROFILE")] isDirectory:YES];
#endif
        _folder=[base URLByAppendingPathComponent:@"StarDuo/SecondScreen" isDirectory:YES];
        NSDictionary *permissions=@{NSFilePosixPermissions:@0700};
        if(![fm createDirectoryAtURL:_folder withIntermediateDirectories:YES attributes:permissions error:nil])return self;
        [_folder setResourceValue:@YES forKey:NSURLIsExcludedFromBackupKey error:nil];
        for(NSString *sub in @[@"hosts",@"phones"])
            [fm createDirectoryAtURL:[_folder URLByAppendingPathComponent:sub] withIntermediateDirectories:YES attributes:permissions error:nil];
        NSURL *identity=[_folder URLByAppendingPathComponent:@"identity.plist"];
        _deviceID=[NSDictionary dictionaryWithContentsOfURL:identity][@"id"];
        if(![SDPairingStore validID:_deviceID]){
            NSString *newID=NSUUID.UUID.UUIDString;
            if([self write:@{@"id":newID} url:identity])_deviceID=newID;else _deviceID=nil;
        }
    }
    return self;
}
- (NSString *)deviceID{return _deviceID;}
- (BOOL)write:(NSDictionary *)value url:(NSURL *)url {
    if(!url)return NO;
    NSData *data=[NSPropertyListSerialization dataWithPropertyList:value format:NSPropertyListBinaryFormat_v1_0 options:0 error:nil];
    NSDataWritingOptions options=NSDataWritingAtomic;
#if TARGET_OS_IPHONE
    options|=NSDataWritingFileProtectionCompleteUntilFirstUserAuthentication;
#endif
    if(![data writeToURL:url options:options error:nil])return NO;
    return [NSFileManager.defaultManager setAttributes:@{NSFilePosixPermissions:@0600} ofItemAtPath:url.path error:nil];
}
- (NSURL *)url:(NSString *)kind id:(NSString *)identity {
    if(![SDPairingStore validID:identity])return nil;
    return [[_folder URLByAppendingPathComponent:kind] URLByAppendingPathComponent:[identity stringByAppendingPathExtension:@"plist"]];
}
- (NSDictionary *)records:(NSString *)kind {
    NSMutableDictionary *found=[NSMutableDictionary new];
    NSURL *directory=[_folder URLByAppendingPathComponent:kind];
    for(NSURL *url in [NSFileManager.defaultManager contentsOfDirectoryAtURL:directory includingPropertiesForKeys:nil options:0 error:nil]){
        NSString *identifier=url.lastPathComponent.stringByDeletingPathExtension;
        if(![url.pathExtension isEqual:@"plist"]||![SDPairingStore validID:identifier])continue;
        NSDictionary *value=[NSDictionary dictionaryWithContentsOfURL:url];
        if([SDPairingStore validTicket:value] && (![kind isEqual:@"hosts"]||([value[@"name"] isKindOfClass:NSString.class]&&[value[@"platform"] isKindOfClass:NSString.class])))
            found[identifier]=value;
    }
    return found;
}
- (NSDictionary *)savedHosts{return [self records:@"hosts"];}
- (NSDictionary *)trustedPhones{return [self records:@"phones"];}
- (NSDictionary *)ticketForPhone:(NSString *)phone {
    NSURL *url=[self url:@"phones" id:phone];if(!url)return nil;
    NSDictionary *saved=[NSDictionary dictionaryWithContentsOfURL:url];if([SDPairingStore validTicket:saved])return saved;
    uint8_t bytes[32];arc4random_buf(bytes,sizeof bytes);
    NSDictionary *ticket=@{@"id":NSUUID.UUID.UUIDString,@"key":[[NSData dataWithBytes:bytes length:sizeof bytes] base64EncodedStringWithOptions:0]};
    return [self write:ticket url:url]?ticket:nil;
}
- (BOOL)saveHost:(NSString *)host name:(NSString *)name platform:(NSString *)platform ticket:(NSDictionary *)ticket {
    NSURL *url=[self url:@"hosts" id:host];
    if(!url||![SDPairingStore validTicket:ticket]||name.length>128||platform.length>32)return NO;
    return [self write:@{@"id":ticket[@"id"],@"key":ticket[@"key"],@"name":name?:@"Stardew",@"platform":platform?:@""} url:url];
}
- (BOOL)forgetHost:(NSString *)host {
    NSURL *url=[self url:@"hosts" id:host];return url&&[NSFileManager.defaultManager removeItemAtURL:url error:nil];
}
@end
