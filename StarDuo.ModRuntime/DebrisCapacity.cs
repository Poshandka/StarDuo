namespace StarDuo.ModRuntime;

/// <summary>Optional host proof that the ordinary inventory search can only reject this pickup.</summary>
public static class DebrisCapacity
{
    public static Func<object, string, object?, int, bool>? Reject { get; set; }

    public static Func<object, object, bool>? ExcludeCollector { get; set; }

    // -1 runs the original coordinate accessors, 0 is in bounds, 1 is outside.
    public static Func<object, object, int>? ChunkBounds { get; set; }

    public static int CheckChunkBounds(object chunk, object location)
        => ManagedDetours.DebrisPositionPatched ? -1 : ChunkBounds?.Invoke(chunk, location) ?? -1;

    public static bool HasNoCollector(object debris, object location)
        => !ManagedDetours.InventoryCapacityPatched && !ManagedDetours.DebrisTargetPatched
            && ExcludeCollector?.Invoke(debris, location) == true;

    public static bool KnownFull(object farmer, string qualifiedId, object? item, int stack)
        => !ManagedDetours.InventoryCapacityPatched && Reject?.Invoke(farmer, qualifiedId, item, stack) == true;
}
