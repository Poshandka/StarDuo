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
    internal static string? CapacityBlocker;
    // 0 = stock, 1 = audited chains only, 2 = unknown for the rest of the session.
    private static int capacityPolicy;
    internal static bool AuditedCapacity => Volatile.Read(ref capacityPolicy) == 1;
    internal static volatile bool OreTextPatched;
    internal static volatile bool PresencePatched;
    internal static volatile bool DebrisTargetPatched;
    internal static volatile bool BounceAudioPatched;
    private static int selectorPolicy;
    internal static string? SelectorBlocker;
    internal static bool AuditedTrashOnly => Volatile.Read(ref selectorPolicy) == 1;
    internal static volatile bool CentrePatched;
    internal static volatile bool DebrisTilePatched;
    internal static volatile bool DebrisMotionPatched;
    internal static string? MotionPatch;
    internal static volatile bool DebrisPositionPatched;
    public static bool PositionReadUnmodified => !DebrisPositionPatched && DebrisCapacity.PositionEnabled;
    private sealed record DrawHooks(Delegate Chain, Func<bool>? Idle, Func<bool>? NoOverrides = null,
        Type? PlainTexture = null, Func<object, bool>? DssIdle = null, Delegate? After = null,
        Func<object, bool>? Unmapped = null);
    private sealed record ForwardedDraw(Delegate Scalar, DrawHooks Vector);
    private static volatile DrawHooks? scalarHooks, vectorHooks, tileHooks;
    private static volatile DrawHooks? destinationHooks, shortDestinationHooks;
    private static volatile ForwardedDraw? forwarded;
    private static volatile bool drawHooksModified;
    private static volatile bool depthHooksModified;
    public static bool CanStreamDepth => !depthHooksModified;

    public static bool InactiveTileDrawHooks(Delegate chain)
    {
        var hooks = tileHooks;
        return hooks != null && ReferenceEquals(chain, hooks.Chain) && !drawHooksModified &&
            (hooks.Idle == null || hooks.Idle());
    }

    public static bool InactiveSpriteDrawHooks(Delegate chain, object? texture) =>
        TryPlainSpriteDraw(chain, texture, out var after) && after == null;

    public static bool TryPlainSpriteDraw(Delegate chain, object? texture, out Delegate? after)
    {
        after = null;
        var hooks = scalarHooks;
        if (hooks == null || !ReferenceEquals(chain, hooks.Chain))
        {
            hooks = vectorHooks;
            if (hooks == null || !ReferenceEquals(chain, hooks.Chain))
            {
                hooks = destinationHooks;
                if (hooks == null || !ReferenceEquals(chain, hooks.Chain))
                {
                    hooks = shortDestinationHooks;
                    if (hooks == null || !ReferenceEquals(chain, hooks.Chain)) return false;
                }
            }
        }
        if (!Inactive(hooks, texture)) return false;
        after = hooks.After;
        return true;
    }

    // MonoGame's uniform scale overload immediately passes (scale,scale)
    // to its vector overload. The verified vector predicate includes *all*
    // of the scalar conditions, plus the upscaler and pixel inspector.
    public static bool InactiveForwardedDraw(Delegate chain, Delegate? vector, object? texture)
    {
        var pair = forwarded;
        return pair != null && ReferenceEquals(pair.Scalar, chain) && ReferenceEquals(pair.Vector.Chain, vector)
            && Inactive(pair.Vector, texture);
    }

    private static bool Inactive(DrawHooks hooks, object? texture)
    {
        // The admitted texture is a concrete runtime type. A proxy, a
        // derived texture or any ambiguous match keeps the full Mod chain.
        return !drawHooksModified && (hooks.PlainTexture is null || ReferenceEquals(texture?.GetType(), hooks.PlainTexture))
            && (hooks.Unmapped != null ? hooks.Unmapped(texture!) : hooks.NoOverrides == null || hooks.NoOverrides())
            && (hooks.Idle == null || hooks.Idle())
            && (hooks.DssIdle == null || hooks.DssIdle(texture!));
    }

    private static ForwardedDraw? MatchForwarder(DrawHooks? scalar, DrawHooks? vector)
    {
        if (scalar == null || vector == null || scalar.After != null || vector.After != null ||
            scalar.PlainTexture != vector.PlainTexture ||
            scalar.DssIdle?.Method != vector.DssIdle?.Method ||
            scalar.NoOverrides?.Method != vector.NoOverrides?.Method ||
            scalar.Idle?.Method.DeclaringType != vector.Idle?.Method.DeclaringType)
            return null;
        return new ForwardedDraw(scalar.Chain, vector);
    }

    public static bool InventoryIconDrawingPatched => inventoryIconDrawingPatched;

    public static MethodBase OriginalSource(MethodBase method)
    {
        var mapping = method.GetCustomAttribute<OriginalBodyAttribute>()
            ?? throw new PlatformNotSupportedException($"Method has no prepared managed entry point: {method.DeclaringType?.FullName}.{method.Name}");
        return FindOriginalBody(method, mapping);
    }

    // An older on-device preparation may have only an empty postfix stub.
    // Require the split marker before permitting a transpiler.
    public static bool HasInventoryBody(MethodBase method)
        => method.IsConstructor && method.DeclaringType?.FullName is ("StardewValley.Menus.InventoryPage"
            or "StardewValley.Menus.CraftingPage" or "StardewValley.Menus.MenuWithInventory")
            && method.GetCustomAttribute<OriginalBodyAttribute>()?.MethodName == "__StarDuo_InventoryBody";

    public static MethodBase OriginalSourceForInspection(MethodBase method)
        => !method.IsConstructor && method.GetCustomAttribute<OriginalBodyAttribute>() is { } mapping ? FindOriginalBody(method, mapping) : method;

    // Only MethodCopier's direct call goes here. Keep the original IL for
    // inspection, transpilers, inner patches and reverse patches.
    public static MethodBase ForwardedSource(MethodBase source)
    {
        if (source is not MethodInfo { Name: "__StarDuo_Original_06001d5a", IsStatic: true } original ||
            original.DeclaringType is not { FullName: "StardewValley.Pathfinding.PathFindController" } owner)
            return source;
        var guard = owner.GetMethod("__StarDuo_ScheduleSearch",
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly, null,
            original.GetParameters().Select(p => p.ParameterType).ToArray(), null);
        return guard?.ReturnType == original.ReturnType ? guard : source;
    }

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
        // Keep the original queue for all subsequent searches once a Mod
        // observes or changes any part of its behavior.
        if (owner == "StardewValley.Pathfinding.PriorityQueue")
            ScheduleQueueMetrics.Patched = true;
        if ((owner == "StardewValley.Menus.CollectionsPage" && (method.IsConstructor || method.Name == "draw")) ||
            (owner is "StardewValley.Menus.GameMenu" or "StardewValley.Menus.ClickableTextureComponent" && method.IsConstructor) ||
            (owner == "StardewValley.ItemTypeDefinitions.ObjectDataDefinition" && method.Name == "GetSourceRect") ||
            (owner == "StardewValley.ItemTypeDefinitions.ParsedItemData" &&
                (method.Name is "GetSourceRect" or "LoadTextureIfNeeded" or "TryLoadTexture" ||
                 method.Name == "GetTexture" && !FurnitureOnly(patchInfo))))
            CollectionIcons.Modified = true;
        if (!GeodePreviewBridge.Modified && TouchesPreview(owner, method, patchInfo))
            GeodePreviewBridge.Modified = true;
        if (owner is "DynamicShader.Core.Rendering.DepthOfFieldRenderer" or
            "DynamicShader.Core.Rendering.SpriteLightingRenderer" or "DynamicShader.Core.Rendering.Perspective.SpriteBatcherAccess")
            depthHooksModified = true;
        if (owner is "SDVRadiance.SpriteDrawRecorder" or "SDVRadiance.LocationDrawHook" or "SDVRadiance.SheetUpscaler"
            or "SDVRadiance.MapTileNeighbours" or "DynamicShader.Core.Patches.MapTileDrawPatches"
            or "DynamicShader.Core.Rendering.Perspective.PerspectiveRenderer"
            or "DynamicShader.Core.Rendering.Water.Ocean.OceanShoreTileSuppression"
            or "SpaceCore.Patches.SpriteBatchPatcher" or "PyTKLite.OvSpritebatchNew"
            or "ContentPatcherAnimations.Patches.SpriteBatchPatcher"
            or "DSS.HarmonyPatches" or "DSS.DoubleResRegistry")
            drawHooksModified = true;
        if (owner == "Microsoft.Xna.Framework.Graphics.SpriteBatch" && method.Name == "Draw"
            && method.GetParameters() is { Length: 9 } parameters
            && parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.Texture2D"
            && parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector2")
        {
            if (parameters[6].ParameterType == typeof(float))
                scalarHooks = RecognizeSprites(callback, patchInfo, parameters, false);
            else if (parameters[6].ParameterType == parameters[1].ParameterType)
                vectorHooks = RecognizeSprites(callback, patchInfo, parameters, true);
            forwarded = MatchForwarder(scalarHooks, vectorHooks);
        }
        else if (owner == "Microsoft.Xna.Framework.Graphics.SpriteBatch" && method.Name == "Draw"
            && method.GetParameters() is { Length: 4 or 8 } destination
            && destination[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.Texture2D"
            && destination[1].ParameterType.FullName == "Microsoft.Xna.Framework.Rectangle"
            && Nullable.GetUnderlyingType(destination[2].ParameterType) == destination[1].ParameterType)
        {
            var hooks = RecognizeSprites(callback, patchInfo, destination, false);
            if (destination.Length == 8) destinationHooks = hooks;
            else shortDestinationHooks = hooks;
        }
        // Skipping an unused formatted description must not swallow another
        // Mod's item, localization, or text hook. Stay conservative after removal.
        if ((owner is "StardewValley.Object" or "StardewValley.Item") &&
            method.Name is ("getDescription" or "getDescriptionWidth" or "get_Name" or "get_name" or "get_IsRecipe"
                or "get_Category" or "get_QualifiedItemId" or "needsToBeDonated" or "GetPreservedItemId")
            || owner == "StardewValley.Game1" && method.Name is ("parseText" or "parseTextWithNewLines")
            || owner == "StardewValley.ItemRegistry" && method.Name is ("GetData" or "GetDataOrErrorItem")
            || owner == "Microsoft.Xna.Framework.Graphics.SpriteFont" && method.Name == "MeasureString"
            || owner is "VisibleArtifactSpots.ModConfig" or "VisibleArtifactSpots.ModEntry")
            OreTextPatched = true;
        if ((owner == "StardewValley.Debris" && method.Name == "updateChunks") ||
            (owner == "StardewValley.GameLocation" && method.Name == "playSound") ||
            owner is "SAAT.API.SAATSoundBankWrapper" or "StardewValley.Audio.SoundsHelper" or "StardewValley.Network.NetAudio" or
                "StardewValley.SoundBankWrapper" or "StardewValley.CueWrapper" or
                "Microsoft.Xna.Framework.Audio.Cue" or "Microsoft.Xna.Framework.Audio.SoundBank")
            BounceAudioPatched = true;
        if ((owner is "StardewValley.Debris" && method.Name is ("get_Chunks" or "approximatePosition" or "updateChunks"))
            || owner?.StartsWith("Netcode.NetObjectShrinkList`", StringComparison.Ordinal) == true
            || owner?.StartsWith("Netcode.NetArray`", StringComparison.Ordinal) == true
            || owner?.StartsWith("Netcode.NetRef`", StringComparison.Ordinal) == true
            || owner == "Microsoft.Xna.Framework.Vector2" && method.Name is ("op_Addition" or "op_Division"))
            CentrePatched = true;
        // This gate is independent of inventory patches. The presence query
        // only checks players in the location; it never decides who can pick up.
        if (owner is "StardewValley.Network.FarmerCollection" or "StardewValley.Network.FarmerCollection+Enumerator" ||
            owner == "StardewValley.Game1" && method.Name is "get_player" or "get_IsMultiplayer" ||
            owner == "StardewValley.Character" && method.Name == "get_currentLocation" ||
            owner == "StardewValley.GameLocation" && method.Name is "Equals" or "get_NameOrUniqueName" ||
            owner == "StardewValley.Debris" && method.Name == "updateChunks")
            PresencePatched = true;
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
        if (owner == "StardewValley.GameLocation" && method.Name is ("get_Map" or "updateMap")
            || owner == "StardewValley.Extensions.FrameworkExtensions" && method.Name == "RequireLayer"
            || (owner is "xTile.Map" or "xTile.Layers.Layer" or "xTile.Tiles.TileArray")
                && method.Name is ("GetLayer" or "get_Tiles" or "get_Item" or "get_LayerSize")
            || owner?.StartsWith("Netcode.NetFieldBase`", StringComparison.Ordinal) == true
                && method.Name == "set_Value")
            DebrisTilePatched = true;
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
            // Only in-body negative proofs (whole bag or occupied prefix) may run here.
            // The independent selector gate never decides capacity.
            if (KnownCapacityChain(method, patchInfo))
                Interlocked.CompareExchange(ref capacityPolicy, 1, 0);
            else
            {
                Interlocked.Exchange(ref capacityPolicy, 2);
                CapacityBlocker ??= owner + "." + method.Name;
            }
            InventoryCapacityPatched = true;
        }
        if (method.DeclaringType?.Assembly.GetName().Name == "Stardew Valley" && method.Name is
            ("isEssentialItem" or "shouldControlThis" or "findBestPlayer" or "playerInRange" or "GetAppliedMagneticRadius"
             or "get_StandingPixel" or "get_IsTemporary" or "get_IsMultiplayer" or "getAllFarmers" or "updateChunks"
             or "get_chunksMoveTowardPlayer" or "get_itemQuality" or "get_IsLocalPlayer" or "approximatePosition"
             or "get_Position" or "get_UniqueMultiplayerID" or "get_Chunks" or "get_IsMasterGame" or "canBeTrashed"))
        {
            SelectorPatch ??= owner+"."+method.Name;
            // canBeTrashed still runs in both stock essential-item checks.
            // Any other hook, including a later re-patch, revokes this allowance.
            if (method.Name == "canBeTrashed" && KnownCapacityChain(method, patchInfo))
                Interlocked.CompareExchange(ref selectorPolicy, 1, 0);
            else
            {
                Interlocked.Exchange(ref selectorPolicy, 2);
                SelectorBlocker ??= owner + "." + method.Name;
            }
            DebrisTargetPatched = true;
        }
        if (method.Name == "DrawTile" && owner == "xTile.Display.XnaDisplayDevice")
            tileHooks = RecognizeTiles(callback, patchInfo);
        slot.SetValue(null, callback);
    }

    // An unknown item/factory hook might retain or mutate a display-only
    // object. Stop sharing even after unpatching. Only the exact icon chain
    // and the two read-only SpaceCore spawn tests have been audited.
    // The audited prefix only supplies a stand-in for furniture in the
    // decorator. Other texture patches may depend on construction-time calls.
    private static bool FurnitureOnly(object? info)
    {
        try
        {
            if (info?.GetType().FullName != "HarmonyLib.PatchInfo" ||
                info.GetType().Assembly.GetName().Name != "0Harmony") return false;
            Array? Group(string name) => info.GetType().GetField(name, Members)?.GetValue(info) as Array;
            foreach (string name in new[] { "transpilers", "postfixes", "finalizers", "innerprefixes", "innerpostfixes" })
                if (Group(name) is not { Length: 0 }) return false;
            return Group("prefixes") is { Length: 1 } prefixes &&
                PatchMethod(prefixes.GetValue(0)) is { IsStatic: true, Name: "SpoofTextureIfLazy" } prefix &&
                prefix.DeclaringType?.FullName == "HappyHomeDesigner.Patches.Misc" &&
                prefix.Module.ModuleVersionId == new Guid("9708b56a-29d0-4229-a38a-dee5fd2d66fc");
        }
        catch { return false; }
    }

    private static bool TouchesPreview(string? owner, MethodBase method, object? info)
    {
        string name = method.Name;
        if (owner is "GeodePreview.Patches" or "PrismaticValleyFramework.Patches.ObjectPatcher"
            or "StardewValley.ItemRegistry" or "StardewValley.ItemContextTagManager"
            or "StardewValley.ItemTypeDefinitions.ObjectDataDefinition" ||
            owner == "StardewValley.Utility" && name == "getTreasureFromGeode") return true;
        if (owner is not ("StardewValley.Object" or "StardewValley.Item")) return false;
        if (name is not ("IsTwig" or "IsBreakableStone" or "drawInMenu"))
            return method.IsConstructor || name is "initNetFields" or "get_modData" or "GetContextTags"
                or "set_ItemId" or "get_ItemId" or "get_QualifiedItemId" or "get_Stack" or "set_Stack"
                or "get_Quality" or "get_IsRecipe" or "get_Category" or "get_Name" or "get_name"
                or "IsWeeds" or "ResetParentSheetIndex" or "MarkContextTagsDirty" or "HasContextTag";
        try
        {
            if (owner != "StardewValley.Object" || info?.GetType().FullName != "HarmonyLib.PatchInfo" ||
                info.GetType().Assembly.GetName().Name != "0Harmony") return true;
            Array? Group(string slot) => info.GetType().GetField(slot, Members)?.GetValue(info) as Array;
            foreach (string key in new[]{"prefixes","finalizers","innerprefixes","innerpostfixes"})
                if (Group(key) is not { Length:0 }) return true;
            if (Group("transpilers") is not { Length:<=1 } tr || Group("postfixes") is not { Length:<=1 } post)
                return true;
            static bool Match(Array list, string mvid, string type, string member) =>
                list.Length == 1 && PatchMethod(list.GetValue(0)) is { IsStatic:true } m &&
                m.Module.ModuleVersionId == new Guid(mvid) && m.DeclaringType?.FullName == type && m.Name == member;
            if (name == "drawInMenu")
                return tr.Length > 0 && !Match(tr,"e6093a75-12ae-44bd-9095-9e8bae1d9e60",
                        "PrismaticValleyFramework.Patches.ObjectPatcher","drawInMenu_Transpiler")
                    || post.Length > 0 && !Match(post,"aabd5e84-3803-43f9-880c-da4de2bc519b",
                        "GeodePreview.Patches","Object_DrawInMenu_Postfix");
            return tr.Length != 0 || !Match(post,"12b5fe94-32f9-4c74-a4d2-df56f31965c1",
                name == "IsTwig" ? "SpaceCore.Dungeons.ObjectIsTwigSpawnablePatch"
                    : "SpaceCore.Dungeons.ObjectIsStoneSpawnablePatch", "Postfix");
        }
        catch { return true; }
    }

    // Only these audited binaries preserve the requirement of equal item IDs.
    // The two maximumStackSize postfixes still run on the actual matching stack.
    private static bool KnownCapacityChain(MethodBase target, object? info)
    {
        try
        {
            if (info?.GetType().FullName != "HarmonyLib.PatchInfo" ||
                info.GetType().Assembly.GetName().Name != "0Harmony") return false;
            Array? Group(string name) => info.GetType().GetField(name, Members)?.GetValue(info) as Array;
            foreach (string name in new[] { "transpilers", "finalizers", "innerprefixes", "innerpostfixes" })
                if (Group(name) is not { Length: 0 }) return false;
            if (Group("prefixes") is not { } pre || Group("postfixes") is not { } post) return false;
            static bool Match(object? patch, string module, string type, string name) =>
                PatchMethod(patch) is { IsStatic: true } m && m.Name == name &&
                m.DeclaringType?.FullName == type && m.Module.ModuleVersionId == new Guid(module);
            const string space = "12b5fe94-32f9-4c74-a4d2-df56f31965c1";
            const string garden = "0c78f7e4-2842-4e59-bab7-78e2d0f7310e";
            const string books = "7d4ed3e9-4019-4bd9-916e-38485c4a98d7";
            const string expansion = "SpaceCore.VanillaAssetExpansion.";
            string? owner = target.DeclaringType?.FullName;
            var args = target.GetParameters();
            if (target.Name == "canBeTrashed" && args.Length == 0 && pre.Length == 0 && post.Length == 1)
                return owner switch
                {
                    "StardewValley.Object" => Match(post.GetValue(0), space, expansion + "ObjectTrashablePatch", "Postfix"),
                    "StardewValley.Item" => Match(post.GetValue(0), space, expansion + "WeaponTrashablePatch", "Postfix"),
                    _ => false
                };
            if (owner == "StardewValley.Object" && target.Name == "maximumStackSize" &&
                args.Length == 0 && pre.Length == 0 && post.Length is 1 or 2)
            {
                bool stack = false, pots = false;
                foreach (var patch in post)
                    if (!stack && Match(patch, space, expansion + "ObjectMaxStackPatch", "Postfix")) stack = true;
                    else if (!pots && Match(patch, garden, "GardenPotOptions.Patches", "Postfix_Object_maximumStackSize")) pots = true;
                    else return false;
                return true;
            }
            if (pre.Length != 1 || post.Length != 0) return false;
            var prefix = pre.GetValue(0);
            if (owner == "StardewValley.Item" && target.Name == "canStackWith" &&
                args.Length == 1 && args[0].ParameterType.FullName == "StardewValley.ISalable")
                return Match(prefix, books, "Kronosta.TypableBooks.ModEntry", "CanStackWith_Prefix");
            if (owner != "StardewValley.Farmer" || target.Name != "couldInventoryAcceptThisItem") return false;
            if (args.Length == 1 && args[0].ParameterType.FullName == "StardewValley.Item")
                return Match(prefix, space, expansion + "FarmerAlwaysAcceptVirtualCurrencyPatch1", "Prefix");
            return args.Length == 3 && args[0].ParameterType == typeof(string) &&
                args[1].ParameterType == typeof(int) && args[2].ParameterType == typeof(int) &&
                Match(prefix, space, expansion + "FarmerAlwaysAcceptVirtualCurrencyPatch2", "Prefix");
        }
        catch (Exception) { return false; }
    }

    // Resolve once at patch installation, never by reflection at draw time.
    // Repatching publishes a distinct delegate. A concurrent draw with the
    // old delegate cannot accidentally take the new chain's shortcut.
    private static bool TryChain(object? info, out Array prefixes, out Array finals, out MethodInfo? after)
    {
        prefixes = finals = Array.Empty<object>();
        after = null;
        if (info == null || drawHooksModified) return false;
        Array? Group(string key) => info.GetType().GetField(key, Members)?.GetValue(info) as Array;
        foreach (var key in new[] { "transpilers", "innerprefixes", "innerpostfixes" })
            if (Group(key) is not { Length: 0 }) return false;
        if (Group("postfixes") is not { Length: <= 1 } posts) return false;
        if (posts.Length == 1)
        {
            after = PatchMethod(posts.GetValue(0));
            if (after is not { IsStatic: true, Name: "After_Draw",
                    DeclaringType.FullName: "ContentPatcherAnimations.Patches.SpriteBatchPatcher" }
                || !Marked(after.DeclaringType, "__StarDuo_TrackSource")) return false;
        }
        if (Group("prefixes") is not { Length: > 0 } p || Group("finalizers") is not { Length: <= 1 } f) return false;
        prefixes = p;
        finals = f;
        return true;
    }

    private static MethodInfo? PatchMethod(object? patch) =>
        patch?.GetType().GetProperty("PatchMethod", Members)?.GetValue(patch) as MethodInfo;

    private static Func<bool>? Predicate(Type? type, string name)
    {
        var method = type?.GetMethod(name, Members, null, Type.EmptyTypes, null);
        return method is { IsStatic: true } && method.ReturnType == typeof(bool)
            ? method.CreateDelegate<Func<bool>>() : null;
    }

    private static bool Marked(Type owner, string name) =>
        owner.GetField(name, Members) is { IsLiteral: true, IsStatic: true } field &&
        (field.Attributes & FieldAttributes.HasDefault) != 0 && field.GetRawConstantValue() is true;

    private static DrawHooks? RecognizeTiles(Delegate chain, object? info)
    {
        if (!TryChain(info, out var prefixes, out var finals, out var after) || after != null) return null;
        bool marked = false;
        Func<bool>? idle = null;
        foreach (var patch in prefixes)
        {
            if (PatchMethod(patch) is not { } prefix) return null;
            var owner = prefix.DeclaringType;
            if (!marked && prefix.Name == "Prefix" && owner?.FullName == "DynamicShader.Core.Patches.MapTileDrawPatches"
                && Marked(owner, "__StarDuo_HasTileCandidates"))
                marked = true;
            else if (idle == null && prefix.Name == "DrawTile_Prefix" && owner?.FullName == "SDVRadiance.MapTileNeighbours"
                && finals.Length == 1 && PatchMethod(finals.GetValue(0)) is { Name: "DrawTile_Finalizer" } final
                && final.DeclaringType == owner && Predicate(owner, "__StarDuo_TileIdle") is { } available)
                idle = available;
            else return null;
        }
        return finals.Length == (idle == null ? 0 : 1) ? new DrawHooks(chain, idle) : null;
    }

    private static DrawHooks? RecognizeSprites(Delegate chain, object? info, ParameterInfo[] parameters, bool vector)
    {
        if (!TryChain(info, out var prefixes, out var finals, out var after)) return null;
        bool destination = parameters.Length is 4 or 8;
        if (destination && (vector || parameters[1].ParameterType.FullName != "Microsoft.Xna.Framework.Rectangle"))
            return null;
        Func<bool>? idle = null, noOverrides = null;
        Type? plainTexture = null;
        Func<object, bool>? dssIdle = null;
        Module? radiance = null;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        if (finals.Length == 1)
        {
            if (PatchMethod(finals.GetValue(0)) is not { Name: "Draw_Finalizer" } final ||
                final.DeclaringType?.FullName != "SDVRadiance.SpriteDrawRecorder") return null;
            radiance = final.Module;
            idle = Predicate(radiance.GetType("SDVRadiance.LocationDrawHook"),
                vector || destination ? "__StarDuo_VectorDrawIdle" : "__StarDuo_FloatDrawIdle");
            if (idle == null) return null;
            if (destination)
            {
                // The long rectangle overload has no location hooks. The vector
                // predicate also checks both the recorder and the live sheet state.
                if (parameters.Length != 8) return null;
                expected.Add("SDVRadiance.SpriteDrawRecorder.DrawDestination_Prefix");
                expected.Add("SDVRadiance.SheetUpscaler.DrawDestination_Prefix");
            }
            else
            {
                expected.Add("SDVRadiance.LocationDrawHook.SpriteBatchDrawAsAsked_Prefix");
                expected.Add(vector ? "SDVRadiance.LocationDrawHook.SpriteBatchDrawVectorScale_Prefix"
                                    : "SDVRadiance.LocationDrawHook.SpriteBatchDraw_Prefix");
                expected.Add(vector ? "SDVRadiance.SpriteDrawRecorder.DrawVectorScale_Prefix"
                                    : "SDVRadiance.SpriteDrawRecorder.DrawFloatScale_Prefix");
                if (vector) expected.Add("SDVRadiance.SheetUpscaler.DrawVectorScale_Prefix");
            }
        }
        foreach (var patch in prefixes)
        {
            if (PatchMethod(patch) is not { } method) return null;
            var owner = method.DeclaringType;
            if (method.Module == radiance && expected.Remove(owner?.FullName + "." + method.Name)) continue;
            if (parameters.Length == 4 && idle == null && owner?.FullName == "SDVRadiance.SheetUpscaler" &&
                method.Name == "DrawShortDestination_Watch" && Predicate(owner, "__StarDuo_SheetsIdle") is { } sheets)
                idle = sheets;
            else if (owner?.FullName == "SpaceCore.Patches.SpriteBatchPatcher" && noOverrides == null &&
                method.Name == (parameters.Length == 8 ? "Before_Draw_1" : parameters.Length == 4 ? "Before_Draw_2" :
                    vector ? "Before_Draw_3" : "Before_Draw_4") &&
                Predicate(owner, "__StarDuo_NoOverrides") is { } empty)
                noOverrides = empty;
            else if (owner?.FullName == "PyTKLite.OvSpritebatchNew" && plainTexture == null &&
                method.Name == "Draw" && Marked(owner, "__StarDuo_PlainSprite") &&
                method.GetParameters() is { } args && args.Length == parameters.Length + 1 &&
                (destination ? args[2].ParameterType == parameters[1].ParameterType : args[7].ParameterType == parameters[6].ParameterType))
                plainTexture = parameters[0].ParameterType;
            else if (owner?.FullName == "DSS.HarmonyPatches" && dssIdle == null &&
                method.Name == (parameters.Length == 8 ? "DrawWithRectangle" : parameters.Length == 4 ? "DrawRectangleWithSource" :
                    vector ? "DrawWithVectorScale" : "DrawWithFloatScale") &&
                method.Module.ModuleVersionId == new Guid("5a96c414-7bb5-4114-b3be-e2e7372d728e") &&
                owner.GetMethod("__StarDuo_DssIdle", Members, null, new[] { typeof(object) }, null)
                    is { IsStatic: true } check && check.ReturnType == typeof(bool))
                dssIdle = check.CreateDelegate<Func<object, bool>>();
            else return null;
        }
        if (expected.Count != 0) return null;
        Delegate? tracker = null;
        Func<object, bool>? unmapped = null;
        if (after != null)
        {
            // Require the verified Radiance chain and a matching prepared entry.
            // Older frameworks and unrecognised overloads continue through Harmony.
            if (idle == null || chain.GetType().DeclaringType?.GetNestedType("__StarDuo_TrackDraw",
                    BindingFlags.NonPublic) is not { } type ||
                after.ReturnType != typeof(void) || after.GetParameters() is not { Length: 2 } args ||
                args[0].ParameterType != parameters[0].ParameterType.MakeByRefType() ||
                args[1].ParameterType != parameters[2].ParameterType.MakeByRefType()) return null;
            tracker = Delegate.CreateDelegate(type, after, throwOnBindFailure: false);
            if (tracker == null) return null;
            plainTexture = parameters[0].ParameterType;
            if (noOverrides?.Method.DeclaringType?.GetMethod("__StarDuo_UnmappedTexture", Members, null,
                    new[] { typeof(object) }, null) is { IsStatic: true } lookup && lookup.ReturnType == typeof(bool))
                unmapped = lookup.CreateDelegate<Func<object, bool>>();
        }
        // ProxyTexture and custom subclasses must reach the actual DSS hooks.
        if (dssIdle != null) plainTexture = parameters[0].ParameterType;
        return new DrawHooks(chain, idle, noOverrides, plainTexture, dssIdle, tracker, unmapped);
    }
}
