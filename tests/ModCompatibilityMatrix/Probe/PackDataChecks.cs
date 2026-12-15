using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.FarmAnimals;
using StardewValley.GameData.Machines;
using StardewValley.GameData.Shops;
using StardewValley.GameData.Weapons;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // CP 2.9.1's own "patch update" calls this with all update flags set.
    // Refresh synchronously while the disposable player has the test progress.
    private bool RefreshPackContext()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var info = Helper.ModRegistry.Get("Pathoschild.ContentPatcher");
        var mod = info?.GetType().GetProperty("Mod", flags)?.GetValue(info);
        var screens = mod?.GetType().GetField("ScreenManager", flags)?.GetValue(mod);
        var manager = screens?.GetType().GetProperty("Value", flags)?.GetValue(screens);
        var update = manager?.GetType().GetMethod("UpdateContext", flags);
        if (update == null) return false;
        update.Invoke(manager, new[] { Enum.ToObject(update.GetParameters()[0].ParameterType, -1) });
        return true;
    }

    private void CheckPackData(Action<string,string,Func<bool>> check)
    {
        var content = Helper.GameContent;
        Dictionary<string,T> Load<T>(string asset) => content.Load<Dictionary<string,T>>(asset);
        check("BarleyZP.DuckEggFix", "duck-egg-pixels", () =>
        {
            var sheet = content.Load<Texture2D>("Maps/springobjects");
            if (sheet.IsDisposed || sheet.Width < 176 || sheet.Height < 304) return false;
            var pixels = new Color[256];
            sheet.GetData(0, new Rectangle(160, 288, 16, 16), pixels, 0, pixels.Length);
            // FNV-1a of FixedDuckEgg.png, RGBA with transparent RGB zeroed.
            uint hash = 2166136261;
            foreach (var pixel in pixels)
            {
                var c = pixel.A == 0 ? Color.Transparent : pixel;
                foreach (var value in new[] { c.R, c.G, c.B, c.A })
                    hash = unchecked((hash ^ value) * 16777619);
            }
            return hash == 0x854ccbd8;
        });
        check("NormanPCN.BiggerSilo", "double-hay", () =>
            Load<BuildingData>("Data/Buildings").GetValueOrDefault("Silo")?.HayCapacity == 480 &&
            Load<string>("Data/TV/TipChannel").GetValueOrDefault("74")?.Contains("480 pieces of hay") == true);
        check("NormanPCN.KentAndSandyFriendshipBoost", "intro-friendship", () =>
        {
            var friends = Game1.player.friendshipData;
            var names = new[] { "Jodi", "Sam", "Vincent", "Emily" };
            var original = names.ToDictionary(n => n, n => friends.TryGetValue(n, out var f) ? f.Points : -1);
            var mail = Game1.player.mailReceived;
            bool unlocked = mail.Contains("ccVault");
            var day = Game1.dayOfMonth;
            var year = Game1.year;
            var season = Game1.season;
            try
            {
                Game1.season = Season.Spring;
                Game1.dayOfMonth = 1;
                Game1.year = 2;
                if (!unlocked) mail.Add("ccVault");
                foreach (var name in names)
                {
                    if (!friends.ContainsKey(name)) friends[name] = new Friendship(0);
                    friends[name].Points = name == "Emily" ? 750 : 1000;
                }
                if (!RefreshPackContext()) return false;
                bool kent = Load<string>("Data/Events/Farm").GetValueOrDefault("63/y 2/t 600 1800/H")
                    ?.Contains("/friendship Kent 750/") == true;
                bool sandy = Load<string>("Data/Events/SandyHouse").GetValueOrDefault("67/m 10")
                    ?.Contains("/friendship Sandy 500/") == true;
                Log($"pack-intro kent={kent} sandy={sandy}");
                return kent && sandy;
            }
            finally
            {
                Game1.season = season;
                Game1.dayOfMonth = day;
                Game1.year = year;
                if (!unlocked) mail.Remove("ccVault");
                foreach (var (name, points) in original)
                    if (points < 0) friends.Remove(name);
                    else friends[name].Points = points;
                RefreshPackContext();
            }
        });
        check("ChrisMzz.legendaryfishbaitCP", "legend-bait-stock", () =>
        {
            var fish = new Dictionary<string,int> { ["163"] = 1500, ["159"] = 500, ["160"] = 300,
                ["775"] = 300, ["682"] = 300 };
            var player = Game1.player;
            int level = player.fishingLevel.Value;
            var missing = fish.Keys.Select(id => "(O)" + id).Where(id => !player.fishCaught.ContainsKey(id)).ToArray();
            try
            {
                foreach (var id in missing) player.fishCaught[id] = new[] { 1, 20 };
                player.fishingLevel.Value = 10;
                if (!RefreshPackContext()) return false;
                var stock = Load<ShopData>("Data/Shops").GetValueOrDefault("FishShop")?.Items;
                return stock != null && fish.All(f => stock.Any(item =>
                    item.Id == "ChrisMzz.legendaryfishbait" + f.Key &&
                    item.ItemId == "FLAVORED_ITEM Bait " + f.Key && item.Price == f.Value));
            }
            finally
            {
                player.fishingLevel.Value = level;
                foreach (var id in missing) player.fishCaught.Remove(id);
                RefreshPackContext();
            }
        });
        check("jessebot.spousecookstqos", "spouse-tv-meals", () =>
        {
            var dialogue = Load<string>("Characters/Dialogue/MarriageDialogue");
            string[] meals = Game1.year switch {
                1 => new[] { "606", "198", "229", "604" },
                2 => new[] { "206", "209", "610", "651" },
                _ => new[] { "206 606", "209 198", "610 229", "651 604" }
            };
            return new[] { "spring", "summer", "fall", "winter" }.Zip(meals).All(pair =>
                dialogue.GetValueOrDefault(pair.First + "_7") is string text &&
                text.Contains("Queen of Sauce") && text.Contains("[" + pair.Second + "]") &&
                pair.Second.Split(' ').All(id => ItemRegistry.Exists("(O)" + id)));
        });
        check("selph.GeeseUnification", "goose-egg-rules", () =>
        {
            var animals = Load<FarmAnimalData>("Data/FarmAnimals");
            const string gold = "FlashShifter.StardewValleyExpandedCP_Golden_Goose_Egg";
            const string star = "Lumisteria.MtVapius_StellarGooseEgg";
            bool Has(string goose, string egg) =>
                animals.GetValueOrDefault(goose)?.ProduceItemIds?.Any(p =>
                    p.Id.StartsWith("selph.GeeseUnification_", StringComparison.Ordinal) &&
                    p.MinimumFriendship == 0 && p.ItemId == egg &&
                    p.Condition == (egg == gold ? "RANDOM 0.01" :
                        "PLAYER_HAS_SEEN_EVENT Any Lumisteria.MtVapius_Inn_StellarSecret, RANDOM .03")) == true;
            return Has("Mizu.Goose_Goose", gold) || Has("Mizu.Goose_Goose", star) ||
                (Has("Lumisteria.MtVapius_Goose", gold) && Has("Lumisteria.MtVapius_StellarGoose", gold) &&
                 Has("FlashShifter.StardewValleyExpandedCP_Goose", star));
        });
        check("TechnicalityCreations.CPHaySubscription", "hay-book-mail", () =>
        {
            var map = content.Load<xTile.Map>("Maps/AnimalShop");
            var layer = map.GetLayer("Buildings");
            var mail = Load<string>("Data/mail");
            return layer != null && layer.LayerWidth > 17 && layer.LayerHeight > 16 &&
                new[] { 14, 16 }.All(y => layer.Tiles[17,y]?.Properties.TryGetValue("Action", out var action) == true &&
                    action.ToString() == "TechnicalityCreations.HaySubscription_HaySubscriptionBook") &&
                new[] { "Delivered", "NoMoney", "NoSilo" }.All(key =>
                    mail.GetValueOrDefault("MarnieHaySubscription" + key) is { Length: > 0 } text && !text.Contains("{{"));
        });
        check("moonslime.CookingSkill.CP", "pie-and-soda", () =>
        {
            var recipes = Load<string>("Data/CookingRecipes");
            var machine = Load<MachineData>("Data/Machines").GetValueOrDefault("(BC)moonslime.Cooking.soda_machine");
            return recipes.GetValueOrDefault("Pumpkin Pie")?.StartsWith("276 1 moonslime.Cooking.pie_crust 2/1 10/608 2/") == true &&
                recipes.GetValueOrDefault("moonslime.Cooking.pie_crust")?.StartsWith("246 1 -6 1 245 1//") == true &&
                ItemRegistry.Exists("(O)moonslime.Cooking.pie_crust") && ItemRegistry.Exists("(O)moonslime.Cooking.soda") &&
                machine?.OutputRules?.Any(r => r.Id == "Fruit_Soda" &&
                    r.Triggers.Any(t => t.RequiredCount == 1 && t.RequiredTags.Contains("category_fruits")) &&
                    r.OutputItem.Any(o => o.ItemId == "(O)moonslime.Cooking.soda" && o.CopyQuality == true)) == true;
        });
        check("AngelaRanna.WeaponBalanceData", "weapon-crit", () =>
        {
            var weapons = Load<WeaponData>("Data/Weapons");
            return new[] { "0", "12", "11", "1" }.All(id => weapons.TryGetValue(id, out var data) &&
                data.CritChance == .05f && data.CritMultiplier == 1.5f);
        });
        check("NormanPCN.MachineUpdates", "smoker-and-kiln", () =>
        {
            var machines = Load<MachineData>("Data/Machines");
            var smoker = machines.GetValueOrDefault("(BC)FishSmoker")?.AdditionalConsumedItems?.FirstOrDefault();
            var kiln = machines.GetValueOrDefault("(BC)114")?.OutputRules?.FirstOrDefault();
            return smoker?.ItemId == "(O)709" && smoker.RequiredCount == 1 &&
                kiln?.Triggers?.FirstOrDefault()?.RequiredCount == 5 && kiln.InvalidCountMessage == "Requires 5 Wood";
        });
        check("bobkalonger.UltimateANW", "trough-placement-data", CheckTroughPlacementData);
    }

    // Ask Animals Need Water for its resolved placements through the same
    // registry used for in-game troughs. No test asset substitutes for ANW.
    private bool CheckTroughPlacementData()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var info = Helper.ModRegistry.Get("GZhynko.AnimalsNeedWater");
        var mod = info?.GetType().GetProperty("Mod", flags)?.GetValue(info);
        var registry = mod?.GetType().GetField("PlacementRegistry")?.GetValue(null);
        var lookup = registry?.GetType().GetMethod("TryGetPlacement");
        if (lookup == null) return false;
        static bool Tiles(object layout, string field, int count, int x, int y, string layer, string index, int value)
        {
            if (layout.GetType().GetField(field)?.GetValue(layout) is not System.Collections.IList tiles ||
                tiles.Count != count) return false;
            return tiles.Cast<object>().Any(t =>
            {
                object? Get(string key) => t.GetType().GetProperty(key)?.GetValue(t);
                return Equals(Get("TileX"), x) && Equals(Get("TileY"), y) &&
                    Equals(Get("Layer"), layer) && Equals(Get(index), value);
            });
        }
        foreach (var style in new[] { "SuperDense", "Ultimate" })
        foreach (var kind in new[] { "Barn", "Coop" })
        foreach (var variant in new[] { "", "VPP" })
        {
            bool barn = kind == "Barn";
            int x = variant == "" ? 19 : 24, y = barn ? 29 : 14;
            object?[] args = { "bobkalonger.UltimateCoopAndBarnCP_" + style + kind + variant, null };
            if (lookup.Invoke(registry, args) is not true || args[1] is not { } layout ||
                !Tiles(layout, "TroughTiles", barn ? 16 : 4, x, y, "Buildings", "FullIndex", barn ? 8 : 3) ||
                !Tiles(layout, "WateringSystemTiles", 4, x + (barn ? 1 : 0), y - 1,
                    barn ? "Buildings2" : "Buildings1", "SystemIndex", 1)) return false;
        }
        return true;
    }
}
