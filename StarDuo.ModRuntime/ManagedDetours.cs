using System.Reflection;

namespace StarDuo.ModRuntime;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
public sealed class OriginalBodyAttribute : Attribute
{
    public OriginalBodyAttribute(string methodName, string slotName)
    {
        MethodName = methodName;
        SlotName = slotName;
    }

    public string MethodName { get; }
    public string SlotName { get; }
}

// Prepared methods dispatch through a typed managed delegate. This replaces only
// native code detouring; Harmony still builds and executes its real replacement.
public static class ManagedDetours
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    // A mod can make an otherwise fixed ore icon depend on its stack. Retain
    // normal icon invalidation for the session once its drawing path is patched.
    private static volatile bool inventoryIconDrawingPatched;
    internal static volatile bool InventoryCapacityPatched;
    internal static volatile bool DebrisTargetPatched;
    internal static volatile bool DebrisPositionPatched;
    public static bool InventoryIconDrawingPatched => inventoryIconDrawingPatched;

    public static MethodBase OriginalSource(MethodBase method)
    {
        var mapping = method.GetCustomAttribute<OriginalBodyAttribute>()
            ?? throw new PlatformNotSupportedException($"Method has no prepared managed entry point: {method.DeclaringType?.FullName}.{method.Name}");
        return FindOriginalBody(method, mapping);
    }

    public static MethodBase OriginalSourceForInspection(MethodBase method)
        => !method.IsConstructor && method.GetCustomAttribute<OriginalBodyAttribute>() is { } mapping ? FindOriginalBody(method, mapping) : method;

    private static MethodInfo FindOriginalBody(MethodBase method, OriginalBodyAttribute mapping)
        => method.DeclaringType!.GetMethod(mapping.MethodName, Members)
            ?? throw new MissingMethodException(method.DeclaringType.FullName, mapping.MethodName);

    public static void Install(MethodBase method, MethodBase replacement)
        => InstallCore(method, replacement, null);

    public static void InstallPatched(MethodBase method, MethodBase replacement, object patchInfo)
        => InstallCore(method, replacement, patchInfo);

    private static void InstallCore(MethodBase method, MethodBase replacement, object? patchInfo)
    {
        var mapping = method.GetCustomAttribute<OriginalBodyAttribute>()
            ?? throw new PlatformNotSupportedException($"Method has no prepared managed entry point: {method.DeclaringType?.FullName}.{method.Name}");
        var slot = method.DeclaringType!.GetField(mapping.SlotName, Members)
            ?? throw new MissingFieldException(method.DeclaringType.FullName, mapping.SlotName);
        if (replacement is not MethodInfo target)
            throw new ArgumentException("Replacement must be a managed method.", nameof(replacement));
        Console.WriteLine($"[StarDuo detour] {method.DeclaringType?.FullName}.{method.Name} -> {target.Name}");
        var callback = target.CreateDelegate(slot.FieldType);
        var owner = method.DeclaringType?.FullName;
        if (owner == "StardewValley.Debris" && method.Name == "updateChunks"
            || (owner is "StardewValley.Network.NetPosition" or "StardewValley.Network.NetWorldState"
                    or "StardewValley.Game1" or "xTile.Map") && method.Name is
                ("get_X" or "get_Y" or "Get" or "get_Value" or "get_IsPaused" or "get_HostPaused"
                 or "get_IsMultiplayer" or "get_DisplayWidth" or "get_DisplayHeight")
            || owner?.StartsWith("StardewValley.Network.NetPausableField`", StringComparison.Ordinal) == true
            || owner?.StartsWith("Netcode.AbstractNetEvent1`", StringComparison.Ordinal) == true
            || ((owner is "Netcode.NetVector2" or "xTile.Dimensions.Size"
                    || owner?.StartsWith("Netcode.NetFieldBase`", StringComparison.Ordinal) == true)
                && method.Name is ("Get" or "get_Value" or "get_Width" or "get_Height")))
            DebrisPositionPatched = true;
        if (method.DeclaringType?.FullName is ("StardewValley.Item" or "StardewValley.Object") &&
            method.Name is ("drawInMenu" or "DrawMenuIcons" or "DrawIconBar" or "AdjustMenuDrawForRecipes"))
            inventoryIconDrawingPatched = true;
        if (method.DeclaringType?.Assembly.GetName().Name == "Stardew Valley" && method.Name is
            ("couldInventoryAcceptThisItem" or "isInventoryFull" or "canStackWith" or "maximumStackSize"
             or "get_Stack" or "get_QualifiedItemId" or "get_ItemId" or "get_TypeDefinitionId" or "get_Items"
             or "get_MaxItems" or "get_Item" or "get_Count"))
            InventoryCapacityPatched = true;
        if (method.DeclaringType?.Assembly.GetName().Name == "Stardew Valley" && method.Name is
            ("isEssentialItem" or "shouldControlThis" or "findBestPlayer" or "playerInRange" or "GetAppliedMagneticRadius"
             or "get_StandingPixel" or "get_IsTemporary" or "get_IsMultiplayer" or "getAllFarmers" or "updateChunks"
             or "get_chunksMoveTowardPlayer" or "get_itemQuality" or "get_IsLocalPlayer"))
            DebrisTargetPatched = true;
        if (method.Name == "DrawTile" && method.DeclaringType.FullName == "xTile.Display.XnaDisplayDevice"
            && method.DeclaringType.GetField("__StarDuo_SoleTileFilter", Members) is { } recognized)
            recognized.SetValue(null, IsSoleMarkedTileFilter(patchInfo) ? callback : null);
        slot.SetValue(null, callback);
    }

    private static bool IsSoleMarkedTileFilter(object? info)
    {
        if (info is null) return false;
        var type = info.GetType();
        foreach (var name in new[] { "postfixes", "transpilers", "finalizers", "innerprefixes", "innerpostfixes" })
            if (type.GetField(name, Members)?.GetValue(info) is not Array { Length: 0 }) return false;
        if (type.GetField("prefixes", Members)?.GetValue(info) is not Array { Length: 1 } prefixes
            || prefixes.GetValue(0) is not { } patch
            || patch.GetType().GetProperty("PatchMethod", Members)?.GetValue(patch) is not MethodInfo prefix)
            return false;
        return prefix.Name == "Prefix" && prefix.DeclaringType?.FullName == "DynamicShader.Core.Patches.MapTileDrawPatches"
            && prefix.DeclaringType.GetField("__StarDuo_HasTileCandidates", Members)?.IsLiteral == true;
    }
}
