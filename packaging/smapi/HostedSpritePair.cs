using System;

namespace StardewModdingAPI.Framework.ModLoading;

// Only reached for two simultaneous exclusive loaders in the audited CP build.
// The pack dedicated to marriage candidates supplies their character sheets.
// Do not change EditImage order or the other pack's remaining NPCs.
internal static class HostedSpritePair
{
    internal static int Choose(string asset, string firstId, string firstVersion,
        string secondId, string secondVersion, int count)
    {
        if (count != 2) return 0;
        const string focused = "CP.Peachyogurt.Sprites", general = "Ppori.AllNPCSprites";
        int order;
        if (firstId == focused && firstVersion == "1.1.0" && secondId == general && secondVersion == "1.0.0")
            order = -1;
        else if (secondId == focused && secondVersion == "1.1.0" && firstId == general && firstVersion == "1.0.0")
            order = 1;
        else return 0;

        // NameWithoutLocale from Content Patcher. Reject new variants even
        // when the packs still advertise the same versions.
        var key = asset.Replace('\\', '/').ToLowerInvariant();
        if (key is "loosesprites/cowphotos" or "loosesprites/cowphotoswinter" or
            "characters/maru_hospital" or "characters/sam_jojamart" or "characters/shane_jojamart")
            return order;
        if (!key.StartsWith("characters/", StringComparison.Ordinal)) return 0;
        var leaf = key["characters/".Length..];
        if (leaf.EndsWith("_beach", StringComparison.Ordinal)) leaf = leaf[..^6];
        else if (leaf.EndsWith("_winter", StringComparison.Ordinal)) leaf = leaf[..^7];
        return leaf is "abigail" or "alex" or "elliott" or "emily" or "haley" or "harvey" or
            "leah" or "maru" or "penny" or "sam" or "sebastian" or "shane" ? order : 0;
    }
}
