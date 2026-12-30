using System;
using xTile.ObjectModel;
using xTile.Tiles;

namespace StardewModdingAPI.Framework.Content;

// This is only safe on the private result of AssetDataForMap.CreateTile,
// before replacing the destination cell. Older or custom readers keep CopyFrom.
public static class HostedTileProperties
{
    private static readonly Func<Component, Component, bool>? CopyUnopened =
        OperatingSystem.IsIOS() && Environment.GetEnvironmentVariable("STARDUO_EAGER_MAP_COPY") != "1"
            ? typeof(Component).GetMethod("__StarDuo_CopyUnopened", [typeof(Component)])
                ?.CreateDelegate<Func<Component, Component, bool>>()
            : null;

    // The compatibility scanner inspects the stock xTile image on disk.
    // Keep the optional reader off the Mod's reference list. Only this bridge
    // in SMAPI can bind to the actual verified in-process map reader.
    private static readonly Func<Component, bool>? IsUnopened =
        typeof(Component).GetMethod("__StarDuo_Unopened", Type.EmptyTypes)?.CreateDelegate<Func<Component, bool>>();
    internal static System.Reflection.MethodInfo? ReadProbe => IsUnopened == null ? null :
        typeof(HostedTileProperties).GetMethod(nameof(UnopenedTile));

    public static bool UnopenedTile(Component tile) => IsUnopened?.Invoke(tile) == true;

    internal static void Copy(Tile? target, Tile source)
    {
        if (target == null) return;
        if (CopyUnopened != null && source.GetType() == target.GetType()
            && (source.GetType() == typeof(StaticTile) || source.GetType() == typeof(AnimatedTile))
            && CopyUnopened(source, target))
            return;

        target.Properties.CopyFrom(source.Properties);
    }
}
