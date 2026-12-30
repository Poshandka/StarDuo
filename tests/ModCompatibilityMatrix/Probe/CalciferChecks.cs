using System.Runtime.CompilerServices;
using HarmonyLib;
using StardewValley;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void CheckCalciferBehavior(Action<string, string, Func<bool>> check)
    {
        const string id = "sophie.Calcifer";
        const string key = id + "/Category";
        const string category = "StarDuo matrix crop";
        // The author has two projects with the same ID and version. Never
        // credit EarlyCommunityUpgrades.dll for Calcifer.dll's Harmony patches.
        var info = Helper.ModRegistry.Get(id);
        if (info != null && info.Manifest.EntryDll != "Calcifer.dll") return;

        check(id, "calcifer-category-override", () =>
        {
            var crop = ItemRegistry.Create<StardewValley.Object>("(O)24");
            var data = Game1.objectData[crop.ItemId];
            var original = data.CustomFields;
            if (original?.ContainsKey(key) == true) return false;

            // Keep the probe local to this instance. The real patch caches by
            // qualified item ID, so restoring just the custom fields is insufficient.
            ConditionalWeakTable<string, string>? cache = null;
            if (info != null)
            {
                var mod = AccessTools.Property(info.GetType(), "Mod").GetValue(info)!;
                var patches = mod.GetType().Assembly.GetType("Calcifer.Features.CategoryNameOverridePatches", true)!;
                cache = (ConditionalWeakTable<string, string>)AccessTools.Field(patches, "CachedCategoryNameOverrides").GetValue(null)!;
            }
            // The postfix caches ordinary names too. Isolate all three reads
            // and leave this exact string key in its original state.
            string itemId = crop.QualifiedItemId;
            string? previous = null;
            cache?.TryGetValue(itemId, out previous);
            try
            {
                cache?.Remove(itemId);
                string baseline = crop.getCategoryName();
                data.CustomFields = original == null ? new Dictionary<string, string>() : new Dictionary<string, string>(original);
                data.CustomFields[key] = category;
                cache?.Remove(itemId);
                bool overridden = baseline != category && crop.getCategoryName() == category;
                data.CustomFields = original;
                cache?.Remove(itemId);
                return overridden && crop.getCategoryName() == baseline;
            }
            finally
            {
                data.CustomFields = original;
                cache?.Remove(itemId);
                if (previous != null) cache!.Add(itemId, previous);
            }
        });
    }
}
