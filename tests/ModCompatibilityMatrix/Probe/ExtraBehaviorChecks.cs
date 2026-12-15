using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void CheckExtraBehaviors(Action<string,string,Func<bool>> check)
    {
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        object? ModFor(string id) => Helper.ModRegistry.Get(id) is { } info
            ? AccessTools.Property(info.GetType(), "Mod").GetValue(info) : null;
        void Rule(string id, string name, Func<object,bool> test) =>
            check(id, "rule-" + name, () => ModFor(id) is { } mod && test(mod));

        check("AlphaMeece.SkillRings", "skill-ring-tiers", () =>
        {
            var objects = DataLoader.Objects(Game1.content);
            // The CP companion supplies the base skills. Its price tokens
            // require the code mod. Test the code lookup separately below.
            return new[] { "Fishing", "Farming", "Foraging" }.All(skill =>
                Enumerable.Range(1, 3).All(tier =>
                {
                    string id = $"AlphaMeece.SkillRings_{skill}Ring{tier}";
                    return objects.TryGetValue(id, out var data) && data.Type == "Ring"
                        && data.Texture == "AlphaMeece.SkillRings/Objects"
                        && ItemRegistry.Create("(O)" + id, allowNull: true) is Ring;
                }));
        });
        Rule("Abagaianye.TrickTreat", "cauldron-smoke", mod =>
        {
            // Test the emitter only. Do not warp to a companion map or claim
            // the location exists merely because this routine can run.
            var enabled = mod.GetType().GetField("doCauldronSmoke", instance)!;
            var timer = mod.GetType().GetField("cauldronTimer", instance)!;
            var before = enabled.GetValue(mod);
            var ticks = timer.GetValue(mod);
            var sprites = Game1.currentLocation.TemporarySprites;
            int start = sprites.Count;
            var handler = mod.GetType().GetMethod("OnUpdateTicked", instance)!;
            void Tick() => handler.Invoke(mod, new object?[] { null, new UpdateTickedEventArgs() });
            try
            {
                enabled.SetValue(mod, false);
                timer.SetValue(mod, 0);
                Tick();
                if (sprites.Count != start) return false;
                enabled.SetValue(mod, true);
                Tick();
                if (sprites.Count != start + 1 || timer.GetValue(mod) is not 3) return false;
                var smoke = sprites[start];
                Tick();
                return sprites.Count == start + 1 && smoke.color == Color.Violet
                    && smoke.motion.Y < 0 && smoke.sourceRect == new Rectangle(372, 1956, 10, 10);
            }
            finally
            {
                enabled.SetValue(mod, before);
                timer.SetValue(mod, ticks);
                while (sprites.Count > start) sprites.RemoveAt(sprites.Count - 1);
            }
        });
        Rule("AlphaMeece.SkillRings", "skill-wearing", mod =>
        {
            const string id = "AlphaMeece.SkillRings_ForagingRing1";
            if (ItemRegistry.Create("(O)" + id, allowNull: true) is not Ring ring) return false;
            var slot = Game1.player.leftRing;
            var hasRing = mod.GetType().GetMethod("hasRing", instance)!;
            bool Wearing(string itemId) => hasRing.Invoke(mod, new object[] { itemId }) is true;
            if (slot.Value != null || Wearing(id)) return false;
            try
            {
                slot.Value = ring;
                if (!Wearing(id) || Wearing("AlphaMeece.SkillRings_FishingRing1")) return false;
                slot.Value = null;
                return !Wearing(id);
            }
            finally { slot.Value = null; }
        });
        Rule("binarynova.instanttoolupgrades", "upgrade-arrival", mod =>
        {
            var player = Game1.player;
            if (player.toolBeingUpgraded.Value != null || player.daysLeftForToolUpgrade.Value != 0 ||
                player.Items.IndexOf(null) < 0) return false;
            var tool = new StardewValley.Tools.Axe { UpgradeLevel = 1 };
            var original = player.Items.ToArray();
            try
            {
                player.toolBeingUpgraded.Value = tool;
                player.daysLeftForToolUpgrade.Value = 2;
                var args = Activator.CreateInstance(typeof(InventoryChangedEventArgs), instance, null,
                    new object[] { player, Array.Empty<Item>(), Array.Empty<Item>(), Array.Empty<ItemStackSizeChange>() }, null);
                mod.GetType().GetMethod("OnInventoryChanged", instance)!.Invoke(mod, new[] { null, args });
                Log($"upgrade-result days={player.daysLeftForToolUpgrade.Value} index={player.Items.IndexOf(tool)} present={player.toolBeingUpgraded.Value != null}");
                return player.toolBeingUpgraded.Value == null && player.daysLeftForToolUpgrade.Value == 0
                    && player.Items.Count(x => ReferenceEquals(tool, x)) == 1 && tool.UpgradeLevel == 1
                    && original.Select((item, i) => item == null || ReferenceEquals(player.Items[i], item)).All(b => b);
            }
            finally
            {
                player.toolBeingUpgraded.Value = null;
                player.daysLeftForToolUpgrade.Value = 0;
                for (int i = 0; i < player.Items.Count; ++i)
                    if (ReferenceEquals(player.Items[i], tool)) player.Items[i] = null;
            }
        });
        Rule("sophie.ConfigurableLuck", "luck-bounds", mod =>
        {
            var player = Game1.player;
            var luck = player.team.sharedDailyLuck;
            double saved = luck.Value;
            var method = mod.GetType().Assembly.GetType("ConfigurableLuck.LuckManager", true)!
                .GetMethod("SetLuck", BindingFlags.NonPublic | BindingFlags.Static)!;
            bool Maps(double from, double to)
            {
                method.Invoke(null, new object[] { player, from });
                return Math.Abs(luck.Value - (to - (player.hasSpecialCharm ? 0.025f : 0f))) < 1e-7;
            }
            try { return Maps(-3, -1) && Maps(0.03, 0.03) && Maps(2, 0.74); }
            finally { luck.Value = saved; }
        });
        Rule("bungus.DefaultSkinReplace", "skin-assignment", mod =>
        {
            var animal = new FarmAnimal("White Chicken", 177, Game1.player.UniqueMultiplayerID);
            var data = animal.GetAnimalData();
            var old = data.Skins;
            var method = mod.GetType().GetMethod("RollSkin", instance)!;
            // Stable random roll by ID. A single overwhelming weight makes
            // the first selection deterministic. Existing skins must survive.
            try
            {
                data.Skins = new() { new() { Id = "StarDuoQA", Weight = 1000000 } };
                animal.skinID.Value = null;
                method.Invoke(mod, new object[] { animal });
                if (animal.skinID.Value != "StarDuoQA") return false;
                animal.skinID.Value = "Existing";
                method.Invoke(mod, new object[] { animal });
                return animal.skinID.Value == "Existing";
            }
            finally { data.Skins = old; }
        });
        Rule("dreakj.Antisocial", "talk-stamina", mod =>
        {
            var before = Game1.currentSpeaker;
            var player = Game1.player;
            float saved = player.stamina;
            var handler = mod.GetType().GetMethod("OnMenuChanged", instance)!;
            var args = Activator.CreateInstance(typeof(MenuChangedEventArgs), instance, null,
                new object?[] { null, new DialogueBox("StarDuoQA") }, null);
            void Invoke() => handler.Invoke(mod, new[] { null, args });
            try
            {
                Game1.currentSpeaker = null;
                Invoke();
                if (player.stamina != saved) return false;
                Game1.currentSpeaker = Game1.getCharacterFromName("Abigail");
                Invoke();
                return player.stamina == saved - 2;
            }
            finally { player.stamina = saved; Game1.currentSpeaker = before; }
        });
        Rule("MindMeltMax.SPRegen", "rest-recovery", mod =>
        {
            var player = Game1.player;
            var bed = player.isInBed.Value;
            var stamina = player.stamina;
            var health = player.health;
            var timer = player.regenTimer;
            var handler = mod.GetType().GetMethod("UpdateTicked", instance)!;
            try
            {
                player.stamina = player.MaxStamina - 1;
                player.health = player.maxHealth - 1;
                player.regenTimer = -1;
                player.isInBed.Value = true;
                handler.Invoke(mod, new object?[] { null, new UpdateTickedEventArgs() });
                return player.health == player.maxHealth && player.stamina == player.MaxStamina && player.regenTimer > 0;
            }
            finally
            {
                player.isInBed.Value = bed;
                player.stamina = stamina;
                player.health = health;
                player.regenTimer = timer;
            }
        });
        Rule("steventhorne.NpcHud", "portrait-crop", mod =>
        {
            var npc = Game1.getCharacterFromName("Abigail");
            var method = mod.GetType().GetMethod("GetCharacterTextureData", instance)!;
            object Read() => method.Invoke(mod, new object[] { npc })!;
            var data = Read();
            var image = (Texture2D)data.GetType().GetProperty("Texture")!.GetValue(data)!;
            var crop = (Rectangle)data.GetType().GetProperty("SourceRect")!.GetValue(data)!;
            if (!ReferenceEquals(data, Read()) || image.IsDisposed || crop.Width != 16 || crop.Height != 16
                || crop.X != 0 || crop.Y < 0 || crop.Bottom > image.Height) return false;
            var pixels = new Color[image.Width * image.Height];
            image.GetData(pixels);
            int first = Array.FindIndex(pixels, pixel => pixel.A != 0);
            return first >= 0 && first / image.Width == crop.Top;
        });
        Rule("de.maxmakesmods.pickupclutter", "placeable-tag", mod =>
        {
            var item = ItemRegistry.Create("(O)24");
            if (item.GetContextTags().Contains("placeable")) return false;
            var args = Activator.CreateInstance(typeof(InventoryChangedEventArgs), instance, null,
                new object[] { Game1.player, new[] { item }, Array.Empty<Item>(), Array.Empty<ItemStackSizeChange>() }, null);
            mod.GetType().GetMethod("InventoryChangedHandler", instance)!.Invoke(mod, new[] { null, args });
            return item.GetContextTags().Contains("placeable");
        });
        Rule("TheMightyAmondee.SkullCavernToggle", "cavern-quest", mod =>
        {
            var rule = mod.GetType().GetMethod("ShouldToggle", instance)!;
            var config = mod.GetType().GetField("config", instance)!.GetValue(mod)!;
            var gate = config.GetType().GetProperty("MustCompleteQuest")!;
            var saved = gate.GetValue(config);
            bool Allowed(bool required)
            {
                gate.SetValue(config, required);
                return (bool)rule.Invoke(mod, null)!;
            }
            try { return Allowed(false) && !Allowed(true); }
            finally { gate.SetValue(config, saved); }
        });
        Rule("selph.LenientStashing", "stash-quality", mod =>
        {
            var normal = ItemRegistry.Create("(O)24", 3);
            var gold = ItemRegistry.Create("(O)24", 2, 2);
            var wood = ItemRegistry.Create("(O)388", 4);
            var bag = new List<Item> { gold, wood };
            var box = new List<Item> { normal };
            var menu = new ItemGrabMenu(box, false, true, null, null, null, null, sourceItem: new Chest(true));
            menu.inventory.actualInventory = bag;
            menu.ItemsToGrabMenu.actualInventory = box;
            mod.GetType().GetMethod("ItemGrabMenu_FillOutStacks_Postfix", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, new object[] { menu });
            return bag[0] == null && ReferenceEquals(bag[1], wood) && box.Count == 2 && box[0] == normal
                && ReferenceEquals(box[1], gold) && gold.Quality == 2 && gold.Stack == 2 && normal.Stack == 3;
        });
        Rule("NamelessTo.EnchantedGalaxyWeapons", "gem-creation", mod =>
        {
            var asm = mod.GetType().Assembly;
            var type = asm.GetType("EnchantedGalaxyWeapons.Core.GemEnchantmentType", true)!;
            var rule = asm.GetType("EnchantedGalaxyWeapons.Services.WeaponGenerationService", true)!
                .GetMethod("CreateGemEnchantment", BindingFlags.Static | BindingFlags.NonPublic)!;
            return new[] { "Emerald", "Ruby", "Jade" }.All(name =>
                rule.Invoke(null, new[] { Enum.Parse(type, name) })?.GetType().Name == name + "Enchantment");
        });
        Rule("PikachuDeBigode.WallpaperSwitcher", "floor-snapshot", mod =>
        {
            var field = mod.GetType().GetField("floors", instance)!;
            var previous = field.GetValue(mod);
            var house = new FarmHouse();
            house.appliedFloor["QA"] = "5";
            try
            {
                mod.GetType().GetMethod("SaveFloors", instance)!.Invoke(mod, new object[] { house });
                house.appliedFloor["QA"] = "7";
                var copy = (System.Collections.IDictionary)field.GetValue(mod)!;
                return copy["QA"]?.ToString() == "5" && house.appliedFloor["QA"] == "7";
            }
            finally { field.SetValue(mod, previous); }
        });
        Rule("pneuma163.WhereTheSpreadingWeedsAre", "damage-coordinates", mod =>
        {
            var map = new GameLocation();
            map.name.Value = "StarDuoQA";
            const string key = "pneuma163.WhereTheSpreadingWeedsAre/1.0.0/12/50/24";
            map.modData[key] = "Weeds/(D0)-1";
            var records = (System.Collections.IDictionary)mod.GetType()
                .GetField("DestructionForToday", instance)!.GetValue(mod)!;
            string lookup = map.Name + "/" + key;
            if (records.Contains(lookup)) return false;
            try
            {
                mod.GetType().GetMethod("loadDamageInfoForLocation", instance)!
                    .Invoke(mod, new object[] { map, true });
                if (records[lookup] is not object record) return false;
                object? Value(string name) => record.GetType().GetField(name, instance)!.GetValue(record);
                return Value("_x") is 50 && Value("_y") is 24 && Value("_itIsJustDirt") is true;
            }
            finally { records.Remove(lookup); }
        });
        Rule("CameronHimself.DeviceSpecificZoom", "zoom-memory", mod =>
        {
            // Change only a temporary config object, never the user's display settings.
            var state = mod.GetType().GetField("config", instance)!;
            var dirty = mod.GetType().GetField("hasChanges", instance)!;
            var saved = state.GetValue(mod);
            var changed = dirty.GetValue(mod);
            var config = Activator.CreateInstance(state.FieldType)!;
            var zoom = state.FieldType.GetProperty("zoomLevel")!;
            var scale = state.FieldType.GetProperty("uiScale")!;
            zoom.SetValue(config, -1f);
            scale.SetValue(config, -1f);
            try
            {
                state.SetValue(mod, config);
                dirty.SetValue(mod, false);
                mod.GetType().GetMethod("OnUpdateTicked", instance)!.Invoke(mod, new object?[] { null, null });
                return dirty.GetValue(mod) is true && Equals(zoom.GetValue(config), Game1.options.zoomLevel)
                    && Equals(scale.GetValue(config), Game1.options.uiScale);
            }
            finally { state.SetValue(mod, saved); dirty.SetValue(mod, changed); }
        });
        Rule("idermailer.iDontUseThatWater", "freshwater-gate", mod =>
        {
            var tile = Game1.currentLocation.Map.GetLayer("Back").Tiles[1, 1];
            if (tile == null) return false;
            var rule = mod.GetType().Assembly.GetType("SeawaterIsUnusable.WateringcanPostfix", true)!
                .GetMethod("IsProperForWaterSource", BindingFlags.Public | BindingFlags.Static)!;
            var props = tile.Properties;
            bool present = props.TryGetValue("WaterSource", out var previous);
            bool Source(string value)
            {
                props["WaterSource"] = value;
                object[] args = { 1, 1, true };
                rule.Invoke(null, args);
                return (bool)args[2];
            }
            try { return !Source("F") && Source("T"); }
            finally
            {
                if (present) props["WaterSource"] = previous;
                else props.Remove("WaterSource");
            }
        });
    }
}
