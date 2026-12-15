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
                if (cache.TryGetValue(crop.QualifiedItemId, out _)) return false;
            }
            string baseline = crop.getCategoryName();
            bool overridden;
            try
            {
                data.CustomFields = original == null ? new Dictionary<string, string>() : new Dictionary<string, string>(original);
                data.CustomFields[key] = category;
                // Exercise the game call site, not the mod's prefix directly.
                overridden = baseline != category && crop.getCategoryName() == category;
            }
            finally
            {
                data.CustomFields = original;
                cache?.Remove(crop.QualifiedItemId);
            }
            return overridden && crop.getCategoryName() == baseline;
        });
    }
}
