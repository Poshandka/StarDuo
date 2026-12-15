using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Crops;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // These probes exercise the copy of each assembly loaded by SMAPI. A successful
    // rule or API call only covers that operation, not the entire mod or its UI.
    private void CheckOrchardBehaviors(Action<string,string,Func<bool>> check)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static object Member(object owner, string name)
        {
            var type = owner as Type ?? owner.GetType();
            object? target = owner is Type ? null : owner;
            return type.GetField(name, flags)?.GetValue(target) ?? type.GetProperty(name, flags)?.GetValue(target)
                ?? throw new MissingMemberException(type.FullName, name);
        }
        static object? Call(object owner, string name, params object?[] args)
        {
            var type = owner as Type ?? owner.GetType();
            var method = type.GetMethods(flags).Single(m => m.Name == name && !m.ContainsGenericParameters &&
                m.GetParameters().Length == args.Length && m.GetParameters().Select((p, i) =>
                    args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(matches => matches));
            return method.Invoke(method.IsStatic ? null : owner, args);
        }
        static object New(Type type, params object?[] args) =>
            Activator.CreateInstance(type, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, args, null)!;
        static Type Local(object mod, string type) => mod.GetType().Assembly.GetType(type, true)!;
        void Test(string id, string scenario, Func<object, bool> run) =>
            check(id, scenario, () => Helper.ModRegistry.Get(id) is { } info && run(Member(info, "Mod")));

        Test("Pathoschild.Automate", "tracked-stack-take", mod =>
        {
            var item = ItemRegistry.Create("(O)24", 9, 2);
            var tracked = New(Local(mod, "Pathoschild.Stardew.Automate.TrackedItem"), item);
            return Call(tracked, "Take", 3) is Item portion && portion.QualifiedItemId == "(O)24" &&
                portion.Stack == 3 && portion.Quality == 2 && item.Stack == 6 && Member(tracked, "Count") is 6 &&
                Call(tracked, "Take", 0) == null && item.Stack == 6;
        });
        Test("Pathoschild.ChestsAnywhere", "chest-player-inventory", mod =>
        {
            // Keep the chest off-map. Verify the mod exposes the actual player inventory.
            var chest = new Chest(true);
            var source = chest.GetItemsForPlayer(Game1.player.UniqueMultiplayerID);
            source.Add(ItemRegistry.Create("(O)388", 4));
            var factory = Member(mod, "ChestFactory");
            if (Call(factory, "GetChestInventory", chest) is not IList<Item> view ||
                view.Count != 1 || view[0].QualifiedItemId != "(O)388" || view[0].Stack != 4) return false;
            view[0].Stack--;
            return source[0].Stack == 3 && Call(factory, "GetChestInventory", new Chest(true)) is IList<Item> {Count:0};
        });
        Test("Pathoschild.TractorMod", "tractor-range", mod =>
        {
            var manager = Member(mod, "TractorManager");
            var center = new Vector2(17, 22);
            var tiles = ((IEnumerable<Vector2>)Call(manager, "GetTileGrid", center, 1)!).ToArray();
            return tiles.Length == 9 && tiles.ToHashSet().SetEquals(
                from x in Enumerable.Range(16,3) from y in Enumerable.Range(21,3) select new Vector2(x, y));
        });
        Test("Pathoschild.LookupAnything", "crop-from-harvest", mod =>
        {
            var helper = Member(mod, "GameHelper");
            return Call(helper, "GetCropDataByHarvestItem", "24") is CropData crop && crop.HarvestItemId == "24" &&
                Call(helper, "GetCropDataByHarvestItem", "StarDuoQA.NoSuchHarvest") == null;
        });
        Test("Pathoschild.ContentPatcher", "patch-day-token", mod =>
        {
            // Use the parser behind the public API, without advertising a new
            // dependency in the test manifest or registering a persistent patch.
            var tokenString = Call(mod, "ParseTokenStringForApi", ModManifest, "day={{Day}}",
                new SemanticVersion(2, 1, 0), Array.Empty<string>())!;
            Call(tokenString, "UpdateContext");
            return Member(tokenString, "IsValid") is true && Member(tokenString, "IsReady") is true &&
                (string)Member(tokenString, "Value") == $"day={Game1.dayOfMonth}";
        });
        Test("Annosz.UiInfoSuite2", "harvest-preview", mod =>
        {
            var tools = Local(mod, "UIInfoSuite2.Infrastructure.Tools");
            return Call(tools, "GetHarvest", ItemRegistry.Create("(O)472")) is Item crop &&
                crop.QualifiedItemId == "(O)24" && Call(tools, "GetHarvest", ItemRegistry.Create("(O)770")) == null;
        });
        Test("Bouhm.NPCMapLocations", "map-mine-boundary", mod =>
        {
            var locations = New(Local(mod, "Bouhm.Shared.Locations.LocationUtil"), Monitor);
            return Call(locations, "GetLocationNameFromLevel", "UndergroundMine120") is "Mine" &&
                Call(locations, "GetLocationNameFromLevel", "UndergroundMine121") is "SkullCave" &&
                Call(locations, "GetLocationNameFromLevel", "UndergroundMine77377") is "Mine" &&
                Call(locations, "GetLocationNameFromLevel", "Caldera") is "VolcanoDungeon0";
        });
        Test("Cherry.ExpandedPreconditionsUtility", "house-level-condition", mod =>
        {
            var checker = New(Local(mod, "ExpandedPreconditionsUtility.Framework.ConditionChecker"),
                Helper, Monitor, false, ModManifest.UniqueID);
            var level = Game1.player.HouseUpgradeLevel;
            bool Accepts(int n) => Call(checker, "CheckFarmHouseUpgrade", (object)new[]{"house",n.ToString()}) is true;
            return Accepts(level) && !Accepts(level + 1);
        });
        Test("Cherry.ShopTileFramework", "shop-object-key", mod =>
            Call(Local(mod, "ShopTileFramework.Framework.Utility.ItemsUtil"), "GetItemIdByName",
                "Parsnip", "Object") is "(O)24");
        Test("CJBok.CheatsMenu", "skill-xp-boundary", mod =>
        {
            var skills = New(Local(mod, "CJBCheatsMenu.Framework.Cheats.Skills.SkillsCheat"));
            return Call(skills, "GetExperiencePoints", 0) is 100 &&
                Call(skills, "GetExperiencePoints", 9) is 5000 && Call(skills, "GetExperiencePoints", 10) is 0;
        });
        Test("CJBok.ItemSpawner", "spawner-catalog", mod =>
        {
            // Stop after the first three real spawnable items, not a whitelist
            // of data IDs from the game. Never add them to the player's bag.
            var ids = new HashSet<string>();
            foreach (var candidate in ((IEnumerable)Call(mod, "GetSpawnableItems")!).Cast<object>().Take(12))
            {
                if (Member(candidate, "Item") is not Item item || string.IsNullOrEmpty(item.QualifiedItemId) ||
                    ItemRegistry.Create(item.QualifiedItemId, allowNull: true)?.QualifiedItemId != item.QualifiedItemId)
                    return false;
                if (ids.Add(item.QualifiedItemId) && ids.Count == 3) return true;
            }
            return false;
        });
        Test("DIGUS.MailFrameworkMod", "paid-reply-cost", mod =>
        {
            var controller = Local(mod,"MailFrameworkMod.ReplyController");
            return Call(controller, "GetCostString", 0) is "" &&
                Call(controller, "GetCostString", 237) is string price && price.Contains("237");
        });
        Test("JoXW.GiftTasteHelper", "gift-database", mod =>
        {
            // The base in-memory database does not write a save-specific file.
            var db = New(Local(mod,"GiftTasteHelper.Framework.GiftDatabase"), Helper);
            var love = Enum.ToObject(Local(mod,"GiftTasteHelper.Framework.GiftTaste"), 0);
            return Call(db, "AddGift", "Abigail", "66", love) is true &&
                Call(db, "ContainsGift", "Abigail", "66", love) is true &&
                Call(db, "ContainsGift", "Abigail", "24", love) is false;
        });
        Test("Esca.FarmTypeManager", "stone-durability", mod =>
        {
            var utility = Local(mod, "FarmTypeManager.ModEntry+Utility");
            return Call(utility, "GetDefaultDurability", "343") is 1 &&
                Call(utility, "GetDefaultDurability", "StarDuoQA.NoSuchStone") == null;
        });
        Test("Nook.DynamicShader", "shader-object-anchor", mod =>
        {
            var coords = Local(mod,"DynamicShader.Core.Utils.CoordinateHelper");
            return Call(coords, "CalculateObjectCenter", 5, 8, 3, 2) is Vector2 center &&
                Call(coords, "CalculateObjectBottomCenter", 5, 8, 3, 2) is Vector2 foot &&
                center == new Vector2(416, 576) && foot == new Vector2(416, 640);
        });
        Test("phuicmt.SDVRadiance", "radiance-composite-layers", mod =>
        {
            var layers = Local(mod, "SDVRadiance.MapLayers");
            int Rank(string name) => (int)Call(layers, "CompositeRank", name)!;
            int back = Rank("Back"), building = Rank("Buildings"), front = Rank("Front");
            return back >= 0 && back < building && building < front &&
                front < Rank("AlwaysFront") && Rank("Paths") < 0;
        });
        Test("ACharles.DialogueUnboxed", "dialogue-answer-keys", mod =>
        {
            var choices = Local(mod,"DialogueUnboxed.Runtime.ChoicePresentation");
            var yes = new Response("yes","同意");
            var no = new Response("NO","拒绝");
            return Call(choices, "IsYes", yes) is true && Call(choices, "IsYes", no) is false &&
                Call(choices, "IsNo", no) is true && Call(choices, "IsNo", yes) is false;
        });
        Test("SkullCavernElevator", "cavern-first-ladder", mod =>
            Call(mod, "ShouldShowFirstLadder", 120) is false && Call(mod, "ShouldShowFirstLadder", 121) is true &&
            Call(mod, "ShouldShowFirstLadder", 122) is false);
        Test("shekurika.WaterFish", "visible-fish-hours", mod =>
        {
            var times = new List<Tuple<int,int>> { Tuple.Create(600,900), Tuple.Create(1800,2200) };
            var weather = Enum.ToObject(Local(mod,"showFishInWater.WeatherCondition"), 0);
            var fish = New(Local(mod,"showFishInWater.Fish"), 128, "Pufferfish", times, weather, 1f, 0);
            bool At(int n) => Call(fish, "CanSpawnAt", n) is true;
            return !At(550) && At(600) && !At(900) && !At(1200) && At(2110) && !At(2200);
        });
        Test("ZeroMeters.SAAT.API", "audio-format-dispatch", mod =>
        {
            var parser = Local(mod, "SAAT.API.Utilities");
            return Convert.ToInt32(Call(parser, "ParseAudioExtension", "river.WAV")) == 0 &&
                Convert.ToInt32(Call(parser, "ParseAudioExtension", "river.ogg")) == 1;
        });
        Test("spacechase0.JsonAssets", "localized-item-fallback", mod =>
        {
            var ext = Local(mod,"JsonAssets.Framework.InternalExtensions");
            var text = new Dictionary<string,string>();
            string? Value() => Call(ext, "GetLocalized", "base", text) as string;
            if (Value() != "base") return false;
            text["default"] = "fallback";
            if (Value() != "fallback") return false;
            text[LocalizedContentManager.CurrentLanguageCode.ToString()] = "local";
            return Value() == "local";
        });
        Test("spacechase0.GenericModConfigMenu", "bool-option-commit", mod =>
        {
            // An isolated manager avoids touching any user's registered settings.
            var manager = New(Local(mod, "GenericModConfigMenu.Framework.ModConfigManager"));
            Action<IManifest> unused = _ => {};
            var api = New(Local(mod, "GenericModConfigMenu.Framework.Api"), ModManifest, manager,
                unused, unused, (Action<string>)(_ => {}));
            bool setting = false;
            Call(api, "Register", ModManifest, (Action)(() => setting = false), (Action)(() => {}), false);
            try
            {
                Call(api, "AddBoolOption", ModManifest, (Func<bool>)(() => setting),
                    (Action<bool>)(v => setting = v), (Func<string>)(() => "Probe"),
                    (Func<string>)(() => "Test option"), "probe");
                var config = Call(manager, "Get", ModManifest, true)!;
                var option = ((IEnumerable)Call(config, "GetAllOptions")!).Cast<object>().Single();
                Call(option, "BeforeMenuOpened");
                Call(option, "set_Value", true);
                if (setting || Member(option, "Value") is not true) return false;
                Call(option, "BeforeSave");
                if (!setting) return false;
                ((Action)Member(config, "Reset"))();
                Call(option, "AfterReset");
                return !setting && Member(option, "Value") is false;
            }
            finally { Call(api, "Unregister", ModManifest); }
        });
        Test("Esca.CustomNPCExclusions", "npc-filter-list", mod =>
        {
            // GameContent.Load may return distinct dictionary instances for the
            // test mod and the consumer. Supply a test-only content edit through
            // SMAPI and exercise the mod's real loader, parser and matcher.
            var parser = Local(mod, "CustomNPCExclusions.DataHelper");
            var asset = mod.GetType().GetProperty("AssetName", flags)!;
            var previous = (string)asset.GetValue(null)!;
            const string path = "Mods/StarDuoQA.SceneCheck/NpcExclusions";
            const string probe = "StarDuoQA.NoSuchVillager";
            bool edited = false;
            void Edit(object? sender, StardewModdingAPI.Events.AssetRequestedEventArgs e)
            {
                if (!e.NameWithoutLocale.IsEquivalentTo(path)) return;
                e.Edit(data =>
                {
                    data.AsDictionary<string, string>().Data.Add(probe, "Calendar, Greetings/IslandVisit");
                    edited = true;
                });
            }
            bool Found(string tag) =>
                Call(parser, "GetNPCsWithExclusions", (object)new[]{tag}) is HashSet<string> set && set.Contains(probe);
            Helper.Events.Content.AssetRequested += Edit;
            try
            {
                asset.SetValue(null, path);
                return Call(parser, "GetAllExclusions") is Dictionary<string,List<string>> data && edited &&
                    data.TryGetValue(probe, out var values) &&
                    values.SequenceEqual(new[]{"Calendar","Greetings","IslandVisit"}) &&
                    Found("calendar") && Found("IslandVisit") && !Found("OtherTag");
            }
            finally
            {
                asset.SetValue(null, previous);
                Helper.Events.Content.AssetRequested -= Edit;
                Helper.GameContent.InvalidateCache(path);
            }
        });
        Test("ZeroMeters.SAAT.Mod", "audio-controls-toggle", mod =>
        {
            // Toggle the real audio-debug input handler only for this synchronous
            // check. No playlist, player library or audio playback is changed.
            bool Enabled() => (bool)Member(mod, "DebugMode");
            void Toggle(bool value) => Call(mod, "EnableDebug", "audiodebug", new[]{value.ToString()});
            bool previous = Enabled();
            try
            {
                Toggle(!previous);
                if (Enabled() == previous) return false;
                Toggle(previous);
                return Enabled() == previous;
            }
            finally { if (Enabled() != previous) Toggle(previous); }
        });
        Test("PeacefulEnd.FashionSense", "outfit-pack-texture", mod =>
        {
            var textures = Member(mod.GetType(), "textureManager");
            var models = ((IEnumerable)Call(textures, "GetAllAppearanceModels")!).Cast<object>();
            return models.Any(m => Member(m,"Owner") is string owner &&
                owner.Equals("Fishbloc.GrianFashion", StringComparison.OrdinalIgnoreCase) &&
                Member(m,"Texture") is Microsoft.Xna.Framework.Graphics.Texture2D {IsDisposed:false,Width:>0,Height:>0});
        });
        Test("FlashShifter.SVECode", "sve-special-order-events", mod =>
            Call(Local(mod, "StardewValleyExpanded.AddSpecialOrdersAfterEvents"), "ParseEventsString",
                "101,  205 300,415") is List<string> events && events.SequenceEqual(new[]{"101","205","300","415"}));

        Test("spacechase0.SpaceCore", "craft-mixed-stacks", mod =>
        {
            var matcher = New(Local(mod,"SpaceCore.CustomCraftingRecipe+ItemIngredientMatcher"), "(O)388", 5);
            var wood = ItemRegistry.Create("(O)388", 3);
            var bag = new List<Item> { wood, ItemRegistry.Create("(O)390", 20), ItemRegistry.Create("(O)388", 4) };
            if (Call(matcher, "GetAmountInList", bag) is not 7) return false;
            wood.Stack = 1;
            return Call(matcher, "GetAmountInList", bag) is 5 && bag[1].Stack == 20;
        });
        Test("Platonymous.Toolkit", "texture-color-product", mod =>
            Call(Local(mod,"PyTKLite.PyTextures"), "multiplyWith",
                new Color(200,128,55,112), new Color(255,128,0,3)) is Color color &&
            color == new Color(200,64,0,112));
        Test("Exblosis.LetsMoveIt", "move-target-tile", mod =>
        {
            // Exercise target acquisition on a detached map. No object is
            // inserted into the farm and no movement sound or save is emitted.
            var map = new GameLocation();
            var tile = new Vector2(7, 9);
            var chest = new Chest(true) { TileLocation = tile };
            map.objects.Add(tile, chest);
            var target = Call(Local(mod, "LetsMoveIt.TargetData.Target"), "Get", map, tile, new Point(480,608));
            return target != null && ReferenceEquals(Member(target, "TargetObject"), chest) &&
                ReferenceEquals(Member(target, "TargetLocation"), map) && (Vector2)Member(target, "TilePosition") == tile;
        });
        Test("DoubleZ.VirtualKeyboard", "keyboard-hit-debounce", mod =>
        {
            // Exercise hit testing without dispatching a key to the live game.
            var last = mod.GetType().GetField("LastPressTick", flags)!;
            var previous = last.GetValue(mod);
            try
            {
                var rect = new Rectangle(40, 20, 64, 64);
                last.SetValue(mod, Game1.ticks - 7);
                bool Press(Vector2 cursor) => Call(mod, "ShouldTrigger", rect, cursor) is true;
                return !Press(new Vector2(104, 40)) && Press(new Vector2(70, 40)) && !Press(new Vector2(70, 40));
            }
            finally { last.SetValue(mod, previous); }
        });
        Test("bcmpinc.StardewHack", "patch-getter-instruction", mod =>
            Call(Local(mod, "StardewHack.Instructions"), "Callvirt_get", typeof(Item), "Stack")
                is HarmonyLib.CodeInstruction operation && operation.opcode == System.Reflection.Emit.OpCodes.Callvirt &&
                operation.operand is MethodInfo getter && getter.Name == "get_Stack" &&
                getter.Invoke(ItemRegistry.Create("(O)388", 8), null) is 8);
        Test("DewMods.StardewValleyMods.SkipFishingMinigame", "rod-auto-hook", mod =>
        {
            // Use a disposable rod only. The optional sound cues emitted by
            // these native handlers are not treated as evidence of a catch.
            var rod = new StardewValley.Tools.FishingRod();
            bool Hooked() => rod.enchantments.Any(e => e.GetType().Name == "AutoHookEnchantment");
            if (Hooked()) return false;
            Call(mod, "ApplyAutoHookEnchantment", rod);
            if (!Hooked()) return false;
            Call(mod, "RemoveAutoHookEnchantment", rod);
            return !Hooked() && rod.enchantments.Count == 0;
        });
    }
}
