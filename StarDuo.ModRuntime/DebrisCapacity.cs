namespace StarDuo.ModRuntime;

/// <summary>Optional host proof that the ordinary inventory search can only reject this pickup.</summary>
public static class DebrisCapacity
{
    public static Func<object, string, object?, int, bool>? Reject { get; set; }

    public static Func<object, object, bool>? ExcludeCollector { get; set; }

    public static Func<object, object, object?>? SingleFarmer { get; set; }

    // Process-only diagnostics. No launcher preference, save state or Mod patch flags are changed.
    [Flags]
    private enum Bypass { None=0, Capacity=1, Collector=2, Bounds=4, Position=8, Resting=16 }
    private static readonly Bypass disabled = ReadDisabled();
    private static Bypass ReadDisabled()
    {
        Bypass result = Bypass.None;
        foreach (string option in (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(','))
            result |= option.Trim().ToLowerInvariant() switch
            {
                "capacity" => Bypass.Capacity, "collector" => Bypass.Collector, "bounds" => Bypass.Bounds,
                "position" => Bypass.Position, "resting" => Bypass.Resting, _ => Bypass.None
            };
        return result;
    }
    internal static bool PositionEnabled => (disabled & Bypass.Position) == 0;

    // These stock update paths and the recorder window boundary run on the game thread.
    public static bool Recording { get; set; }
    private static int capacity, denied, selectors, singles, coordinates, bounds, capacityPatched, selectorPatched, boundsPatched;
    private static int restingChecks, restingHits;
    public delegate bool RestingTileReader(object debris, object chunk, object location, out int x, out int y);
    public static RestingTileReader? RestingTile { get; set; }

    public static bool TryGetRestingTile(object debris, object chunk, object location, out int x, out int y)
    {
        x = y = 0;
        bool reused = false;
        if (ManagedDetours.DebrisPositionPatched || ManagedDetours.DebrisMotionPatched) SkipNative(Skip.RestingPatched);
        else if ((disabled & Bypass.Resting) != 0) SkipNative(Skip.RestingDisabled);
        else if (RestingTile is not { } read) SkipNative(Skip.RestingUnavailable);
        else reused = read(debris, chunk, location, out x, out y);
        if (Recording)
        {
            restingChecks++;
            if (reused) restingHits++;
        }
        return reused;
    }

    public enum Skip { CapacityContext, CapacityRule, PartialOrCustomBag, CompatibleStack, SelectorMapOrDensity,
        SelectorDropOrOwner, SelectorPlayer, SelectorChunks, SelectorFarmers, BoundsMapOrDensity, BoundsChunkOrNetwork,
        RestingPatched, RestingDisabled, RestingUnavailable, RestingBounce, RestingMap, RestingNetwork,
        RestingSpecial, RestingMotion, RestingCoordinates }
    private static readonly int[] skipped = new int[Enum.GetValues<Skip>().Length];
    public static void SkipNative(Skip cause)
    {
        if (Recording) skipped[(int)cause]++;
    }

    public static object TakeWindow()
    {
        var nativeReasons = new Dictionary<string,int>();
        for (int i=0;i<skipped.Length;i++)
            if (skipped[i]>0) nativeReasons[((Skip)i).ToString()]=skipped[i];
        Array.Clear(skipped,0,skipped.Length);
        var window = new { disabledPaths=disabled.ToString(), nativeReasons, restingChecks, restingHits, motionPatch = ManagedDetours.MotionPatch, capacity, denied, selectors, singles, coordinates, bounds, capacityPatched, selectorPatched, boundsPatched,
            capacityPatch = ManagedDetours.CapacityPatch, selectorPatch = ManagedDetours.SelectorPatch, boundsPatch = ManagedDetours.BoundsPatch };
        capacity = denied = selectors = singles = coordinates = bounds = capacityPatched = selectorPatched = boundsPatched = 0;
        restingChecks = restingHits = 0;
        return window;
    }

    public static object? GetSingleFarmer(object debris, object location)
    {
        bool patched = ManagedDetours.InventoryCapacityPatched || ManagedDetours.DebrisTargetPatched || ManagedDetours.DebrisPositionPatched;
        var who = patched || (disabled & Bypass.Collector) != 0 ? null : SingleFarmer?.Invoke(debris, location);
        if (Recording) { selectors++; if (who != null) singles++; if (patched) selectorPatched++; }
        return who;
    }

    // -1 runs the original coordinate accessors, 0 is in bounds, 1 is outside.
    public static Func<object, object, int>? ChunkBounds { get; set; }

    public static int CheckChunkBounds(object chunk, object location)
    {
        bool patched = ManagedDetours.DebrisPositionPatched;
        int result = patched || (disabled & Bypass.Bounds) != 0 ? -1 : ChunkBounds?.Invoke(chunk, location) ?? -1;
        if (Recording) { coordinates++; if (result >= 0) bounds++; if (patched) boundsPatched++; }
        return result;
    }

    public static bool HasNoCollector(object debris, object location)
        => !ManagedDetours.InventoryCapacityPatched && !ManagedDetours.DebrisTargetPatched
            && ExcludeCollector?.Invoke(debris, location) == true;

    public static bool KnownFull(object farmer, string qualifiedId, object? item, int stack)
    {
        bool patched = ManagedDetours.InventoryCapacityPatched;
        bool result = !patched && (disabled & Bypass.Capacity) == 0 && Reject?.Invoke(farmer, qualifiedId, item, stack) == true;
        if (Recording) { capacity++; if (result) denied++; if (patched) capacityPatched++; }
        return result;
    }
}
