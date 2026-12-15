// macOS: clang -fobjc-arc -framework Foundation tests/InterpreterPolicyChecks.m -o <test>
#import "../NativeUI/InterpreterPolicy.h"
#include <assert.h>

int main(void) {
    @autoreleasepool {
        NSString *home = [NSTemporaryDirectory() stringByAppendingPathComponent:NSUUID.UUID.UUIDString];
        NSFileManager *files = NSFileManager.defaultManager;
        NSString *daily = [home stringByAppendingPathComponent:@"Documents"];
        NSString *isolate = [home stringByAppendingPathComponent:@"Library/Caches/StarDuoModDependencyValidation"];
        NSDictionary *qa = @{@"STARDUO_ISOLATED_DEVICE_TEST": @"mods-missing", @"STARDUO_CORE_MODE": @"smapi"};
        void (^write)(NSString *, NSString *, NSString *) = ^(NSString *root, NSString *name, NSString *value) {
            NSString *path = [root stringByAppendingPathComponent:name];
            assert([files createDirectoryAtPath:path.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:NULL]);
            assert([value writeToFile:path atomically:YES encoding:NSUTF8StringEncoding error:NULL]);
        };
        NSString *catalog = @"ModLibrary/catalog.json";
        NSString *on = @"[{\"UniqueID\":\"PHUICMT.SDVRadiance\",\"Enabled\":true,\"PendingDelete\":false}]";
        @try {
            assert(!starduo_first_use(nil, YES, @{}, home));
            assert(starduo_first_use(@"1", NO, @{}, home));
            assert(!starduo_first_use(@"1", YES, @{@"MONO_INTERPRETER_OPTIONS": @""}, home));
            for (NSString *bad in @[@"{", @"{}", @"[null]", @"[{\"UniqueID\":null}]", @"[{\"UniqueID\":\"unrelated\",\"Enabled\":true}]",
                    @"[{\"UniqueID\":\"phuicmt.SDVRadiance\",\"Enabled\":false}]",
                    @"[{\"UniqueID\":\"phuicmt.SDVRadiance\",\"Enabled\":true,\"PendingDelete\":true}]"]) {
                write(daily, catalog, bad);
                assert(!starduo_first_use(nil, YES, @{}, home));
            }
            write(daily, catalog, on);
            assert(starduo_first_use(nil, YES, @{}, home));
            assert(starduo_first_use(@"auto", YES, @{}, home));
            assert(!starduo_first_use(@"0", YES, @{}, home));
            assert(!starduo_first_use(@"auto", NO, @{}, home));
            assert(!starduo_first_use(@"auto", YES, @{@"STARDUO_CORE_MODE": @"vanilla"}, home));
            assert(!starduo_first_use(nil, YES, @{@"STARDUO_RECOVERY_MODE": @"1"}, home));
            assert(!starduo_first_use(nil, YES, qa, home));
            write(isolate, catalog, on);
            assert(starduo_first_use(nil, NO, qa, home));
            write(isolate, @"ModDiagnostics/pending.json", @"{}");
            assert(!starduo_first_use(@"auto", YES, qa, home));
            assert(starduo_first_use(@"auto", YES, @{}, home));
            write(daily, @"ModDiagnostics/recovery-request.json", @"{}");
            assert(!starduo_first_use(@"auto", YES, @{}, home));
            puts("Interpreter profile checks passed.");
        } @finally {
            [files removeItemAtPath:home error:NULL];
        }
    }
}
