using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.GameData.Crops;
using Microsoft.Xna.Framework.Input;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Intercept the jump key on a detached dialogue without ever warping.
    private sealed class FieldQuestion : DialogueBox
    {
        public Keys? Pressed;
        public FieldQuestion() : base(0, 0, 800, 320) {}
        public override void receiveKeyPress(Keys key) => Pressed = key;
    }

    // Checks run once per phase on the game thread. Use detached entities,
    // restore transient fixtures synchronously and never write config files.
    private void CheckOrchardFieldBehaviors(Action<string,string,Func<bool>> check)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static object New(Type t, params object?[] args) =>
            Activator.CreateInstance(t, flags, null, args, null)!;
        static Type Local(object mod, string name) => mod.GetType().Assembly.GetType(name, true)!;
        static object Member(object owner, string name)
        {
            var type = owner as Type ?? owner.GetType();
            object? target = owner is Type ? null : owner;
            return type.GetField(name, flags)?.GetValue(target) ?? type.GetProperty(name, flags)?.GetValue(target)
                ?? throw new MissingMemberException(type.FullName, name);
        }
        static void Set(object owner, string name, object? value)
        {
            var type = owner as Type ?? owner.GetType();
            object? target = owner is Type ? null : owner;
            if (type.GetField(name, flags) is { } field) field.SetValue(target, value);
            else type.GetProperty(name, flags)!.SetValue(target, value);
        }
        static object? Call(object owner, string name, params object?[] args)
        {
            var type = owner as Type ?? owner.GetType();
            var method = type.GetMethods(flags).Single(m => m.Name == name && !m.ContainsGenericParameters &&
                m.GetParameters().Length == args.Length && m.GetParameters().Select((p, i) =>
                {
                    Type expected = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
                    return args[i] == null || expected.IsInstanceOfType(args[i]);
                }).All(ok => ok));
            return method.Invoke(method.IsStatic ? null : owner, args);
        }
        static bool Temporary(object owner, string name, object replacement, Func<bool> run)
        {
            object original = Member(owner, name);
            try { Set(owner, name, replacement); return run(); }
            finally { Set(owner, name, original); }
        }
        static FieldQuestion Question()
        {
            float alpha = Game1.mouseCursorTransparency;
            try { return new FieldQuestion(); }
            finally { Game1.mouseCursorTransparency = alpha; }
        }
        static MenuChangedEventArgs Menu(IClickableMenu? menu) =>
            (MenuChangedEventArgs)New(typeof(MenuChangedEventArgs), null, menu);
        static SObject Obj(string id, int count = 1) => (SObject)ItemRegistry.Create("(O)" + id, count);
        void Test(string id, string scenario, Func<object,bool> run) =>
            check(id, scenario, () => Helper.ModRegistry.Get(id) is { } info && run(Member(info, "Mod")));

        Test("Zamiel.AlwaysOrganizeChests", "chest-auto-consolidate", mod =>
        {
            var chest = new Chest(true);
            chest.Items.Add(Obj("388", 4));
            chest.Items.Add(Obj("390", 5));
            chest.Items.Add(Obj("388", 3));
            var change = New(typeof(ChestInventoryChangedEventArgs), chest, new GameLocation(),
                Array.Empty<Item>(), Array.Empty<Item>(), Array.Empty<ItemStackSizeChange>());
            return Temporary(mod, "organizedOnTick", Game1.ticks - 3, () =>
            {
                Call(mod, "OnChestInventoryChanged", null, change);
                if (chest.Items.Single(i => i?.ItemId == "388").Stack != 7 ||
                    chest.Items.Single(i => i?.ItemId == "390").Stack != 5) return false;
                chest.Items.Add(Obj("388"));
                Call(mod, "OnChestInventoryChanged", null, change);
                return chest.Items.Count(i => i?.ItemId == "388") == 2;
            });
        });
        Test("NFN.ANIMOBS", "observe-farm-animals", mod =>
        {
            var farm = new Farm();
            if (Call(mod, "GetAnimals", farm) != null) return false;
            var first = new FarmAnimal();
            var second = new FarmAnimal();
            farm.animals.Add(51, first);
            farm.animals.Add(52, second);
            return Call(mod, "GetAnimals", farm) is List<FarmAnimal> list &&
                list.Count == 2 && list.Contains(first) && list.Contains(second);
        });
        Test("Gaphodil.BetterJukebox", "jukebox-exceptions", mod =>
        {
            var tracks = new List<string>{"WizardSong", "50s", "libraryTheme"};
            Call(Local(mod,"Gaphodil.BetterJukebox.Framework.BetterJukeboxHelper"), "FilterTracksFromList",
                tracks, 0, "WizardSong, 50s", "50s");
            return tracks.SequenceEqual(new[]{"50s","libraryTheme"});
        });
        Test("Tocseoj.BigCropBonus", "giant-pumpkin-bonus", mod =>
        {
            var crops = New(Local(mod, "Tocseoj.Stardew.BigCropBonus.BigCropList"));
            var counts = (Dictionary<string,int>)Member(crops, "cropCounts");
            counts.Clear();
            counts.Add("(O)276", 2);
            return Call(crops, "GetCount", Obj("276")) is 2 &&
                Call(crops, "GetCount", Obj("373")) is 2 && Call(crops, "GetCount", Obj("24")) is 0;
        });
        Test("ern.birthdayquest", "quest-birthday-calendar", mod =>
        {
            var dates = (Dictionary<(Season,int),Dictionary<string,string>>)Call(mod, "GetAllBirthdays")!;
            return dates.TryGetValue((Season.Fall,13), out var people) &&
                people.TryGetValue("Abigail", out var name) && !string.IsNullOrWhiteSpace(name) &&
                dates.Count(day => day.Value.ContainsKey("Abigail")) == 1;
        });
        Test("TheMightyAmondee.CustomTokens", "child-token-validation", mod =>
        {
            var token = New(Local(mod, "CustomTokens.ChildTokens"));
            bool Valid(string text, bool expected)
            {
                object?[] args = {text, null};
                return Call(token, "TryValidateInput", args) is bool accepted && accepted == expected &&
                    args[1] is string error && string.IsNullOrEmpty(error) == expected;
            }
            return Valid("player=local|childindex=1|daysold", true) &&
                Valid("player=host|childindex=a|daysold", false) && Valid("player=host|childindex=1|bad", false);
        });
        Test("MindMeltMax.EasyIslandPuzzle", "island-crystal-reset", mod =>
        {
            var sequence = (Queue<Vector2>)Member(mod, "Sequence");
            if (sequence.Count != 0 || (Vector2)Member(mod, "Next") != Vector2.Zero) return false;
            try
            {
                sequence.Enqueue(new Vector2(8, 6));
                Set(mod, "Next", new Vector2(6, 9));
                Call(mod, "resetPuzzlePostfix");
                return sequence.Count == 0 && (Vector2)Member(mod, "Next") == Vector2.Zero;
            }
            finally { sequence.Clear(); Set(mod, "Next", Vector2.Zero); }
        });
        Test("Zamiel.EatDrinkFromInventory", "bag-consume-count", mod =>
        {
            var food = Obj("24", 3);
            food.Quality = 2;
            Call(mod, "DecrementStack", food);
            if (food.Stack != 2) return false;
            Call(mod, "DecrementStack", food);
            return food.Stack == 1 && food.Quality == 2;
        });
        Test("Poplinp.FairyRingHelper", "fairy-risk-table", mod =>
        {
            var settings = Member(mod, "Config");
            var rates = (Dictionary<string,double>)Call(mod, "BuildDebuffTable")!;
            return Math.Abs(rates.Values.Sum() - 1d) < 0.00001 &&
                rates["combust"] == 0.005d && rates["none"] > 0 &&
                rates.GetValueOrDefault("death") == ((bool)Member(settings,"AllowDeath") ? 0.005d : 0d) &&
                rates.GetValueOrDefault("19") == ((bool)Member(settings,"AllowDebuffs") ? 0.06d : 0d);
        });
        Test("Kronosta.ForageCrops", "forage-seed-fallback", mod =>
        {
            var crop = new Crop();
            crop.netSeedIndex.Value = "472";
            object?[] args = {crop, null};
            Call(mod, "Crop_GetData_postfix", args);
            if (args[1] is not CropData {HarvestItemId:"24" or "(O)24"}) return false;
            var other = new CropData();
            args[1] = other;
            Call(mod, "Crop_GetData_postfix", args);
            return ReferenceEquals(args[1], other);
        });
        Test("idermailer.InstantDialogues", "instant-dialogue-typing", mod =>
        {
            var box = Question();
            box.showTyping = true;
            box.safetyTimer = 77;
            var args = Menu(box);
            return Temporary(mod, "modOn", false, () =>
            {
                Call(mod, "Display_MenuChanged", null, args);
                if (!box.showTyping || box.safetyTimer != 77) return false;
                Set(mod, "modOn", true);
                Call(mod, "Display_MenuChanged", null, args);
                return !box.showTyping && box.safetyTimer == (int)Member(Member(mod, "config"), "SkipPreventTimeWhileModOn");
            });
        });
        Test("Trapyy.InstantShipping", "shipping-amount", mod =>
        {
            var test = New(Member(mod, "Config").GetType());
            return Temporary(mod, "Config", test, () =>
            {
                int Count(int amount) => (int)Call(mod, "DetermineShipCount", Obj("388", amount))!;
                if (Count(8) != 8) return false;
                Set(test, "DefaultShipMode", "one");
                if (Count(8) != 1) return false;
                Set(test, "DefaultShipMode", "custom stack");
                Set(test, "DefaultShipStackAmount", 4);
                return Count(8) == 4 && Count(3) == 3;
            });
        });
        Test("Tocseoj.LadderLight", "ladder-light-position", mod =>
        {
            if ((bool)Member(Member(mod, "Config"), "DebugMode")) return false;
            var sprites = Game1.currentLocation.TemporarySprites;
            int before = sprites.Count;
            try
            {
                Call(mod, "OnLadderLocationAdded", new Point(6, 12), false);
                if (sprites.Count != before + 1) return false;
                var light = sprites[before];
                return light.position == new Vector2(384, 768) && light.drawAboveAlwaysFront &&
                    light.lightId.StartsWith("Custom_LadderLight_6_12_") && Math.Abs(light.lightRadius - 0.33f) < 0.00001;
            }
            finally
            {
                if (sprites.Count == before + 1 && sprites[before].lightId?.StartsWith("Custom_LadderLight_6_12_") == true)
                    sprites.RemoveAt(before);
            }
        });
        Test("hinagiku1306.MoreOres", "ore-density-multipliers", mod =>
        {
            var config = New(Member(mod, "Config").GetType());
            Set(config, "StoneChanceMultiplier", 3);
            Set(config, "MineForageableMultiplier", 2);
            return Temporary(mod, "Config", config, () =>
            {
                object[] chances = { 0.125d, 0.25d };
                Call(Local(mod, "MoreOres.Patches.AdjustLevelChancesPatch"), "Postfix", chances);
                return (double)chances[0] == 0.375d && (double)chances[1] == 0.5d;
            });
        });
        Test("Tocseoj.MossyTreeBubble", "mature-moss-only", mod =>
        {
            var map = new GameLocation();
            var cache = (IDictionary)Member(mod,"TreesAtLocation");
            void Plant(int x, int stage, bool moss)
            {
                var tree = new Tree();
                tree.growthStage.Value = stage;
                tree.hasMoss.Value = moss;
                map.terrainFeatures.Add(new Vector2(x, 2), tree);
            }
            Plant(1, 4, true);
            Plant(2, 5, false);
            Plant(3, 5, true);
            try
            {
                return Call(mod, "FindMossyTrees", map) is true && cache[map] is IDictionary trees &&
                    trees.Count == 1 && trees.Contains(new Vector2(3, 2));
            }
            finally { cache.Remove(map); }
        });
        Test("MindMeltMax.MUC", "shared-chest-close", mod =>
        {
            var tile = (PerScreen<Vector2?>)Member(mod, "Tile");
            if (tile.Value.HasValue) return false;
            try
            {
                tile.Value = new Vector2(4, 9);
                Call(mod, "OnMenuChanged", null, Menu(Question()));
                if (tile.Value != new Vector2(4, 9)) return false;
                Call(mod, "OnMenuChanged", null, Menu(null));
                return !tile.Value.HasValue;
            }
            finally { tile.Value = null; }
        });
        Test("Pillow.NoMeteors", "meteor-night-filter", mod =>
        {
            bool Runs(int code) => (bool)Call(mod, "SoundInTheNightEvent_setUp_Prefix", new Netcode.NetInt(code))!;
            return Runs(0) && !Runs(1) && Runs(2);
        });
        Test("selph.RageBait", "decoy-random-bounds", mod =>
        {
            var bobber = Local(mod, "Selph.StardewMods.RageBait.DecoyBobber");
            var random = new Random(21);
            int Draw(int lo, int hi) => (int)Call(bobber, "SafeNext", random, lo, hi)!;
            return Draw(9, 6) == 6 && Draw(3, 3) == 3 && Draw(8, 30) == new Random(21).Next(8, 30);
        });
        Test("Kantrip.ReverseProposals", "proposal-rival-filter", mod =>
        {
            var token = New(Local(mod,"ReverseProposals.SweetTokens.RivalSuitorsToken"));
            Set(token, "tokenCache", new List<NPC>{new NPC {Name="Alex"}, new NPC {Name="Sam"}});
            bool Only(string skip, string expected) => Call(token, "TryFilterNames", skip) is List<string> names &&
                names.Count == 1 && names[0] == expected;
            return Only("Alex","Sam") && Only("Sam","Alex");
        });
        Test("Typhe.Snowballs", "snowball-projectile", mod =>
        {
            var projectile = new StardewValley.Projectiles.BasicProjectile();
            bool IsSnow(int id, int damage)
            {
                projectile.projectileID.Value = id;
                projectile.damageToFarmer.Value = damage;
                return (bool)Call(mod, "IsSnowball", projectile)!;
            }
            return IsSnow(-1, 1) && !IsSnow(-1, 2) && !IsSnow(10, 1);
        });
        Test("ZackHill.StashItems", "stash-search-radius", mod =>
        {
            var map = new GameLocation();
            var actor = new NPC {currentLocation = map, Position = new Vector2(512, 512)};
            var near = new Chest(true);
            var far = new Chest(true);
            map.objects.Add(actor.Tile + new Vector2(-1, 1), near);
            map.objects.Add(actor.Tile + new Vector2(0, 2), far);
            List<Chest> Find(int range) => ((IEnumerable<Chest>)Call(Local(mod, "StashItems.ItemStashing"),
                "GetChestsAroundCharacter", actor, range)!).ToList();
            var two = Find(2);
            return Find(0).Count == 0 && Find(1).Single() == near && two.Count == 2 && two.Contains(far);
        });
        Test("BarleyZP.VolcanoButtonTracker", "volcano-gate-count", mod =>
        {
            var map = new VolcanoDungeon();
            var first = new DwarfGate();
            var second = new DwarfGate();
            var tile = new Point(6, 8);
            first.switches.Add(tile, false);
            first.switches.Add(new Point(6, 9), true);
            second.switches.Add(new Point(2, 1), false);
            map.dwarfGates.Add(first);
            map.dwarfGates.Add(second);
            if (Call(mod, "GetRemainingSwitches", map) is not 2) return false;
            first.switches[tile] = true;
            return Call(mod, "GetRemainingSwitches", map) is 1;
        });
        Test("Goldenrevolver.WateringGrantsXP", "watering-dry-days", mod =>
        {
            // A default Crop has no phase data and may appear harvestable.
            var crop = new Crop("472", 1, 1, Game1.currentLocation);
            var dirt = new HoeDirt(0, crop);
            if (!dirt.needsWatering() || dirt.isWatered() || crop.dead.Value) return false;
            const string key = "Goldenrevolver.WateringGrantsXP/notWatered";
            dirt.modData["star.probe/test"] = "ok";
            Call(mod, "HandleHoeDirt", dirt);
            if (!dirt.modData.TryGetValue(key, out string value) || value != "|") return false;
            dirt.state.Value = 1;
            Call(mod, "HandleHoeDirt", dirt);
            return !dirt.modData.ContainsKey(key) && dirt.modData["star.probe/test"] == "ok";
        });
        Test("NFN.XPMUL", "skill-xp-multiplier", mod =>
        {
            var config = New(Member(mod,"Config").GetType());
            Set(config, "Mining", 1.5f);
            var patch = Local(mod,"XPMultiplier.GainXP");
            int Gain(int skill, int amount)
            {
                object[] args = {new Farmer(), skill, amount};
                Call(patch, "Prefix", args);
                return (int)args[2];
            }
            return Temporary(mod, "Config", config, () =>
            {
                if (Gain(3, 7) != 10 || Gain(0, 7) != 7 || Gain(3, -3) != -3) return false;
                Set(config, "General", 2f);
                return Gain(3, 7) == 14;
            });
        });
        Test("steventhorne.InstantShaft", "cave-jump-key", mod =>
        {
            var box = Question();
            box.isQuestion = true;
            box.safetyTimer = 400;
            box.transitioning = true;
            box.responses = new[]{new Response("Yes","Yes"), new Response("No","No")};
            var args = Menu(box);
            Call(mod, "OnMenuChanged", null, args);
            if (box.Pressed.HasValue || box.safetyTimer != 400) return false;
            box.responses[0] = new Response("Jump","Jump").SetHotKey(Keys.Y);
            Call(mod, "OnMenuChanged", null, args);
            return box.Pressed == Keys.Y && !box.transitioning && box.safetyTimer == 0;
        });
        Test("Trapyy.MachineInputReturn", "furnace-input-refund", mod =>
        {
            var map = new GameLocation();
            var tile = new Vector2(4, 3);
            // Farmer.addItemToInventoryBool only deposits into the local
            // player. A detached actor always drops the refund even in an
            // empty inventory. Use the disposable profile's local farmer
            // and reject fixtures with any preexisting copper ore.
            var actor = Game1.player;
            const string ore = "(O)378";
            var inventory = actor.Items;
            if (!actor.IsLocalPlayer || inventory.IndexOf(null) < 0 ||
                inventory.Any(item => item?.QualifiedItemId == ore)) return false;
            var original = inventory.ToArray();
            var furnace = (SObject)ItemRegistry.Create("(BC)13");
            furnace.TileLocation = tile;
            furnace.lastInputItem.Value = Obj("378");
            furnace.heldObject.Value = Obj("334");
            furnace.MinutesUntilReady = 30;
            map.objects.Add(tile, furnace);
            var manager = Member(mod, "_machineManager");
            bool Refund() => Call(manager,"TryRetrieveInputItemAtTile", tile, map, actor) is true;
            int Amount() => inventory.Where(item => item?.QualifiedItemId == ore).Sum(item => item.Stack);
            try
            {
                bool returned = Refund();
                Log($"refund accepted={returned} quantity={Amount()} debris={map.debris.Count}");
                return returned && furnace.MinutesUntilReady == 0 && furnace.lastInputItem.Value == null &&
                    furnace.heldObject.Value == null && Amount() == 5 && map.debris.Count == 0 &&
                    !Refund() && Amount() == 5 && map.debris.Count == 0 && inventory.Count == original.Length &&
                    original.Select((item, i) => item == null || ReferenceEquals(inventory[i], item)).All(b => b);
            }
            finally
            {
                for (int i = 0; i < inventory.Count; i++)
                    if (inventory[i]?.QualifiedItemId == ore) inventory[i] = null;
            }
        });
        Test("aedenthorn.RobinWorkHours", "carpenter-schedule-order", mod =>
        {
            var robin = new NPC {Name = "Robin"};
            string specific = Game1.currentSeason + "_" + Game1.dayOfMonth;
            var entries = new Dictionary<string,string>
            {
                [specific] = "900 Town 7 1 2",
                [Game1.dayOfMonth.ToString()] = "1000 Mountain 3 4 1"
            };
            // NPC lazily replaces the dictionary on first access unless the
            // separate loaded flag is set. This NPC is not added to the game.
            Set(robin, "_masterScheduleData", entries);
            Set(robin, "_hasLoadedMasterScheduleData", true);
            if (Call(mod,"GetTodayScheduleString",robin) is not "900 Town 7 1 2") return false;
            entries.Remove(specific);
            return Call(mod, "GetTodayScheduleString", robin) is "1000 Mountain 3 4 1";
        });
        Test("selph.AnimalSqueezeThrough", "animal-door-alignment", mod =>
        {
            var farm = new GameLocation();
            var coop = new StardewValley.Buildings.Building();
            coop.buildingType.Value = "Coop";
            coop.tileX.Value = 4;
            coop.tileY.Value = 6;
            coop.tilesWide.Value = 6;
            coop.tilesHigh.Value = 3;
            var interior = new GameLocation();
            interior.name.Value = "StarDuoQA.DetachedCoop";
            coop.indoors.Value = interior;
            interior.ParentBuilding = coop;
            farm.buildings.Add(coop);
            var animal = new FarmAnimal();
            animal.type.Value = "White Cow";
            animal.Sprite = new AnimatedSprite {SpriteWidth = 32, SpriteHeight = 32};
            animal.home = coop;
            if (!ReferenceEquals(animal.home, coop)) return false;
            var outside = new Vector2(1408, 576);
            animal.Position = outside;
            Call(mod, "HandleStuckAnimals", animal, farm);
            if (animal.Position != outside) return false;
            var start = new Vector2(320, 384);
            animal.Position = start;
            var door = coop.getRectForAnimalDoor();
            Call(mod, "HandleStuckAnimals", animal, farm);
            return animal.Position != start && animal.Position == new Vector2(door.X - 32, door.Y);
        });
        Test("TWT233.FishingTweaks", "perfect-catch-boundary", mod =>
        {
            // Only three plain scalar fields are read. The normal menu
            // constructor starts a fishing session and would affect the world.
            var bar = (BobberBar)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(BobberBar));
            bar.motionType = 2;
            var config = New(Member(mod, "_config").GetType());
            Set(config, "SkipMinigameWithPerfect", false);
            return Temporary(mod, "_config", config, () =>
            {
                // The computed threshold is >99 at zero difficulty and
                // negative at the high bound for every possible 0..99 roll.
                bar.difficulty = 0;
                if (Call(mod, "CalculateIsPerfect", bar) is not true) return false;
                bar.difficulty = 10000;
                if (Call(mod, "CalculateIsPerfect", bar) is not false) return false;
                Set(config, "SkipMinigameWithPerfect", true);
                return Call(mod, "CalculateIsPerfect", bar) is true;
            });
        });
    }
}
