using System.Collections;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Rule-level probes use detached items, actors and menus. Never send
    // clicks to the active menu, persist a configuration or run a live storm.
    private void CheckOceanExtra(Action<string, string, Func<bool>> check)
    {
        void Rule(string id, string key, Func<IMod, bool> test)
        {
            check(id, key, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                return info != null && AccessTools.Property(info.GetType(), "Mod").GetValue(info) is IMod mod && test(mod);
            });
        }
        static object? Call(object instance, string name, params object?[] args) =>
            AccessTools.Method(instance.GetType(), name).Invoke(instance, args);
        static object? Static(Type t, string name, params object?[] args) =>
            AccessTools.Method(t, name).Invoke(null, args);
        static Type Lookup(IMod mod, string name) => mod.GetType().Assembly.GetType(name, throwOnError: true)!;

        // Swap in a fresh default config only for this synchronous call. The
        // player's original object, including any unsaved edits, is untouched.
        static bool WithConfig(IMod mod, string field, string property, Func<bool, bool> expectation)
        {
            var slot = AccessTools.Field(mod.GetType(), field);
            var owner = slot.IsStatic ? null : mod;
            var original = slot.GetValue(owner);
            var config = Activator.CreateInstance(slot.FieldType)!;
            var flag = AccessTools.Property(slot.FieldType, property);
            try
            {
                slot.SetValue(owner, config);
                flag.SetValue(config, false);
                if (!expectation(false)) return false;
                flag.SetValue(config, true);
                return expectation(true);
            }
            finally { slot.SetValue(owner, original); }
        }

        Rule("JohnPeters.AllYourPowersRevealed", "locked-power-hover", mod =>
        {
            var state = AccessTools.Field(Lookup(mod, "AllYourPowersRevealed.ObjectPatches"), "lastLabelRevealed");
            var old = state.GetValue(null);
            try
            {
                var tab = new PowersTab(0, 0, 960, 768);
                tab.populateClickableComponentList();
                var hidden = tab.powers[tab.currentPage].First(p => !p.drawShadow && !string.IsNullOrEmpty(p.label));
                tab.performHoverAction(hidden.bounds.Center.X, hidden.bounds.Center.Y);
                if (tab.hoverText != "(" + hidden.label + ")" || string.IsNullOrEmpty(tab.descriptionText)) return false;
                tab.performHoverAction(-100, -100);
                return tab.hoverText == "" && tab.descriptionText == "";
            }
            finally { state.SetValue(null, old); }
        });
        Rule("PurrplingCat.DialogueEmotes", "dialogue-emotion", mod =>
        {
            var last = AccessTools.Field(mod.GetType(), "lastEmotion");
            var old = last.GetValue(mod);
            bool Emote(string mood, int expected)
            {
                var actor = new NPC { Name = "StarDuo.Matrix.Extra" };
                last.SetValue(mod, mood);
                Call(mod, "ShowLastEmote", actor);
                return AccessTools.Field(typeof(Character), "isEmoting").GetValue(actor) is true &&
                    AccessTools.Field(typeof(Character), "currentEmote").GetValue(actor) is int actual && actual == expected;
            }
            try { return Emote("$h", 32) && Emote("$s", 28) && Emote("$q", 8); }
            finally { last.SetValue(mod, old); }
        });
        Rule("zeldela-RememberBirthdays", "birthday-gift-icon", mod =>
        {
            var config = Activator.CreateInstance(Lookup(mod, "RememberBirthdays.ModConfig"));
            var handler = Activator.CreateInstance(Lookup(mod, "RememberBirthdays.BirthdayHandler"), Monitor, config)!;
            AccessTools.Field(handler.GetType(), "birthdayToday").SetValue(handler, true);
            if (Call(handler, "BirthdayIcon", false) is not ClickableTextureComponent icon ||
                icon.texture != Game1.mouseCursors || icon.sourceRect != new Rectangle(229, 410, 14, 14) ||
                Call(handler, "BirthdayIcon", true) != null) return false;
            AccessTools.Field(handler.GetType(), "birthdayToday").SetValue(handler, false);
            return Call(handler, "BirthdayIcon", false) == null;
        });
        Rule("MindMeltMax.ChangeFarmCaves", "cave-gift-gate", mod =>
        {
            var who = new Farmer();
            var npc = new NPC { Name = "Demetrius" };
            var friendship = new Friendship();
            who.friendshipData[npc.Name] = friendship;
            var fruit = ItemRegistry.Create("(O)613");
            var patch = Lookup(mod, "ChangeFarmCaves.Patches");
            bool CanGive() => Static(patch, "CanGift", npc, fruit, who) is true;
            if (!CanGive()) return false;
            friendship.GiftsToday = 1;
            if (CanGive()) return false;
            friendship.GiftsToday = 0;
            friendship.GiftsThisWeek = 2;
            return !CanGive();
        });
        Rule("AvalonMFX.PrismaticQuality", "botanist-forage", mod =>
        {
            var botanist = new Farmer();
            botanist.professions.Add(16);
            return WithConfig(mod, "Config", "AlwaysPrismaticForage", enabled =>
                Game1.currentLocation.GetHarvestSpawnedObjectQuality(botanist, true, Vector2.Zero, new Random(17)) == (enabled ? 5 : 4) &&
                Game1.currentLocation.GetHarvestSpawnedObjectQuality(botanist, false, Vector2.Zero, new Random(17)) == 0);
        });
        Rule("Kree.PetWhileSleeping", "sleep-gate", mod =>
            Game1.timeOfDay > 0 && WithConfig(mod, "config", "EnableMod", enabled =>
                Static(mod.GetType(), "GetTimeOfDayForPetSleepCheck") is int clock && clock == (enabled ? 0 : Game1.timeOfDay)));
        Rule("rokugin.safelightningupdated", "lightning-gate", mod =>
            WithConfig(mod, "Config", "DisableStrikes", disabled =>
                Static(Lookup(mod, "SafeLightningUpdated.Patches.UtilityPatch"), "ShouldStrike") is bool allow && allow != disabled));
        Rule("Hawker.InstantCommunityCenterCheat", "vault-cost", mod =>
            Call(mod, "GetBundleMoneyValue", 23) is 2500 && Call(mod, "GetBundleMoneyValue", 24) is 5000 &&
            Call(mod, "GetBundleMoneyValue", 25) is 10000 && Call(mod, "GetBundleMoneyValue", 26) is 25000 &&
            Call(mod, "GetBundleMoneyValue", -1) is 0);
        Rule("MindMeltMax.BetterShipping", "shipping-hover-value", mod =>
        {
            // This value method only reads its argument and the player ID.
            // Skip the constructor, which opens inventory and snaps the cursor.
            var menu = RuntimeHelpers.GetUninitializedObject(Lookup(mod, "BetterShipping.BinMenuOverride"));
            var fruit = ItemRegistry.Create("(O)613", 7, 2);
            var price = fruit.sellToStorePrice(Game1.player.UniqueMultiplayerID);
            return price > 0 && Call(menu, "getPriceOfItem", fruit) is int stackPrice && stackPrice == price * 7 &&
                Call(menu, "getPriceOfItem", (object?)null) is 0;
        });
        Rule("gaussfire.SplitscreenImproved", "split-sides", mod =>
        {
            var type = Lookup(mod, "SplitscreenImproved.Layout.SplitscreenLayout");
            var preset = Lookup(mod, "SplitscreenImproved.Layout.LayoutPreset");
            Vector4[] Split(string mode, int count) =>
                (Vector4[])Call(Activator.CreateInstance(type, Enum.Parse(preset, mode))!, "GetScreenSplits", count)!;
            var left = new Vector4(0,0,.5f,1);
            var right = new Vector4(.5f,0,.5f,1);
            return Split("Default", 2).SequenceEqual(new[] {left,right}) &&
                   Split("SwapSides", 2).SequenceEqual(new[] {right,left}) &&
                   Split("SwapSides", 1).Single() == new Vector4(0,0,1,1);
        });
        Rule("underscore.nodebris", "clear-weather", mod =>
        {
            var field = AccessTools.Field(typeof(Game1), "debrisWeather");
            var original = field.GetValue(null);
            if (field.IsInitOnly || Activator.CreateInstance(field.FieldType) is not IList scratch) return false;
            scratch.Add(null);
            try
            {
                field.SetValue(null, scratch);
                Call(mod, "GameLoop_UpdateTicked", null, null);
                return scratch.Count == 0;
            }
            finally { field.SetValue(null, original); }
        });
        Rule("MindMeltMax.LockedChests", "chest-access", mod =>
        {
            var patch = Lookup(mod, "LockChests.Patches.ChestPatches");
            var chest = new Chest(true);
            bool Show() => Static(patch, "ShowMenu_prefix", chest) is true;
            var me = Game1.player.UniqueMultiplayerID;
            if (!Show() || chest.modData["LockedChests.Owner"] != $"{me}") return false;
            chest.modData["LockedChests.Lock"] = "Locked";
            chest.modData["LockedChests.AccessIds"] = "[]";
            if (!Show()) return false;
            chest.modData["LockedChests.Owner"] = me == 1 ? "2" : "1";
            if (Show()) return false;
            chest.modData["LockedChests.AccessIds"] = $"[{me}]";
            return Show();
        });
        Rule("ramen.IndoorSprinklers", "indoor-targets", mod =>
        {
            var rooms = ((IEnumerable<GameLocation>)Static(mod.GetType(), "GetIndoorLocations")!).ToArray();
            return rooms.Any(r => r.Name == "FarmHouse") && rooms.Any(r => r.Name == "Saloon") &&
                !rooms.Contains(Game1.getFarm()) && !rooms.Any(r => r.Name == "Town");
        });
        Rule("kevinligeralde.sprinklerplus", "indoor-pot-water", mod =>
        {
            var room = new GameLocation();
            var tile = new Vector2(4, 4);
            var sprinkler = (StardewValley.Object)ItemRegistry.Create("(O)599");
            sprinkler.TileLocation = tile;
            var near = new IndoorPot(tile + Vector2.UnitX);
            var far = new IndoorPot(tile + 5 * Vector2.UnitX);
            room.Objects[tile] = sprinkler;
            room.Objects[near.TileLocation] = near;
            room.Objects[far.TileLocation] = far;
            near.hoeDirt.Value.state.Value = far.hoeDirt.Value.state.Value = 0;
            Call(mod, "WaterPotsInLocation", room);
            return near.hoeDirt.Value.state.Value == 1 && near.showNextIndex.Value &&
                far.hoeDirt.Value.state.Value == 0;
        });
        Rule("EternalSoap.RemoteFridgeStorage", "fridge-chest-list", mod =>
        {
            var textures = Static(mod.GetType(), "LoadAssets", mod.Helper.ModContent);
            var compat = AccessTools.Field(mod.GetType(), "_compatibilityInfo").GetValue(mod);
            var scratch = Activator.CreateInstance(Lookup(mod, "RemoteFridgeStorage.controller.ChestController"),
                textures, compat)!;
            var a = new Chest(true);
            var b = new Chest(true);
            Call(scratch, "SetChests", new List<Chest> {a, b, a});
            var first = ((IEnumerable<Chest>)Call(scratch, "GetChests")!).ToArray();
            if (first.Length != 2 || !first.Contains(a) || !first.Contains(b)) return false;
            Call(scratch, "SetChests", new List<Chest> {b});
            return ((IEnumerable<Chest>)Call(scratch, "GetChests")!).Single() == b;
        });
        Rule("BarleyZP.FishingTackleTooltip", "rod-attachment-history", mod =>
        {
            var field = AccessTools.Field(typeof(Game1), "hudMessages");
            var original = field.GetValue(null);
            var scratch = new List<HUDMessage>();
            var rod = new StardewValley.Tools.FishingRod();
            var bait = ItemRegistry.Create("(O)685");
            var tackle = ItemRegistry.Create("(O)693");
            try
            {
                field.SetValue(null, scratch);
                Static(mod.GetType(), "ShowBaitRunOutMessage", bait, rod);
                if (scratch.Count == 0) return false;
                scratch.Clear();
                Static(mod.GetType(), "ShowTackleRunOutMessage", tackle, rod, 1);
                return scratch.Count > 0 && rod.modData["BarleyZP.FishingTackleTooltip.0"] == bait.DisplayName &&
                    rod.modData["BarleyZP.FishingTackleTooltip.1"] == tackle.DisplayName;
            }
            finally { field.SetValue(null, original); }
        });
    }
}
