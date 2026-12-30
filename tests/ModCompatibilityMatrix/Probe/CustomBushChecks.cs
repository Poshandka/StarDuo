using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // The QA content pack defines one new sapling, producing one parsnip
    // at age 1. Never write Custom Bush's own metadata in the observer.
    private void CheckBush()
    {
        const string owner = "furyx639.CustomBush", key = owner + "/Id";
        const string id = "(O)StarDuoQA_Bush", tea = "(O)251";
        var location = Game1.getFarm();
        // Both isBuildable and the shake drop use the viewed map.
        // Restore the house before saving, even when an assertion fails.
        void ViewFarm(Action action)
        {
            var viewed = AccessTools.Field(typeof(Game1), "instanceGameLocation");
            var previous = viewed.GetValue(Game1.game1);
            try
            {
                viewed.SetValue(Game1.game1, location);
                action();
            }
            finally { viewed.SetValue(Game1.game1, previous); }
        }

        if (!sleeping && !reloading)
        {
            var patches = Harmony.GetAllPatchedMethods()
                .Where(m => Harmony.GetPatchInfo(m).Owners.Contains(owner)).ToArray();
            Require(patches.Length == 12 && patches.Any(m => m.DeclaringType == typeof(SObject)
                && m.Name == nameof(SObject.placementAction)
                && Harmony.GetPatchInfo(m).Transpilers.Any(p => p.owner == owner)), "missing Custom Bush hooks");
            Log("bush 12 hooks including placementAction");
            Require(!ItemRegistry.Create<SObject>("(O)388").IsTeaSapling(), "wood became a sapling");

            Bush Plant(string item)
            {
                var seed = ItemRegistry.Create<SObject>(item);
                Require(seed.QualifiedItemId == item && seed.IsTeaSapling(), "unrecognized sapling " + item);
                var layer = location.Map.Layers[0];
                int attempts = 0;
                for (int y = 1; y < layer.LayerHeight - 1; y++)
                for (int x = 1; x < layer.LayerWidth - 1; x++)
                {
                    var tile = new Vector2(x, y);
                    if (location.terrainFeatures.ContainsKey(tile) || location.objects.ContainsKey(tile)
                        || location.getBuildingAt(tile) != null || !location.isBuildable(tile)) continue;
                    attempts++;
                    if (seed.placementAction(location, x * 64, y * 64, Game1.player))
                        return (Bush)location.terrainFeatures[tile];
                }
                throw new InvalidOperationException($"no planting site for {item} after {attempts} attempts");
            }

            ViewFarm(() =>
            {
                var custom = Plant(id);
                Require(custom.modData.TryGetValue(key, out var value) && value == id, "missing bush id");
                Require(!Plant(tea).modData.ContainsKey(key), "vanilla tea acquired custom id");
            });
            Log("bush custom and vanilla placement ok");

            var pot = new IndoorPot(Vector2.Zero) { Location = Game1.currentLocation };
            var sapling = ItemRegistry.Create<SObject>(id);
            Require(pot.performObjectDropInAction(sapling, true, Game1.player) && pot.bush.Value == null,
                "pot probe changed the pot");
            Require(pot.performObjectDropInAction(sapling, false, Game1.player)
                && pot.bush.Value is { } planted && planted.modData[key] == id && planted.inPot.Value, "pot placement");
            Log("bush pot probe and placement ok");
            return;
        }

        var bush = location.terrainFeatures.Values.OfType<Bush>()
            .Single(b => b.modData.TryGetValue(key, out var value) && value == id);
        Require(bush.GetShakeOffItem() == "(O)24" && bush.readyForHarvest(), "missing bush produce");
        Log("bush persisted and producing (O)24");
        if (reloading)
        {
            var before = location.debris.ToHashSet();
            ViewFarm(() => bush.shake(bush.Tile, true));
            var drop = location.debris.Single(d => !before.Contains(d));
            var item = drop.item?.QualifiedItemId ?? drop.itemId.Value;
            Require(item is "24" or "(O)24", "unexpected bush drop " + item);
            Require(!bush.readyForHarvest() && bush.GetShakeOffItem() == null, "bush still harvestable");
            Log("bush harvested (O)24 after reload");
        }
    }
}
