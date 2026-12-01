using System.Reflection;
using StarDuo.ModLibrary;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

internal static class ShaderPerspectiveControl
{
    private static PropertyInfo? configProperty, perspectiveProperty;

    // Discover an already-loaded Mod only on a UI action. Config itself can be
    // replaced by the Mod's GMCM reset, so look up the instance when using it.
    internal static void BindLoadedMod()
    {
        if (configProperty is not null) return;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            var config = assembly.GetType("DynamicShader.ModEntry")?.GetProperty("Config",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var field = config?.PropertyType.GetProperty(ShaderPerspective.Field);
            if (field?.PropertyType != typeof(bool) || !field.CanRead || !field.CanWrite) continue;
            configProperty = config;
            perspectiveProperty = field;
            return;
        }
    }

    internal static bool? LiveValue => configProperty?.GetValue(null) is { } config
        ? (bool?)perspectiveProperty!.GetValue(config) : null;

    // Both UI actions run on the host game thread (the main run loop on iOS),
    // as do the Mod's own keyboard toggle and GMCM save.
    internal static bool Set(Library library, ModPackage package, bool enabled)
    {
        BindLoadedMod();
        object? config = configProperty?.GetValue(null);
        bool? previous = config is null ? null : (bool?)perspectiveProperty!.GetValue(config);
        if (previous.HasValue && previous != enabled) perspectiveProperty!.SetValue(config, enabled);
        try { library.SetPerspective(package.Key, enabled); }
        catch
        {
            if (previous.HasValue && previous != enabled) perspectiveProperty!.SetValue(config, previous.Value);
            throw;
        }
        return previous.HasValue;
    }
}
