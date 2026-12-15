using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Buffs;
using StardewValley.GameData.Machines;
using StardewValley.Quests;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // These IDs refer to code mods, even where a CP companion supplies the
    // object. Ask the game's patched methods about a scratch object, not the
    // player's inventory or a placed sprinkler.
    private void CheckOceanBehaviors(Action<string, string, Func<bool>> check)
    {
        check("jingshenSN2.replace_fertilizer", "fertilizer-swap", () =>
        {
            var soil = new HoeDirt();
            soil.fertilizer.Value = "368";
            return soil.CheckApplyFertilizerRules("369") == HoeDirtFertilizerApplyStatus.Okay &&
                soil.CheckApplyFertilizerRules("368") != HoeDirtFertilizerApplyStatus.Okay;
        });
        check("huan.tidy_orchard_move_fruit_trees", "sapling-stack", () =>
        {
            var sapling = (SObject)ItemRegistry.Create("(O)633");
            if (!sapling.IsFruitTreeSapling() || sapling.maximumStackSize() <= 1) return false;
            sapling.modData["huan.tidy_orchard_move_fruit_trees_sapling"] = "{}";
            return sapling.maximumStackSize() == 1;
        });
        check("JohnPeters.DiagonalSprinkler", "four-diagonals", () =>
        {
            var item = ItemRegistry.Create("(O)JohnPeters.DiagonalSprinkler", allowNull: true) as SObject;
            if (item == null) return false;
            var tiles = item.GetSprinklerTiles();
            return tiles.Count == 4 && tiles.Distinct().Count() == 4 && tiles.All(p =>
                Math.Abs(p.X - item.tileLocation.X) == 1 && Math.Abs(p.Y - item.tileLocation.Y) == 1);
        });
        check("Arannya.Weapons.Boomerangs", "weapon-category", () =>
            ItemRegistry.Create("(W)Arannya.Weapons.Boomerangs.WoodenBoomerang", allowNull: true)
                is MeleeWeapon weapon && weapon.getCategoryName() == "Boomerang");
        check("Artinity.CleanBeach", "forest-debris", () =>
        {
            var map = Helper.GameContent.Load<xTile.Map>("Maps/Forest");
            var layer = map.GetLayer("Buildings");
            var cells = new (int x,int y)[] { (2,85),(4,85),(13,105),(17,106),(43,106),
                (83,108),(91,104),(98,105),(100,105),(101,105),(103,106),(106,106) };
            return layer.LayerWidth > 106 && layer.LayerHeight > 108 &&
                cells.All(p => layer.Tiles[p.x,p.y] == null);
        });
        check("minervamaga.StandardizedKrobus", "krobus-frame", () =>
        {
            var sprite = Game1.getCharacterFromName("Krobus")?.Sprite;
            return sprite != null && sprite.SpriteHeight == 32 && sprite.SpriteWidth == 16 &&
                sprite.SourceRect.Height == 32 && sprite.SourceRect.Width == 16;
        });

        // Asset checks verify only the specified data / texture supplied by
        // the running code. They do not claim to exercise a UI or a full day.
        T Read<T>(string asset) where T : notnull => Helper.GameContent.Load<T>(asset);
        bool Exists<T>(string asset) where T : notnull => Helper.GameContent.DoesAssetExist<T>(Helper.GameContent.ParseAssetName(asset));
        bool Image(string asset, int width, int height) =>
            Exists<Texture2D>(asset) && Read<Texture2D>(asset) is { IsDisposed: false } texture &&
            texture.Width == width && texture.Height == height;
        check("rsjww.BalancedAutomate", "hopper-gift", () =>
            Read<Dictionary<string,string>>("Data/mail").TryGetValue("rsjww.BalancedAutomate.QiHopperGift", out var text)
                && text.Contains("%item id (BC)275 %%"));
        check("violetlizabet.MoreConvoTopics", "repeat-topics", () =>
        {
            const string key = "Mods/vl.mct/RepeatableTopics";
            return Exists<Dictionary<string,string>>(key) &&
                new [] { "meteoriteLandedOnFarm", "luauPoisoned", "goldenWitchCoopVisit" }
                    .All(Read<Dictionary<string,string>>(key).ContainsKey);
        });
        check("AIT.SelfSufficientSeedMakers", "early-seed-maker", () =>
            Read<Dictionary<string,string>>("Data/CraftingRecipes")["Seed Maker"]
                .StartsWith("388 25 382 10 86 1/Home/25/true/s Farming 1/", StringComparison.Ordinal));
        check("legiorange.Decay", "rotten-recycling", () =>
            Read<Dictionary<string,MachineData>>("Data/Machines")["(BC)20"].OutputRules.Any(rule =>
                rule.Id == "RottenToDeluxeGrow" && rule.MinutesUntilReady == 100 &&
                rule.Triggers.Any(x => x.RequiredItemId == "(O)747" && x.RequiredCount == 50) &&
                rule.OutputItem.Any(x => x.ItemId == "(O)466" && x.MinStack == 1 && x.MaxStack == 1)));
        check("MindMeltMax.GlowBuff", "glow-data", () =>
            Read<Dictionary<string,BuffData>>("Data/Buffs").TryGetValue("MindMeltMax.GlowBuff/Glow", out var buff)
            && buff.Duration == -2 && buff.IconTexture == "MindMeltMax.GlowBuff/BuffIcon" &&
            Image(buff.IconTexture, 16, 16) && Image("MindMeltMax.GlowBuff/HoverIcon", 10, 10));
        check("MindMeltMax.MPInfo", "host-crown", () => Image("MPInfo/Crown", 16, 16));
        check("JollyLlama.PrismaticValleyFramework", "shoe-atlases", () =>
            Image("JollyLlama.PrismaticValleyFramework/farmer_shoes", 96, 672) &&
            Image("JollyLlama.PrismaticValleyFramework/farmer_girl_shoes", 96, 672));
        check("sophie.SplashText", "splash-list", () => Exists<List<string>>("sophie.SplashTexts") &&
            Read<List<string>>("sophie.SplashTexts").Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Count() > 10);
        check("SuperAardvark.AntiSocial", "npc-asset", () =>
            Exists<Dictionary<string,string>>("Data/AntiSocialNPCs") &&
            Read<Dictionary<string,string>>("Data/AntiSocialNPCs") != null);

        // Exercise live mod APIs and callbacks without a hard assembly
        // reference. In controlfarm the implementation will be unavailable.
        void WithMod(string id, string name, Func<IMod,bool> test)
        {
            check(id, name, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                return info != null && AccessTools.Property(info.GetType(), "Mod").GetValue(info) is IMod mod && test(mod);
            });
        }
        static object? Call(object target, string name, params object?[] args) =>
            AccessTools.Method(target.GetType(), name).Invoke(target, args);
        static Type TypeOf(IMod mod, string name) => mod.GetType().Assembly.GetType(name, throwOnError: true)!;

        WithMod("Omegasis.AutoSpeed", "speed-api", mod =>
        {
            const string tag = "StarDuo.Tests.Matrix.AutoSpeed";
            var speeds = (IDictionary<string,int>)AccessTools.Field(mod.GetType(), "combinedAddedSpeed").GetValue(mod)!;
            var api = Helper.ModRegistry.GetApi(mod.ModManifest.UniqueID);
            if (api == null || speeds.ContainsKey(tag)) return false;
            try
            {
                Call(api, "addSpeedBoost", tag, 3);
                if (!speeds.TryGetValue(tag, out int n) || n != 3) return false;
                Call(api, "remvoveSpeedBoost", tag, 3);
                return !speeds.ContainsKey(tag);
            }
            finally { speeds.Remove(tag); }
        });
        WithMod("Rokugin.ClintsBackstock", "finish-upgrade", mod =>
        {
            var days = Game1.player.daysLeftForToolUpgrade;
            int old = days.Value;
            try
            {
                days.Value = 2;
                Call(mod, "OnInventoryChanged", null, null);
                return days.Value == 0;
            }
            finally { days.Value = old; }
        });
        WithMod("Omegasis.TimeFreeze", "indoors-vs-farm", mod =>
            Call(mod, "ShouldFreezeTime", Game1.player, Game1.currentLocation) is true &&
            Call(mod, "ShouldFreezeTime", Game1.player, Game1.getFarm()) is false);
        WithMod("com.CodesThings.BetterSprinklersPlus", "sprinkler-coverage", mod =>
        {
            var api = Helper.ModRegistry.GetApi(mod.ModManifest.UniqueID);
            return api != null && Call(api, "GetSprinklerCoverage") is IDictionary<int, Vector2[]> shapes &&
                shapes[599].Distinct().Count() == 4 && shapes[621].Distinct().Count() == 8 &&
                shapes[645].Distinct().Count() == 24 && !shapes[645].Contains(Vector2.Zero);
        });
        WithMod("TheMightyAmondee.EventLimiter", "event-limits", mod =>
        {
            var api = Helper.ModRegistry.GetApi(mod.ModManifest.UniqueID);
            return api != null && Call(api, "GetDayLimit") is 4 && Call(api, "GetRowLimit") is 2;
        });
        WithMod("siliconmodding.NPCTokens", "birthday-token", mod =>
        {
            var tokenImpl = Activator.CreateInstance(TypeOf(mod, "NPCTokens.TokenImplement"))!;
            var npc = Game1.getCharacterFromName("Abigail");
            return npc != null && Call(tokenImpl, "IsReady") is true &&
                Call(tokenImpl, "GetValues", "Abigail+birthday_day") is IEnumerable<string> days &&
                days.SequenceEqual(new[] { npc.Birthday_Day.ToString() });
        });
        WithMod("siliconmodding.NPCTokens", "npc-display-name", mod =>
        {
            var impl = Activator.CreateInstance(TypeOf(mod, "NPCTokens.TokenImplement"))!;
            var npc = Game1.getCharacterFromName("Abigail");
            if (npc == null || Call(impl, "IsReady") is not true ||
                Call(impl, "GetValues", "Abigail+displayname") is not IEnumerable<string> names) return false;
            // Do not normalize away trailing nulls. Record only the shape, not player text.
            var observed = names.Take(3).ToArray();
            Log($"npc-token values={observed.Length} firstMatches={observed.FirstOrDefault() == npc.displayName} nulls={observed.Count(x => x == null)}");
            return observed.SequenceEqual(new[] { npc.displayName });
        });
        WithMod("Kree.DSS", "atlas-transform", mod =>
        {
            var registry = AccessTools.Field(mod.GetType(), "registry").GetValue(mod)!;
            var definition = Activator.CreateInstance(TypeOf(mod, "DSS.DoubleResAssetDefinition"))!;
            return Call(registry, "ScaleSourceRect", definition, new Rectangle(3, 7, 11, 5)) is Rectangle rect &&
                rect == new Rectangle(6, 14, 22, 10) &&
                Call(registry, "ScaleOrigin", definition, new Vector2(4, 7)) is Vector2 origin &&
                origin == new Vector2(8, 14) &&
                Call(registry, "ScaleDrawScale", definition, new Vector2(4, 6)) is Vector2 scale &&
                scale == new Vector2(2, 3);
        });
        WithMod("ofts.agenda", "calendar-dates", mod =>
        {
            var date = AccessTools.Method(TypeOf(mod, "MyAgenda.Agenda"), "getDate");
            return date.Invoke(null, new object[] { "spring1" }) is int[] spring && spring.SequenceEqual(new[] { 0, 0 }) &&
                date.Invoke(null, new object[] { "winter28" }) is int[] winter && winter.SequenceEqual(new[] { 3, 27 });
        });
        WithMod("BarleyZP.FailedQuestsLoseFriendship", "quest-topic", mod =>
        {
            var topic = AccessTools.Method(mod.GetType(), "GetQuestConvoTopic");
            var target = AccessTools.Method(mod.GetType(), "GetQuestTarget");
            var quest = new ItemDeliveryQuest();
            quest.target.Value = "Emily";
            return topic.Invoke(null, new object[] { quest }) is "id_Emily" &&
                target.Invoke(null, new object[] { quest }) is "Emily" &&
                topic.Invoke(null, new object[] { new SocializeQuest() }) is "socialize";
        });
        WithMod("Esca.CustomTracker", "active-tracker-icon", mod =>
        {
            object? Get(string key) => AccessTools.Property(mod.GetType(), key).GetValue(mod);
            return Get("ForageIconMode") is true
                ? Get("Background") is Texture2D { IsDisposed: false, Width: 16, Height: 16 }
                : Get("Spritesheet") is Texture2D { IsDisposed: false, Width: 12, Height: 12 };
        });
        WithMod("BarleyZP.BzpAllergies", "allergy-rules", mod =>
        {
            var type = TypeOf(mod, "BzpAllergies.AllergenManager");
            return AccessTools.Property(type, "ALLERGEN_DATA_ASSET").GetValue(null) is IDictionary rules &&
                rules.Contains("egg") && rules.Contains("fish") && rules.Contains("shellfish") &&
                rules.Contains("gluten") && Image("BarleyZP.BzpAllergies/Sprites", 160, 16);
        });

        check("MindMeltMax.CustomNames", "tool-name", () =>
        {
            var axe = new Axe();
            string before = axe.DisplayName;
            const string key = "MindMeltMax.CustomNames.DisplayName";
            axe.modData[key] = "Matrix 雪";
            if (axe.DisplayName != "Matrix 雪") return false;
            axe.modData.Remove(key);
            return axe.DisplayName == before;
        });
        WithMod("JohnPeters.CraftableDiagonalFloors", "known-floor-corners", mod =>
        {
            // A starter farm has not purchased any flooring. Supply one
            // temporary unlock and let the real mod discover the variations.
            const string floor = "Wood Floor";
            var keys = new[] { "NE", "NW", "SE", "SW" }.Select(dir => "JohnPeters.CraftWoodFloor_" + dir).ToArray();
            var learned = Game1.player.craftingRecipes;
            var recipes = DataLoader.CraftingRecipes(Game1.content);
            if (learned.ContainsKey(floor) || keys.Any(k => !recipes.ContainsKey(k) || learned.ContainsKey(k)))
                return false;
            var original = learned.Keys.ToHashSet();
            try
            {
                learned.Add(floor, 0);
                var patch = mod.GetType().Assembly.GetType("CraftableDiagonalFloors.ObjectPatches", true)!;
                patch.GetMethod("CheckKnownRecipes")!.Invoke(null, new object[] { Game1.player });
                return keys.All(k => Game1.player.knowsRecipe(k) && learned[k] == 0);
            }
            finally
            {
                foreach (var id in learned.Keys.Where(k => !original.Contains(k)).ToArray()) learned.Remove(id);
            }
        });
        WithMod("Sagittaeri.InputTools", "input-directions", mod =>
        {
            var api = Helper.ModRegistry.GetApi(mod.ModManifest.UniqueID);
            return api != null && Call(api, "IsMoveUpButton", SButton.DPadUp) is true &&
                Call(api, "IsMoveRightButton", SButton.DPadUp) is false &&
                Call(api, "IsMoveRightButton", SButton.DPadRight) is true;
        });
        WithMod("Fiorbeth.ToolSmartSwitch", "toolbar-tools", mod =>
        {
            var tools = (Dictionary<int,Tool>)AccessTools.Method(mod.GetType(), "GetTools")
                .Invoke(null, new object[] { Game1.player })!;
            var items = Game1.player.Items;
            return tools.Count > 0 && tools.Count == items.Take(12).OfType<Tool>().Count() &&
                tools.All(pair => pair.Key is >= 0 and < 12 && ReferenceEquals(items[pair.Key], pair.Value));
        });
        WithMod("Snake.WeaponStats", "weapon-stats", mod =>
        {
            var tool = (MeleeWeapon)ItemRegistry.Create("(W)0");
            var method = AccessTools.Method(mod.GetType(), "GetWeaponStats");
            float Dps(int damage)
            {
                tool.minDamage.Value = tool.maxDamage.Value = damage;
                var stats = method.Invoke(null, new object[] { tool })!;
                return (float)AccessTools.Field(stats.GetType(), "DPS").GetValue(stats)!;
            }
            float a = Dps(10), b = Dps(20);
            return float.IsFinite(b) && a > 0 && b > a;
        });
        WithMod("Factknowhow.IFramesInMines", "mine-invincibility", mod =>
        {
            // Send the original callback an isolated farmer and synthetic map.
            // Do not perform a game warp or change the active player's timers.
            var player = new Farmer();
            var location = new GameLocation();
            var mapName = (Netcode.NetString)AccessTools.Field(typeof(GameLocation), "name").GetValue(location)!;
            mapName.Value = "UndergroundMine226";
            var ctor = AccessTools.Constructor(typeof(WarpedEventArgs),
                new[] { typeof(Farmer), typeof(GameLocation), typeof(GameLocation) });
            player.temporarilyInvincible = false;
            player.currentTemporaryInvincibilityDuration = 0;
            Call(mod, "OnWarped", null, ctor.Invoke(new object[] { player, location, location }));
            if (player.temporarilyInvincible) return false;
            Call(mod, "OnWarped", null, ctor.Invoke(new object[] { player, Game1.currentLocation, location }));
            return player.temporarilyInvincible && player.currentTemporaryInvincibilityDuration == 1500;
        });

        // Resolve mod-owned asset schemas at runtime so the probe does not
        // depend on or redistribute any third-party DLLs.
        IDictionary TypedAsset(string key, Type value)
        {
            var type = typeof(Dictionary<,>).MakeGenericType(typeof(string), value);
            var load = typeof(IGameContentHelper).GetMethod("Load", new[] { typeof(string) })!;
            return (IDictionary)load.MakeGenericMethod(type).Invoke(Helper.GameContent, new object[] { key })!;
        }
        static object? Prop(object obj, string name) => AccessTools.Property(obj.GetType(), name).GetValue(obj);
        WithMod("MindMeltMax.MapBuildings", "cabin-definition", mod =>
        {
            var list = typeof(List<>).MakeGenericType(TypeOf(mod, "MapBuildings.MapBuilding"));
            var rules = TypedAsset("MindMeltMax.MapBuildings/Buildings", list);
            return rules["MindMeltMax.MapBuildings"] is IList buildings && buildings.Cast<object>().Any(b =>
                Prop(b, "Location") is "Farm" && Prop(b, "Building") is "Cabin" &&
                Prop(b, "X") is 58 && Prop(b, "Y") is 23);
        });
        WithMod("rokugin.extramapactions", "fireplace-rule", mod =>
        {
            var rules = TypedAsset("rokugin.EMA/FireplaceConditions",
                TypeOf(mod, "ExtraMapActions.Models.FireplaceConditionsModel"));
            return rules["AlwaysOn"] is object rule && Prop(rule, "Condition") is "true" &&
                Prop(rule, "UsePlayerState") is false;
        });
        WithMod("BarleyZP.MushroomLogFramework", "mushroom-outputs", mod =>
        {
            var rules = TypedAsset("BarleyZP.MushroomLogFramework/ProduceRules",
                TypeOf(mod, "MushroomLogFramework.MushroomLogData"));
            if (rules["(BC)MushroomLog"] is not object rule ||
                Prop(rule, "DefaultTreeOutputs") is not IList outputs) return false;
            var ids = outputs.Cast<object>().Select(v => Prop(v, "ItemId") as string).ToHashSet();
            return ids.Contains("(O)422") && ids.Contains("(O)420") && ids.Contains("(O)404");
        });

        // Isolated rule-level checks. These deliberately avoid opening modal
        // interfaces, adding items, advancing time or generating a live mine.
        static object? Invoke(Type owner, string name, params object?[] args) =>
            AccessTools.Method(owner, name).Invoke(null, args);

        check("JohnPeters.RedGreenRecolor", "bar-colors", () =>
            Utility.getRedToGreenLerpColor(0f) == new Color(255, 200, 0) &&
            Utility.getRedToGreenLerpColor(.5f) == new Color(200, 100, 100) &&
            Utility.getRedToGreenLerpColor(1f) == new Color(0, 0, 200));
        WithMod("S1mmyy.AutoTrash", "trash-filter", mod =>
        {
            var property = AccessTools.Property(mod.GetType(), "DeleteItems");
            var before = property.GetValue(mod);
            try
            {
                property.SetValue(mod, new List<string> { "388" });
                return Call(mod, "CheckItem", ItemRegistry.Create("(O)388")) is true &&
                    Call(mod, "CheckItem", ItemRegistry.Create("(O)390")) is false;
            }
            finally { property.SetValue(mod, before); }
        });
        WithMod("mistyspring.IridiumScytheGinger", "ginger-tile-range", mod =>
        {
            if (Invoke(mod.GetType(), "GetAdjacentTiles", 3, 7) is not List<Vector2> tiles) return false;
            return tiles.Count == 25 && tiles.Distinct().Count() == 25 &&
                tiles.All(v => v.X >= 1 && v.X <= 5 && v.Y >= 5 && v.Y <= 9);
        });
        WithMod("mistanervous.HopperCollector", "machine-scan", mod =>
            Invoke(mod.GetType(), "IsMachine", ItemRegistry.Create("(BC)13")) is true &&
            Invoke(mod.GetType(), "IsMachine", ItemRegistry.Create("(O)710")) is true &&
            Invoke(mod.GetType(), "IsMachine", ItemRegistry.Create("(O)388")) is false &&
            Invoke(mod.GetType(), "IsCoal", ItemRegistry.Create("(O)382")) is true);
        WithMod("Goldenrevolver.CrabPotQuality", "bait-limits", mod =>
        {
            var logic = TypeOf(mod, "CrabPotQuality.CrabPotQualityLogic");
            float Chance(bool on, float percent) =>
                (float)Invoke(logic, "EvaluateBaitDoubleItemAmountChanceConfig", on, percent)!;
            float Quality(bool on, float multiplier) =>
                (float)Invoke(logic, "EvaluateBaitQualifyModifierConfig", on, multiplier)!;
            return Chance(false, 50) == 0 && Chance(true, 25) == .25f && Chance(true, 110) == 1 &&
                Quality(false, 3) == 1 && Quality(true, -1) == 0 && Quality(true, 2) == 2;
        });
        WithMod("JohnPeters.SnowCrab", "frozen-exclusions", mod =>
            Call(mod, "GetMineLevel", "UndergroundMine59") is 59 &&
            Call(mod, "GetMineLevel", "Quarry") is 0 &&
            new [] { 40, 50, 60, 70, 80, 226 }
                .All(floor => Call(mod, "IsFrozenLevelWithMonsters", "UndergroundMine" + floor) is false));
        WithMod("Slash215.readersdigest", "cooking-week", mod =>
        {
            var weeks = Read<Dictionary<string,string>>("Data/TV/CookingChannel");
            return Call(mod, "getRecipeName", 2) as string == weeks["2"].Split('/')[0] &&
                Call(mod, "getRecipeName", -1) as string == weeks["1"].Split('/')[0];
        });
        WithMod("glimmerDev.SleepWarning", "warning-times", mod =>
        {
            int Forward(int time) => (int)Invoke(mod.GetType(), "ConvertTimeValue", time)!;
            int Inverse(int time) => (int)Invoke(mod.GetType(), "ReverseConvertTime", time)!;
            return Forward(-1) == -1 && Forward(0) == 600 && Forward(37) == 2430 &&
                Forward(40) == 2600 && Inverse(500) == 0 && Inverse(2430) == 37 &&
                Enumerable.Range(0, 41).All(i => Inverse(Forward(i)) == i);
        });
        WithMod("Candidus42.GoToBed", "bedtime-rounding", mod =>
        {
            var type = TypeOf(mod, "GoToBed.Framework.SpouseBedTimeVerifier");
            return Invoke(type, "NormalizeTime", 2167) is 2210 &&
                Invoke(type, "NormalizeTime", 2359) is 2350 &&
                Invoke(type, "NormalizeTime", 2033) is 2030;
        });
        WithMod("dJustLuckMod", "fortune-display", mod =>
        {
            var hud = AccessTools.Field(mod.GetType(), "luckHUD").GetValue(mod)!;
            return Call(hud, "GetFortuneColor", -.08d) is Color bad && bad == new Color(204, 102, 102) &&
                Call(hud, "GetFortuneColor", 0d) is Color neutral && neutral == Color.White &&
                Call(hud, "GetFortuneColor", .08d) is Color good && good == new Color(130, 190, 145) &&
                Call(hud, "GetFortuneScore", Game1.player) is double score && score == Game1.player.DailyLuck;
        });
        WithMod("Esca.TransparencySettings", "opacity-transition", mod =>
        {
            var type = TypeOf(mod, "TransparencySettings.CacheManager");
            var values = (IDictionary)AccessTools.Field(type, "alphas").GetValue(null)!;
            var scratch = new object();
            float Alpha(float change) => (float)Invoke(type, "GetAlpha", scratch, change, .25f)!;
            try { return Alpha(-.5f) == .5f && Alpha(-.5f) == .25f && Alpha(.25f) == .5f && Alpha(1f) == 1; }
            finally { values.Remove(scratch); }
        });
        WithMod("MindMeltMax.SAML", "widget-bounds", mod =>
        {
            var type = TypeOf(mod, "SAML.Utilities.Extensions.RectangleExtensions");
            var hit = new object?[] { new Rectangle(7,4,10,8), new Rectangle(9,9,3,3), Vector2.Zero };
            var miss = new object?[] { hit[0], new Rectangle(17,4,3,3), Vector2.One };
            return Invoke(type, "Intersects", hit) is true && hit[2] is Vector2 point && point == new Vector2(2,5) &&
                Invoke(type, "Intersects", miss) is false && miss[2] is Vector2 empty && empty == Vector2.Zero;
        });
        WithMod("violetlizabet.MigrateDGAItems", "tree-migration", mod =>
        {
            var first = DataLoader.FruitTrees(Game1.content).Keys.First();
            return Call(mod, "getBestFruitTreeGuess", first) as string == first &&
                Call(mod, "getBestFruitTreeGuess", "StarDuo.Matrix/NoSuchTree") is "-1";
        });
        WithMod("mizzion.stardewlocations", "unknown-map-label", mod =>
            Call(mod, "getLocationName", "StarDuo.Matrix.Unmapped", Game1.currentLocation) is string label &&
            label.EndsWith(Game1.currentLocation.Name, StringComparison.Ordinal));
        WithMod("net.briankendall.SwitchControls", "gamepad-swap", mod =>
        {
            var hook = TypeOf(mod, "SwitchControls.ObjectPatches");
            var input = new StardewValley.InputState();
            var field = AccessTools.Field(input.GetType(), "_currentGamepadState");
            var buttons = Microsoft.Xna.Framework.Input.Buttons.A | Microsoft.Xna.Framework.Input.Buttons.X;
            field.SetValue(input, new Microsoft.Xna.Framework.Input.GamePadState(
                Vector2.Zero, Vector2.Zero, 0, 0, buttons));
            Invoke(hook, "UpdateStates_postfix", input);
            return field.GetValue(input) is Microsoft.Xna.Framework.Input.GamePadState state &&
                state.IsButtonUp(Microsoft.Xna.Framework.Input.Buttons.A) &&
                state.IsButtonDown(Microsoft.Xna.Framework.Input.Buttons.B) &&
                state.IsButtonDown(Microsoft.Xna.Framework.Input.Buttons.X);
        });
        CheckOceanExtra(check);
    }
}
