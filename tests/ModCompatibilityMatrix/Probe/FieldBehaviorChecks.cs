using System.Reflection;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Enchantments;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.Locations;
using StardewValley.GameData.Machines;
using StardewValley.GameData.Weapons;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using StardewValley.Triggers;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Run against the live game data and dispatched methods twice, once per
    // process. Each check describes one narrowly observable change. The same
    // fixture with no target mods must report a miss, not an exception.
    private void CheckFieldBehaviors(Action<string, string, Func<bool>> check)
    {
        CheckFieldRules(check);
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic;
        Dictionary<string,T> Load<T>(string asset) =>
            Helper.GameContent.Load<Dictionary<string,T>>(asset);
        static bool HasQuery(string name) =>
            typeof(GameStateQuery).GetField("QueryTypeLookup", Any)?.GetValue(null)
                is System.Collections.IDictionary queries && queries.Contains(name);

        check("JAS.ArtisanProductsCopyQuality", "artisan-quality", () =>
        {
            var machines = Load<MachineData>("Data/Machines");
            return new[] { "(BC)12", "(BC)15", "(BC)17" }.All(id =>
            {
                var items = machines[id].OutputRules.SelectMany(rule => rule.OutputItem).ToArray();
                return items.Length > 0 && items.All(item => item.CopyQuality == true);
            });
        });
        check("Goldenrevolver.PermanentCookoutKit", "cookout-cost", () =>
            Load<string>("Data/CraftingRecipes")["Cookout Kit"]
                .StartsWith("390 10 388 10 771 10 382 3 335 1/", StringComparison.Ordinal));
        check("mizzion.onesprinkleronescarecrow", "haxor-recipes", () =>
        {
            var recipes = Load<string>("Data/CraftingRecipes").Values;
            const string sprinkler = "(O)Mizzion.HaxorSprinkler", scarecrow = "(BC)Mizzion.HaxorScarecrow";
            // A recipe can be registered before the game refreshes its item table.
            // Exercise both factories without changing inventory or invalidating data.
            return ItemRegistry.Exists(sprinkler) && ItemRegistry.Exists(scarecrow) &&
                   recipes.Any(s => s.Contains("/Mizzion.HaxorSprinkler/false/")) &&
                   recipes.Any(s => s.Contains("/Mizzion.HaxorScarecrow/true/")) &&
                   ItemRegistry.Create(sprinkler, allowNull: true)?.QualifiedItemId == sprinkler &&
                   ItemRegistry.Create(scarecrow, allowNull: true)?.QualifiedItemId == scarecrow;
        });
        check("Goldenrevolver.EnchantedAdventurersGuildRewards", "helm-defense", () =>
        {
            var hats = Load<string>("Data/hats");
            return hats["50"].Split('/')[1].Contains(Game1.content.LoadString("Strings\\UI:ItemHover_DefenseBonus", 2)) &&
                   hats["51"].Split('/')[1].Contains(Game1.content.LoadString("Strings\\UI:ItemHover_DefenseBonus", 1));
        });
        check("DeadRobotDev.JackBeThicc", "defense-title", () =>
            Load<string>("Strings/Objects").GetValueOrDefault("Book_Defense_Name") ==
                "Jack Be Nimble, Jack Be Thicc");
        check("binarynova.instanttoolupgrades", "clint-text", () =>
        {
            // Only the shop and purchase dialogue edits. This does not
            // complete a purchase or claim that the upgraded tool was granted.
            var info = Helper.ModRegistry.Get("binarynova.instanttoolupgrades");
            if (info == null || HarmonyLib.AccessTools.Property(info.GetType(), "Mod")?.GetValue(info)
                is not StardewModdingAPI.IMod mod) return false;
            var text = Load<string>("Strings/StringsFromCSFiles");
            bool Matches(string assetKey, string translationKey)
            {
                // Resolve the installed pack's locale, including SMAPI's fallback.
                var expected = mod.Helper.Translation.Get(translationKey);
                return expected.HasValue() && !string.IsNullOrWhiteSpace(expected.ToString())
                    && text.GetValueOrDefault(assetKey) == expected.ToString();
            }
            bool shop = Matches("ShopMenu.cs.11474", "crafting-window");
            bool order = Matches("Tool.cs.14317", "post-purchase-dialogue");
            Log($"upgrade-text locale={LocalizedContentManager.CurrentLanguageCode} shop={shop} order={order}");
            return shop && order;
        });
        check("CF.MultipleHorses", "repeat-stable", () =>
            Load<BuildingData>("Data/Buildings")["Stable"].BuildCondition is null);
        check("selph.PathableBackwoods", "backwoods-path", () =>
            !Load<LocationData>("Data/Locations")["Backwoods"].ExcludeFromNpcPathfinding &&
            Helper.GameContent.Load<xTile.Map>("Maps/Backwoods").GetLayer("Paths").Tiles[49, 10] is null);

        // These objects never enter the player's farm, collections, or tools.
        check("sergiomadd.ConnectedFences", "mixed-fence", () =>
        {
            var fence = new Fence();
            fence.health.Value = 8;
            if (!fence.countsForDrawing("322") || !fence.countsForDrawing("323")) return false;
            fence.isGate.Value = true;
            return !fence.countsForDrawing("323");
        });
        static bool PassesRaisedCrop(Character? actor)
        {
            var crop = new Crop();
            crop.raisedSeeds.Value = true;
            return new HoeDirt(0, crop).isPassable(actor);
        }
        check("MindMeltMax.CropWalker", "trellis-open", () =>
            PassesRaisedCrop(Game1.player) && PassesRaisedCrop(null));
        check("NCarigon.PassableCrops", "trellis-farmer", () =>
            PassesRaisedCrop(Game1.player) && !PassesRaisedCrop(null));
        check("tem696969696969.SkinnyAnimals", "push-threshold", () =>
        {
            var animal = new FarmAnimal { pushAccumulator = 0 };
            animal.farmerPushing();
            return animal.pushAccumulator == 61;
        });
        check("BarleyZP.RunningInTheSpa", "spa-speed", () =>
        {
            var farmer = new Farmer { speed = 2, running = false };
            farmer.bathingClothes.Value = true;
            farmer.setRunning(true, false);
            return farmer.speed == 5;
        });
        check("Goldenrevolver.EnchantableScythes", "scythe-haymaker", () =>
        {
            var scythe = ItemRegistry.Create("(W)47");
            return scythe is MeleeWeapon weapon && weapon.isScythe() &&
                   new HaymakerEnchantment().CanApplyTo(weapon) &&
                   !new ArtfulEnchantment().CanApplyTo(weapon);
        });
        check("NCarigon.AdjustableSprinklers", "round-sprinkler", () =>
        {
            var sprinkler = (SObject)ItemRegistry.Create("(O)621");
            var tiles = sprinkler.GetSprinklerTiles();
            return tiles.Count == 21 && tiles.Contains(sprinkler.TileLocation + new Vector2(2, 1)) &&
                   !tiles.Contains(sprinkler.TileLocation + new Vector2(2, 2));
        });
        check("Goldenrevolver.ChangedWateringCanAndHoeArea", "watering-width", () =>
        {
            var call = typeof(Tool).GetMethod("tilesAffected", Any)!;
            var origin = new Vector2(12, 18);
            var tiles = (List<Vector2>)call.Invoke(new WateringCan(), new object[] { origin, 2, Game1.player })!;
            var side = Game1.player.FacingDirection % 2 == 0 ? Vector2.UnitX : Vector2.UnitY;
            return tiles.Count == 3 && tiles.Contains(origin) &&
                   tiles.Contains(origin + side) && tiles.Contains(origin - side);
        });
        check("Poplinp.ArmoryCabinetHelper", "cabinet-weapon-rule", () =>
        {
            const string name = "Poplinp.ArmoryCabinetHelper_WEAPON_TYPE";
            if (!HasQuery(name)) return false;
            var item = ItemRegistry.Create("(W)0");
            var kind = Load<WeaponData>("Data/Weapons")["0"].Type;
            bool Match(int value) => GameStateQuery.CheckConditions($"{name} Target {value}",
                Game1.currentLocation, Game1.player, item, null, new Random(19), null);
            return Match(kind) && !Match(kind + 1);
        });
        check("blueberry.DesertBus", "bus-vault", () =>
        {
            const string name = "BLUEBERRY_DESERT_BUS_AVAILABLE";
            if (!HasQuery(name)) return false;
            var player = new Farmer();
            var desert = Game1.getLocationFromName("Desert");
            bool Available() => GameStateQuery.CheckConditions(name, desert, player, null, null, new Random(19), null);
            if (desert is null || Available()) return false;
            player.mailReceived.Add("ccVault");
            return Available();
        });
        check("gayannabeth.ChangeIntoSwimsuit", "swim-toggle", () =>
        {
            if (!TriggerActionManager.TryValidateActionExists("StartSwimming", out _) ||
                !TriggerActionManager.TryValidateActionExists("StopSwimming", out _)) return false;
            var swimming = Game1.player.swimming;
            bool previous = swimming.Value;
            try
            {
                swimming.Value = false;
                return TriggerActionManager.TryRunAction("StartSwimming farmer", out _, out _) && swimming.Value &&
                       TriggerActionManager.TryRunAction("StopSwimming farmer", out _, out _) && !swimming.Value;
            }
            finally { swimming.Value = previous; }
        });
    }
}
