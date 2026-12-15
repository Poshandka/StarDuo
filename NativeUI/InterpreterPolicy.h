#pragma once
#import <Foundation/Foundation.h>

// Mono selects its interpreter mode before managed Main. Only inspect the saved
// selection here. Loading, compatibility checks and recovery stay in the host.
static BOOL starduo_radiance_selected(NSString *root) {
    NSFileManager *files = NSFileManager.defaultManager;
    if (!root.length ||
        [files fileExistsAtPath:[root stringByAppendingPathComponent:@"ModDiagnostics/pending.json"]] ||
        [files fileExistsAtPath:[root stringByAppendingPathComponent:@"ModDiagnostics/recovery-request.json"]])
        return NO;
    NSString *path = [root stringByAppendingPathComponent:@"ModLibrary/catalog.json"];
    NSDictionary *stat = [files attributesOfItemAtPath:path error:NULL];
    if (![stat.fileType isEqualToString:NSFileTypeRegular] || stat.fileSize > 4 * 1024 * 1024) return NO;
    NSData *data = [NSData dataWithContentsOfFile:path options:NSDataReadingMappedIfSafe error:NULL];
    if (!data.length) return NO;
    id rows = [NSJSONSerialization JSONObjectWithData:data options:0 error:NULL];
    if (![rows isKindOfClass:NSArray.class]) return NO;
    for (id row in rows) {
        if (![row isKindOfClass:NSDictionary.class]) continue;
        NSString *uid = row[@"UniqueID"];
        if ([uid isKindOfClass:NSString.class] && [uid caseInsensitiveCompare:@"phuicmt.SDVRadiance"] == NSOrderedSame
            && [@YES isEqual:row[@"Enabled"]] && (!row[@"PendingDelete"] || [@NO isEqual:row[@"PendingDelete"]]))
            return YES;
    }
    return NO;
}

static BOOL starduo_first_use(NSString *setting, BOOL loadMods, NSDictionary *env, NSString *home) {
    if (env[@"MONO_INTERPRETER_OPTIONS"] != nil) return NO;
    if ([setting isEqualToString:@"1"]) return YES;
    if (setting && ![setting isEqualToString:@"auto"]) return NO;
    NSString *core = env[@"STARDUO_CORE_MODE"];
    if ([core isEqualToString:@"vanilla"] || (!loadMods && ![core isEqualToString:@"smapi"]) ||
        [env[@"STARDUO_RECOVERY_MODE"] isEqualToString:@"1"]) return NO;

    // An isolated run must never inherit the player's daily Mod selection.
    NSString *profile = env[@"STARDUO_ISOLATED_DEVICE_TEST"];
    NSString *relative = @"Documents";
    if (profile.length) {
        if ([profile isEqualToString:@"mods-missing"]) relative = @"Library/Caches/StarDuoModDependencyValidation";
        else if ([profile isEqualToString:@"mods"]) relative = @"Library/Caches/StarDuoModValidation";
        else if ([profile isEqualToString:@"1"] && [env[@"STARDUO_INTEGRATION_TEST"] isEqualToString:@"1"])
            relative = @"Library/Caches/StarDuoDeviceValidation";
        else return NO;
    }
    return starduo_radiance_selected([home stringByAppendingPathComponent:relative]);
}
