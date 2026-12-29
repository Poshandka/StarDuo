#if PRECOMPILED_PC_CORE
using System.Runtime.CompilerServices;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Menus;
using StarDuo.ModRuntime;
using Items = System.Collections.Generic.Dictionary<StardewValley.Menus.ClickableTextureComponent, StardewValley.ItemTypeDefinitions.ParsedItemData>;

internal static class CollectionPageImages
{
    // Neither the player nor the content manager owns this queue. Closing a
    // menu releases the unvisited items, including when a Mod replaces a tab.
    private static readonly ConditionalWeakTable<CollectionsPage, Items> Pages = new();

    internal static void Install()
    {
        if (Environment.GetEnvironmentVariable("STARDUO_COLLECTIONS") != "legacy")
            CollectionIcons.Bind(Eligible, Remember, BeforeDraw);
    }

    private static bool Eligible(object page, object item) =>
        page.GetType() == typeof(CollectionsPage) && item is ParsedItemData data &&
        data.GetType() == typeof(ParsedItemData) && !data.IsErrorItem &&
        data.ItemType?.GetType() == typeof(ObjectDataDefinition) &&
        data.TextureName is { } name && (name.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(@"Mods\", StringComparison.OrdinalIgnoreCase));

    private static void Remember(object component, object page, object item)
    {
        Pages.GetValue((CollectionsPage)page, static _ => new Items(ReferenceEqualityComparer.Instance))
            .Add((ClickableTextureComponent)component, (ParsedItemData)item);
    }

    private static void BeforeDraw(object owner)
    {
        var page = (CollectionsPage)owner;
        if (!Pages.TryGetValue(page, out var pending) ||
            !page.collections.TryGetValue(page.currentTab, out var pages) ||
            (uint)page.currentPage >= (uint)pages.Count) return;
        var visible = pages[page.currentPage];
        // Recheck the actual list. Mods can reorder icons in place or provide their own texture.
        foreach (var icon in visible)
        {
            if (icon.texture != null || !pending.TryGetValue(icon, out var data)) continue;
            var texture = data.GetTexture();
            var source = data.GetSourceRect(0, null);
            icon.texture = texture;
            icon.sourceRect = source == default && texture != null ? texture.Bounds : source;
            icon.startingSourceRect = source;
            pending.Remove(icon);
        }
        if (pending.Count == 0) Pages.Remove(page);
    }
}
#endif
