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
    internal static string? CapacityPatch, SelectorPatch, BoundsPatch;
    internal static volatile bool InventoryCapacityPatched;
    internal static volatile bool DebrisTargetPatched;
    internal static volatile bool DebrisMotionPatched;
    internal static string? MotionPatch;
    internal static volatile bool DebrisPositionPatched;
    public static bool PositionReadUnmodified => !DebrisPositionPatched && DebrisCapacity.PositionEnabled;
    private sealed record SpriteHooks(Delegate Chain, Func<bool> Idle);
    private static volatile SpriteHooks? spriteHooks;
    private static volatile bool spriteHooksModified;

    public static bool InactiveSpriteDrawHooks(Delegate chain)
    {
        var hooks = spriteHooks;
        return hooks != null && ReferenceEquals(chain, hooks.Chain) && !spriteHooksModified && hooks.Idle();
    }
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
        if (owner is "SDVRadiance.SpriteDrawRecorder" or "SDVRadiance.LocationDrawHook")
            spriteHooksModified = true;
        if (owner == "Microsoft.Xna.Framework.Graphics.SpriteBatch" && method.Name == "Draw"
            && method.GetParameters() is { Length: 9 } parameters && parameters[6].ParameterType == typeof(float)
            && parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector2")
            spriteHooks = RecognizeSpriteHooks(callback, patchInfo);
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
        {
            BoundsPatch ??= owner+"."+method.Name;
            DebrisPositionPatched = true;
        }
        if (owner == "StardewValley.Network.NetPosition" && method.Name is ("set_X" or "set_Y")
            || owner == "StardewValley.Debris" && method.Name is ("get_chunkFinalYLevel" or "get_item")
            || owner == "Netcode.AbstractNetSerializable" && method.Name == "get_Dirty"
            || owner == "Microsoft.Xna.Framework.Vector2" && method.Name is ("op_Inequality" or ".ctor")
            || (owner is ("Netcode.NetVector2" or "Netcode.NetFloat" or "Netcode.NetBool" or "Netcode.NetInt")
                || owner?.StartsWith("Netcode.NetFieldBase`", StringComparison.Ordinal) == true)
                && method.Name is ("Get" or "Set" or "get_Value" or "canShortcutSet"))
        {
            MotionPatch ??= owner + "." + method.Name;
            DebrisMotionPatched = true;
        }
        if (method.DeclaringType?.FullName is ("StardewValley.Item" or "StardewValley.Object") &&
            method.Name is ("drawInMenu" or "DrawMenuIcons" or "DrawIconBar" or "AdjustMenuDrawForRecipes"))
            inventoryIconDrawingPatched = true;
        if (method.DeclaringType?.Assembly.GetName().Name == "Stardew Valley" && method.Name is
            ("couldInventoryAcceptThisItem" or "isInventoryFull" or "canStackWith" or "maximumStackSize"
             or "get_Stack" or "get_QualifiedItemId" or "get_ItemId" or "get_TypeDefinitionId" or "get_Items"
             or "get_MaxItems" or "get_Item" or "get_Count"))
        {
            CapacityPatch ??= owner+"."+method.Name;
            InventoryCapacityPatched = true;
        }
        if (method.DeclaringType?.Assembly.GetName().Name == "Stardew Valley" && method.Name is
            ("isEssentialItem" or "shouldControlThis" or "findBestPlayer" or "playerInRange" or "GetAppliedMagneticRadius"
             or "get_StandingPixel" or "get_IsTemporary" or "get_IsMultiplayer" or "getAllFarmers" or "updateChunks"
             or "get_chunksMoveTowardPlayer" or "get_itemQuality" or "get_IsLocalPlayer" or "approximatePosition"
             or "get_Position" or "get_UniqueMultiplayerID" or "get_Chunks" or "get_IsMasterGame" or "canBeTrashed"))
        {
            SelectorPatch ??= owner+"."+method.Name;
            DebrisTargetPatched = true;
        }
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

    private static SpriteHooks? RecognizeSpriteHooks(Delegate chain, object? info)
    {
        if (info == null || spriteHooksModified) return null;
        Array? Patches(string kind) => info.GetType().GetField(kind, Members)?.GetValue(info) as Array;
        static MethodInfo? Method(object? patch) =>
            patch?.GetType().GetProperty("PatchMethod", Members)?.GetValue(patch) as MethodInfo;
        foreach (var kind in new[] { "postfixes", "transpilers", "innerprefixes", "innerpostfixes" })
            if (Patches(kind) is not { Length: 0 }) return null;
        if (Patches("prefixes") is not { Length: 3 } prefixes || Patches("finalizers") is not { Length: 1 } finals
            || Method(finals.GetValue(0)) is not { Name: "Draw_Finalizer" } final
            || final.DeclaringType?.FullName != "SDVRadiance.SpriteDrawRecorder") return null;
        var module = final.Module;
        var expected = new HashSet<string>(StringComparer.Ordinal) {
            "SDVRadiance.SpriteDrawRecorder.DrawFloatScale_Prefix",
            "SDVRadiance.LocationDrawHook.SpriteBatchDraw_Prefix",
            "SDVRadiance.LocationDrawHook.SpriteBatchDrawAsAsked_Prefix"
        };
        foreach (var patch in prefixes)
            if (Method(patch) is not { } prefix || prefix.Module != module
                || !expected.Remove(prefix.DeclaringType?.FullName + "." + prefix.Name)) return null;
        // The checked loader emits this predicate only for the pinned DLL. A new
        // chain (including a foreign prefix) has a distinct delegate identity.
        var idle = module.GetType("SDVRadiance.LocationDrawHook")?.GetMethod("__StarDuo_FloatDrawIdle", Members);
        return idle is { IsStatic: true, ReturnType: { } result } && result == typeof(bool) && idle.GetParameters().Length == 0
            ? new SpriteHooks(chain, idle.CreateDelegate<Func<bool>>()) : null;
    }
}
