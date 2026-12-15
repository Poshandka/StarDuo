#if PRECOMPILED_PC_CORE
using System.Reflection;
using StarDuo.ModRuntime;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Locations;
using Obj = StardewValley.Object;

// One exclusively owned icon for the verified overlay. Never store the geode
// itself, never predict actual loot, never return this icon to the game factory.
internal static class GeodePreviewDraw
{
    private delegate Item? Predict(Item geode);
    private delegate void Refresh(Obj icon, string id, int stack, bool recipe, int price, int quality);
    private static Predict? roll;
    private static Refresh? refresh;
    private static int mainThread;
    private static bool drawing;
    private static Obj? icon;
    private static ParsedItemData? source;
    private static long tick;

    internal static void Install()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        if (typeof(Utility).GetMethod("__StarDuo_RollPreview", flags | BindingFlags.Static) is not { } select ||
            typeof(Obj).GetMethod("__StarDuo_RefreshPreview", flags | BindingFlags.Instance) is not { } update)
            return;
        try
        {
            roll = select.CreateDelegate<Predict>();
            refresh = update.CreateDelegate<Refresh>();
        }
        catch (Exception e) when (e is ArgumentException or MemberAccessException or NotSupportedException)
        {
            // An unavailable runtime binding must not block loading a farm.
            return;
        }
        mainThread = Environment.CurrentManagedThreadId;
        GeodePreviewBridge.Create = Make;
        GeodePreviewBridge.Read = TryRead;
    }

    internal static void EndFrame()
    {
        if (icon is null) return;
        icon = null;
        source = null;
    }

    private static bool TryRead(object value, out object? preview)
    {
        preview = null;
        if (Environment.CurrentManagedThreadId != mainThread || drawing ||
            value is not Obj gem || gem.GetType() != typeof(Obj) || gem.QualifiedItemId != "(O)749" ||
            gem.IsRecipe || Game1.multiplayerMode != 0 || Game1.IsMultiplayer || Game1.HostPaused ||
            Game1.activeClickableMenu != null ||
            Game1.currentLocation is not { } map || map.debris.Count < 64 ||
            (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert))) return false;
        drawing = true;
        try
        {
            preview = roll!(gem);
            return true;
        }
        finally { drawing = false; }
    }

    private static Item? Make(string id, int amount, int quality, bool allowNull)
    {
        // Run ItemRegistry unchanged for multi-stacks, new/custom items and
        // special types. Re-read definitions even within a single draw.
        if (Environment.CurrentManagedThreadId != mainThread || !drawing || !GeodePreviewBridge.Enabled ||
            amount != 1 || quality != 0 || allowNull ||
            id is not ("(O)330" or "(O)390" or "(O)378" or "(O)380" or "(O)382" or "(O)384" or "(O)386"
                or "(O)82" or "(O)84" or "(O)86"))
            return ItemRegistry.Create(id, amount, quality, allowNull);

        var data = ItemRegistry.GetDataOrErrorItem(id);
        var candidate = icon;
        var previous = source;
        EndFrame();
        if (data is not null && !data.IsErrorItem && data.ItemType.GetType() == typeof(ObjectDataDefinition) &&
            ReferenceEquals(previous, data) && tick == unchecked((long)Game1.ticks) &&
            candidate is not null && candidate.QualifiedItemId == id && candidate.ItemId == data.ItemId &&
            candidate.Stack == 1 && !candidate.IsRecipe && candidate.Quality == 0 &&
            !candidate.bigCraftable.Value && candidate.modData.Count() == 0)
        {
            var tags = ItemContextTagManager.GetBaseContextTags(data.ItemId);
            if (!tags.Contains("torch_item") && !tags.Contains("item_type_ring") && GeodePreviewBridge.Enabled)
            {
                candidate.flipped.Value = false;
                refresh!(candidate, data.ItemId, 1, false, -1, 0);
                icon = candidate;
                source = data;
                GeodePreviewBridge.CountReuse();
                return candidate;
            }
        }
        var result = ItemRegistry.Create(id, amount, quality, allowNull);
        if (result is Obj item && item.GetType() == typeof(Obj))
        {
            source = data;
            tick = unchecked((long)Game1.ticks);
            icon = item;
        }
        return result;
    }
}
#endif
