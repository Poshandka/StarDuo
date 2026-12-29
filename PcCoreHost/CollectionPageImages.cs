#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using System.Runtime.CompilerServices;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Menus;
using StarDuo.ModRuntime;

internal static class CollectionPageImages
{
    // Neither the player nor the content manager owns this queue. Closing a
    // menu releases the unvisited items, including when a Mod replaces a tab.
    private sealed class Pending
    {
        internal readonly Dictionary<ClickableTextureComponent, ParsedItemData> Items = new(ReferenceEqualityComparer.Instance);
        internal readonly Queue<ClickableTextureComponent> Order = new();
        internal long LastFrame = -1;
        internal bool Started;
    }

    private static readonly ConditionalWeakTable<CollectionsPage, Pending> Pages = new();
    private static Func<long>? spareFrame;
    private static Func<IDisposable?>? beginUploads;

    internal static void Install(Func<long>? availableFrame = null, Func<IDisposable?>? uploads = null)
    {
        var mode = Environment.GetEnvironmentVariable("STARDUO_COLLECTIONS");
        if (mode == "legacy") return;
        beginUploads = Environment.GetEnvironmentVariable("STARDUO_ICON_WAITS") == "313" ? null : uploads;
        spareFrame = mode == "visible" ? null : availableFrame;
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
        var pending = Pages.GetValue((CollectionsPage)page, static _ => new Pending());
        var icon = (ClickableTextureComponent)component;
        pending.Items.Add(icon, (ParsedItemData)item);
        pending.Order.Enqueue(icon);
    }

    private static bool Resolve(Pending pending, ClickableTextureComponent icon)
    {
        if (!pending.Items.TryGetValue(icon, out var data)) return false;
        // Never overwrite a replacement supplied by a Mod.
        if (icon.texture == null)
        {
            var texture = data.GetTexture();
            var source = data.GetSourceRect(0, null);
            icon.texture = texture;
            icon.sourceRect = source == default && texture != null ? texture.Bounds : source;
            icon.startingSourceRect = source;
        }
        pending.Items.Remove(icon);
        return true;
    }

    private static void BeforeDraw(object owner)
    {
        var page = (CollectionsPage)owner;
        if (!Pages.TryGetValue(page, out var pending) ||
            !page.collections.TryGetValue(page.currentTab, out var pages) ||
            (uint)page.currentPage >= (uint)pages.Count) return;

        // A visible page must be complete, even after a jump or an in-place reorder.
        bool busy = !pending.Started;
        pending.Started = true;
        IDisposable? batch = null;
        try
        {
            foreach (var icon in pages[page.currentPage])
            {
                if (icon.texture != null || !pending.Items.ContainsKey(icon)) continue;
                batch ??= beginUploads?.Invoke();
                busy |= Resolve(pending, icon);
            }
        }
        finally { batch?.Dispose(); }

        // Only while browsing Collections. A texture decode can't be interrupted
        // mid-call. Check the budget before attempting the next entry.
        if (!busy && pending.Items.Count > 0 && pending.Order.Count > 0 &&
            spareFrame?.Invoke() is long frame && frame >= 0 && pending.LastFrame != frame)
        {
            pending.LastFrame = frame;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 8 && pending.Order.TryDequeue(out var icon); i++)
            {
                Resolve(pending, icon);
                if (Stopwatch.GetTimestamp() - start >= Stopwatch.Frequency / 1000) break;
            }
        }
        if (pending.Items.Count == 0) Pages.Remove(page);
    }
}
#endif
