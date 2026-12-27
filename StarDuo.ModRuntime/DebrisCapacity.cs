namespace StarDuo.ModRuntime;

/// <summary>Optional host proof that the ordinary inventory search can only reject this pickup.</summary>
public static class DebrisCapacity
{
    public static Func<object, string, object?, int, bool>? Reject { get; set; }

    // Older hosts and differential tests can still set (or clear) Reject.
    // A second entry point is valid only for the matching host registration.
    public delegate bool InventorySearch(object owner, string id, object? incoming, int stack, out int firstSlot);
    private static Func<object, string, object?, int, bool>? registeredReject;
    private static InventorySearch? registeredSearch;
    public static void BindInventory(Func<object, string, object?, int, bool> reject, InventorySearch search)
    {
        registeredReject = reject;
        registeredSearch = search;
        Reject = reject;
    }

    public static Func<object, object, bool>? ExcludeCollector { get; set; }

    public static Func<object, object, object?>? SingleFarmer { get; set; }

    // Process-only diagnostics. No launcher preference, save state or Mod patch flags are changed.
    [Flags]
    private enum Bypass { None=0, Capacity=1, Collector=2, Bounds=4, Position=8, Resting=16, Tile=32, Overlay=64, Bag=128, Centre=256, Count=512, Preview=1024, Scan=2048, Bounce=4096 }
    private static readonly Bypass disabled = ReadDisabled();
    private static Bypass ReadDisabled()
    {
        Bypass result = Bypass.None;
        foreach (string option in (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(','))
            result |= option.Trim().ToLowerInvariant() switch
            {
                "capacity" => Bypass.Capacity, "collector" => Bypass.Collector, "bounds" => Bypass.Bounds,
                "position" => Bypass.Position, "resting" => Bypass.Resting, "tile" => Bypass.Tile,
                "overlay" => Bypass.Overlay, "bag" => Bypass.Bag, "centre" => Bypass.Centre,
                "count" => Bypass.Count, "preview" => Bypass.Preview, "scan" => Bypass.Scan,
                "bounce" => Bypass.Bounce, _ => Bypass.None
            };
        return result;
    }
    public static Predicate<object>? BounceAllowed { get; set; }
    private static int bounceRequests, bounceMerged;
    public static bool PlayBounce(object location)
    {
        bool play = (disabled & Bypass.Bounce) != 0 || ManagedDetours.BounceAudioPatched ||
            BounceAllowed?.Invoke(location) != false;
        if (Recording) { bounceRequests++; if (!play) bounceMerged++; }
        return play;
    }

    public static bool LocalPresenceEnabled => (disabled & Bypass.Collector) == 0 && !ManagedDetours.PresencePatched;
    internal static bool PreviewAllowed => (disabled & Bypass.Preview) == 0;
    internal static int PreviewHits, PreviewRolls;
    public static bool ReuseSlotEvidence => (disabled & Bypass.Bag) == 0;
    private static int scanStarts, skippedSlots;
    private static int slotReuse, slotLookup, centres, centreHits;
    public delegate bool CentreReader(object debris, out float x, out float y);
    public static CentreReader? ReadCentre { get; set; }
    public static Func<object, object, float, float, object?>? SingleFarmerAt { get; set; }
    private static bool CentreHooks => ManagedDetours.DebrisPositionPatched || ManagedDetours.CentrePatched;

    public static bool TryCentre(object debris, out float x, out float y)
    {
        x = y = 0;
        bool hit = (disabled & (Bypass.Centre | Bypass.Position)) == 0 && !CentreHooks &&
            ReadCentre is { } read && read(debris, out x, out y) && !CentreHooks;
        if (Recording) { centres++; if (hit) centreHits++; }
        return hit;
    }

    public static bool SingleCountEnabled => (disabled & Bypass.Count) == 0 && !CentreHooks;
    private static bool SelectorHooks => CentreHooks || ManagedDetours.PresencePatched ||
        (ManagedDetours.InventoryCapacityPatched && !ManagedDetours.AuditedCapacity) ||
        (ManagedDetours.DebrisTargetPatched && !ManagedDetours.AuditedTrashOnly);

    public static object? GetSingleFarmerAt(object debris, object location, float x, float y)
    {
        bool patched = SelectorHooks;
        var who = patched || (disabled & (Bypass.Collector | Bypass.Position)) != 0
            ? null : SingleFarmerAt?.Invoke(debris, location, x, y);
        if (who != null && (patched = SelectorHooks)) who = null;
        if (Recording) { selectors++; if (who != null) singles++; if (patched) selectorPatched++; }
        return who;
    }

    public static void ObserveSlot(bool hit)
    {
        if (!Recording) return;
        if (hit) slotReuse++;
        else slotLookup++;
    }
    internal static bool PositionEnabled => (disabled & Bypass.Position) == 0;

    // These stock update paths and the recorder window boundary run on the game thread.
    public static bool Recording { get; set; }
    private static int capacity, denied, selectors, singles, coordinates, bounds, capacityPatched, selectorPatched, boundsPatched;
    private static int restingChecks, restingHits;
    public delegate bool RestingTileReader(object debris, object chunk, object location, out int x, out int y, bool inspect, out bool clear);
    public static RestingTileReader? RestingTile { get; set; }

    public static bool TryGetRestingTile(object debris, object chunk, object location, out int x, out int y, bool dirty, out bool clear)
    {
        x = y = 0;
        clear = false;
        bool reused = false;
        if (ManagedDetours.DebrisPositionPatched || ManagedDetours.DebrisMotionPatched) SkipNative(Skip.RestingPatched);
        else if ((disabled & Bypass.Resting) != 0) SkipNative(Skip.RestingDisabled);
        else if (RestingTile is not { } read) SkipNative(Skip.RestingUnavailable);
        else reused = read(debris, chunk, location, out x, out y,
            !dirty && !ManagedDetours.DebrisTilePatched && (disabled & Bypass.Tile) == 0, out clear);
        if (Recording)
        {
            restingChecks++;
            if (reused) restingHits++;
            if (clear) clearHits++;
        }
        return reused;
    }

    // Visible Artifact Spots only uses the description for ore filters. A
    // separately verified caller checks all six live settings before this gate.
    public static Predicate<object>? IsPlainMineStone { get; set; }
    private static int unusedDescriptions;
    public static bool SkipUnusedOreDescription(object value)
    {
        if ((disabled & Bypass.Overlay) != 0 || ManagedDetours.OreTextPatched ||
            IsPlainMineStone?.Invoke(value) != true || ManagedDetours.OreTextPatched) return false;
        if (Recording) unusedDescriptions++;
        return true;
    }

    private static int clearHits;

    public enum Skip { CapacityContext, CapacityRule, PartialOrCustomBag, CompatibleStack, SelectorMapOrDensity,
        SelectorDropOrOwner, SelectorPlayer, SelectorChunks, SelectorFarmers, BoundsMapOrDensity, BoundsChunkOrNetwork,
        RestingPatched, RestingDisabled, RestingUnavailable, RestingBounce, RestingMap, RestingNetwork,
        RestingSpecial, RestingMotion, RestingCoordinates, BounceContext, BounceBank }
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
        var window = new { disabledPaths=disabled.ToString(), nativeReasons,
            bounceRequests, bounceMerged, bouncePatched=ManagedDetours.BounceAudioPatched,
            localPresenceEnabled=LocalPresenceEnabled, presencePatched=ManagedDetours.PresencePatched,
            tilePatched=ManagedDetours.DebrisTilePatched, prefixHits, prefixMisses,
            selectorAudited = ManagedDetours.AuditedTrashOnly, selectorBlocker = ManagedDetours.SelectorBlocker,
            centres, centreHits, centrePatched = ManagedDetours.CentrePatched,
            previewRolls = PreviewRolls, previewHits = PreviewHits, previewModified = GeodePreviewBridge.Modified,
            scanStarts, skippedSlots, slotReuse, slotLookup, unusedDescriptions, clearHits, restingChecks, restingHits, motionPatch = ManagedDetours.MotionPatch,
            capacity, denied, selectors, singles, coordinates, bounds, capacityPatched, selectorPatched, boundsPatched,
            capacityAudited = ManagedDetours.AuditedCapacity, capacityBlocker = ManagedDetours.CapacityBlocker,
            capacityPatch = ManagedDetours.CapacityPatch, selectorPatch = ManagedDetours.SelectorPatch, boundsPatch = ManagedDetours.BoundsPatch };
        PreviewHits = PreviewRolls = 0;
        capacity = denied = selectors = singles = coordinates = bounds = capacityPatched = selectorPatched = boundsPatched = 0;
        bounceRequests = bounceMerged = 0;
        prefixHits = prefixMisses = 0;
        scanStarts = skippedSlots = 0;
        centres = centreHits = slotReuse = slotLookup = 0;
        unusedDescriptions = clearHits = restingChecks = restingHits = 0;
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

    public static bool RestrictedCapacity => ManagedDetours.InventoryCapacityPatched;

    // SpaceCore 1.28.4 uses a culture-sensitive prefix comparison for every
    // drop. Memoize just that string predicate, never the currency lookup,
    // capacity, slot, or Stack. Entries are bounded per thread and keyed by
    // both the exact string and the current culture. Preserve null behavior.
    [ThreadStatic] private static int prefixHits, prefixMisses;
    [ThreadStatic] private static PrefixResult[]? objectPrefixes;
    private readonly record struct PrefixResult(System.Globalization.CultureInfo Culture, string Id, bool Result);

    public static bool HasObjectPrefix(string id, string prefix)
    {
        if (id.Length is < 4 or > 32 || id[0] != '(' || prefix != "(O)")
            return id.StartsWith(prefix);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (culture.GetType() != typeof(System.Globalization.CultureInfo)) return id.StartsWith(prefix);
        var cache = objectPrefixes ??= new PrefixResult[16];
        ref var entry = ref cache[id[^1] & 15];
        if (ReferenceEquals(entry.Culture, culture) && entry.Id == id)
        {
            if (Recording) prefixHits++;
            return entry.Result;
        }
        if (Recording) prefixMisses++;
        bool result = id.StartsWith(prefix);
        entry = new PrefixResult(culture, id, result);
        return result;
    }

    public static bool KnownFull(object farmer, string qualifiedId, object? item, int stack)
        => KnownFullFrom(farmer, qualifiedId, item, stack, out _);

    // The start index lives only on this call's stack. No result survives a
    // nested capacity query, a failed proof or a change in the patch chain.
    [System.Diagnostics.CodeAnalysis.DynamicDependency(nameof(SkipUnusedOreDescription))]
    [System.Diagnostics.CodeAnalysis.DynamicDependency(nameof(HasObjectPrefix))]
    public static bool KnownFullFrom(object farmer, string qualifiedId, object? item, int stack, out int firstSlot)
    {
        firstSlot = 0;
        bool patched = RestrictedCapacity && !ManagedDetours.AuditedCapacity;
        bool result = false;
        if (!patched && (disabled & Bypass.Capacity) == 0 && Reject is { } reject)
        {
            if ((disabled & Bypass.Scan) == 0 && ReferenceEquals(reject, registeredReject) && registeredSearch is { } search)
                result = search(farmer, qualifiedId, item, stack, out firstSlot);
            else
                result = reject(farmer, qualifiedId, item, stack);
            if (RestrictedCapacity && !ManagedDetours.AuditedCapacity)
            {
                patched = true;
                result = false;
                firstSlot = 0;
            }
            if (firstSlot != 0 && (result || (uint)firstSlot >= 64 || !RestrictedCapacity ||
                    !ReferenceEquals(reject, Reject)))
                firstSlot = 0;
        }
        if (Recording)
        {
            capacity++;
            if (result) denied++;
            if (patched) capacityPatched++;
            if (firstSlot > 0) { scanStarts++; skippedSlots += firstSlot; }
        }
        return result;
    }
}
