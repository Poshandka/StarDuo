#import <Foundation/Foundation.h>

@interface SDPairingStore : NSObject
@property(nonatomic,readonly) NSString *deviceID;
- (NSDictionary<NSString *,NSDictionary *> *)savedHosts;
- (NSDictionary<NSString *,NSDictionary *> *)trustedPhones;
- (NSDictionary *)ticketForPhone:(NSString *)phone;
- (BOOL)saveHost:(NSString *)host name:(NSString *)name platform:(NSString *)platform ticket:(NSDictionary *)ticket;
- (BOOL)forgetHost:(NSString *)host;
+ (BOOL)validID:(id)value;
@end
