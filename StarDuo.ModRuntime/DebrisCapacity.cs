namespace StarDuo.ModRuntime;

/// <summary>Optional host proof that the ordinary inventory search can only reject this pickup.</summary>
public static class DebrisCapacity
{
    public static Func<object, string, object?, int, bool>? Reject { get; set; }

    public static Func<object, object, bool>? ExcludeCollector { get; set; }

    public static bool HasNoCollector(object debris, object location)
        => !ManagedDetours.InventoryCapacityPatched && !ManagedDetours.DebrisTargetPatched
            && ExcludeCollector?.Invoke(debris, location) == true;

    public static bool KnownFull(object farmer, string qualifiedId, object? item, int stack)
        => !ManagedDetours.InventoryCapacityPatched && Reject?.Invoke(farmer, qualifiedId, item, stack) == true;
}
