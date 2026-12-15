namespace StarDuo.ModRuntime;

// Only the verified Geode Preview overlay calls this bridge. No global
// ItemRegistry detour and no "next call" flag which could leak across re-entry.
public static class GeodePreviewBridge
{
    public delegate bool Reader(object source, out object? icon);
    public static Reader? Read { private get; set; }
    public static Func<string, int, int, bool, object?>? Create { private get; set; }
    internal static volatile bool Modified;
    public static bool Enabled => DebrisCapacity.PreviewAllowed && !Modified && Read != null && Create != null;

    public static void CountReuse()
    {
        if (DebrisCapacity.Recording) DebrisCapacity.PreviewHits++;
    }

    public static bool TryRead(object source, out object? icon)
    {
        icon = null;
        bool handled = Enabled && Read!(source, out icon);
        if (handled && DebrisCapacity.Recording) DebrisCapacity.PreviewRolls++;
        return handled;
    }

    // This method is only referenced by the private copy of the prediction
    // routine. Its fallback must perform a normal item creation exactly once.
    public static object? MakeIcon(string id, int amount, int quality, bool allowNull) =>
        Create!(id, amount, quality, allowNull);
}
