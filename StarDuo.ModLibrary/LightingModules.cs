using System;
using System.IO;
using System.Security.Cryptography;

namespace StarDuo.Compatibility;

// Also compiled into SMAPI's iOS adapter. The manifest version is informational.
internal static class LightingModules
{
    internal static readonly Guid Dynamic = new("6b63dc89-d491-44aa-82d2-1b05d375cb8e");
    internal static readonly Guid Radiance = new("bf64b030-137e-4f1f-8983-e9ccc9ed5359");

    internal static string? Owner(string moduleName) =>
        string.Equals(moduleName,"DynamicShader.dll",StringComparison.OrdinalIgnoreCase) ? "Nook.DynamicShader" :
        string.Equals(moduleName,"SDV-Radiance.dll",StringComparison.OrdinalIgnoreCase) ? "phuicmt.SDVRadiance" : null;

    // Some repackers retain Cecil's original MVID after changing the method
    // bodies. Only the same original input that passed the layout checks is in
    // this pair. Hashing takes place at selection/load, never in Draw.
    internal static bool MatchesImage(string id, Stream original)
    {
        string? expected = id switch
        {
            "Nook.DynamicShader" => "F9C3BDAD7397848CD5480B96FD8A10E240BDEE8CC3625C0C42F8406311A44BDD",
            "phuicmt.SDVRadiance" => "85D28A8F9D5D42B383FB5A26B3C843CB21E993157DB00D1B457968051CF2C019",
            _ => null
        };
        if (expected is null) return false;
        original.Position = 0;
        using var hash = SHA256.Create();
        return Convert.ToHexString(hash.ComputeHash(original)) == expected;
    }

    internal static bool Matches(string id, string moduleName, Guid mvid) => id switch
    {
        "Nook.DynamicShader" => mvid == Dynamic && string.Equals(moduleName, "DynamicShader.dll", StringComparison.OrdinalIgnoreCase),
        "phuicmt.SDVRadiance" => mvid == Radiance && string.Equals(moduleName, "SDV-Radiance.dll", StringComparison.OrdinalIgnoreCase),
        _ => false
    };
}
