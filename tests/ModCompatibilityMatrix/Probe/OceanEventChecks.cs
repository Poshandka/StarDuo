using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private static Warp? saloonRequest;
    private static bool RecordSaloonWarp(Warp __0)
    {
        saloonRequest = __0;
        return false;
    }

    // Fixtures run synchronously on the disposable matrix farm. Exercise the
    // installed mod's own handlers, not copies of the decision logic.
    private void CheckOceanEvents(Action<string, string, Func<bool>> check)
    {
        void Rule(string id, string key, Func<IMod, bool> test)
        {
            check(id, key, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                if (info == null || AccessTools.Property(info.GetType(), "Mod").GetValue(info) is not IMod mod)
                    return false;
                var messages = Game1.hudMessages.ToArray();
                try { return test(mod); }
                catch (Exception ex)
                {
                    var cause = ex.GetBaseException();
                    Log($"event-check {key} {cause.GetType().Name} in {cause.TargetSite?.Name}");
                    throw;
                }
                finally
                {
                    Game1.hudMessages.Clear();
                    Game1.hudMessages.AddRange(messages);
                }
            });
        }
        static Type Lookup(IMod mod, string name) => mod.GetType().Assembly.GetType(name, true)!;
        static object? Call(object target, string method, params object?[] args) =>
            AccessTools.Method(target.GetType(), method).Invoke(target, args);
        static object? Static(Type type, string method, params object?[] args) =>
            AccessTools.Method(type, method).Invoke(null, args);

        // These handlers only inspect Button and Cursor. Simulate the key
        // state on a temporary binding so no real input is injected.
        object EventArgsFor(Type type, params object?[] args) => Activator.CreateInstance(type,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, args, null)!;
        object Button(SButton button) => EventArgsFor(typeof(ButtonPressedEventArgs), button, Helper.Input.GetCursorPosition(), null);
        bool WithKey(IMod mod, string name, SButton button, Func<Action<SButtonState>, bool> test)
        {
            var config = AccessTools.Field(mod.GetType(), "Config").GetValue(mod)!;
            var property = AccessTools.Property(config.GetType(), name);
            var saved = property.GetValue(config);
            var key = new Keybind(button);
            SButtonState state = SButtonState.None;
            AccessTools.Property(typeof(Keybind), "GetButtonState").SetValue(key, new Func<SButton, SButtonState>(_ => state));
            try
            {
                property.SetValue(config, new KeybindList(key));
                return test(s => state = s);
            }
            finally { property.SetValue(config, saved); }
        }

        static Vector2 EmptyPair(Farm farm)
        {
            for (var y = 7; y < 20; y++)
                for (var x = 7; x < 20; x++)
                {
                    var tile = new Vector2(x, y);
                    var next = tile + Vector2.UnitX;
                    if (!farm.terrainFeatures.ContainsKey(tile) && !farm.objects.ContainsKey(tile)
                        && !farm.terrainFeatures.ContainsKey(next) && !farm.objects.ContainsKey(next)) return tile;
                }
            throw new InvalidOperationException("Expected two free tiles on the fixture farm.");
        }

        var player = Game1.player;
        Rule("Patap.CursorTeleport", "cursor-teleport", mod => WithKey(mod, "ToggleKey", SButton.V, set =>
        {
            var cursor = Helper.Input.GetCursorPosition();
            var args = EventArgsFor(typeof(ButtonsChangedEventArgs), cursor, null);
            var saved = player.Position;
            var target = cursor.AbsolutePixels - new Vector2(32, 0);
            if (saved == target) return false;
            try
            {
                set(SButtonState.Held);
                Call(mod, "OnButtonsChanged", this, args);
                if (player.Position != saved) return false;
                set(SButtonState.Pressed);
                Call(mod, "OnButtonsChanged", this, args);
                return player.Position == target;
            }
            finally { player.Position = saved; }
        }));

        Rule("BlueSight.EmptyYourHands", "empty-hands-wrap", mod => WithKey(mod, "Keyboard", SButton.X, set =>
        {
            var prior = player.CurrentToolIndex;
            var field = AccessTools.Field(mod.GetType(), "oldToolIndex");
            var old = field.GetValue(mod);
            try
            {
                player.CurrentToolIndex = 0;
                set(SButtonState.Pressed);
                Call(mod, "ButtonsChanged", this, EventArgsFor(typeof(ButtonsChangedEventArgs), Helper.Input.GetCursorPosition(), null));
                if (player.CurrentToolIndex != int.MaxValue) return false;
                Call(mod, "ResetToolIndex", Game1.options.invertScrollDirection ? -1 : 1);
                return player.CurrentToolIndex == 11;
            }
            finally
            {
                field.SetValue(mod, old);
                player.CurrentToolIndex = prior;
            }
        }));

        Rule("ch20youk.fastforward", "speed-toggle-pair", mod =>
        {
            var config = AccessTools.Field(mod.GetType(), "Config").GetValue(null)!;
            int Speed() => (int)AccessTools.Field(mod.GetType(), "curr_speed").GetValue(null)!;
            if (Speed() != 0) return false;
            foreach (var level in new[] { 1, 2 })
            {
                var button = (SButton)AccessTools.Field(config.GetType(), $"button{level}").GetValue(config)!;
                var args = Button(button);
                try
                {
                    Call(mod, "OnButtonPressed", this, args);
                    if (Speed() != level) return false;
                }
                finally
                {
                    // Never re-enter Game1.Update from another mod's tick.
                    if (Speed() != 0) Call(mod, "OnButtonPressed", this, args);
                }
                if (Speed() != 0) return false;
            }
            return true;
        });

        Rule("Rainnsoft.AutomateSpinningWheel", "wheel-token-bet", mod =>
        {
            // No OK button, so no tokens are actually spent.
            var menu = (NumberSelectionMenu)RuntimeHelpers.GetUninitializedObject(typeof(NumberSelectionMenu));
            // A detached textbox starts at zero width. As in the live menu,
            // give the amount space before Text filters over-wide input.
            var box = new TextBox(null, null, Game1.smallFont, Color.Black) { Width = 192 };
            AccessTools.Field(menu.GetType(), "numberSelectedBox").SetValue(menu, box);
            // Do not publish temporary amounts to the multiplayer status list.
            var counter = (Netcode.NetInt)AccessTools.Field(typeof(Farmer), "netFestivalScore").GetValue(player)!;
            var score = counter.Value;
            bool Bet(int tokens, int expected)
            {
                counter.Value = tokens;
                Call(mod, "SetValue", menu);
                return (int)AccessTools.Field(menu.GetType(), "currentValue").GetValue(menu)! == expected
                    && box.Text == expected.ToString();
            }
            try { return Bet(1, 1) && Bet(101, 46); }
            finally { counter.Value = score; }
        });

        Rule("Artinity.SaloonWarpTotem", "saloon-warp-request", mod =>
        {
            // Stop at the warp boundary. Guard against inlining of the
            // single-argument overload by intercepting the receiving overload.
            var slot = player.Items.IndexOf(null);
            if (slot < 0 || Game1.eventUp) return false;
            var prior = player.CurrentToolIndex;
            var original = AccessTools.Method(typeof(Farmer), "warpFarmer", new[] { typeof(Warp), typeof(int) });
            var prefix = AccessTools.Method(typeof(MatrixProbe), nameof(RecordSaloonWarp));
            var patch = new Harmony("StarDuo.Matrix.SaloonRequest");
            saloonRequest = null;
            patch.Patch(original, prefix: new HarmonyMethod(prefix));
            try
            {
                Game1.eventUp = true; // The unpatched receiver also refuses warps during an event.
                var beer = ItemRegistry.Create("(O)346", 11);
                player.Items[slot] = beer;
                player.CurrentToolIndex = slot;
                Call(mod, "OnButtonPressed", this, Button(SButton.MouseRight));
                if (saloonRequest != null) return false;
                beer.Stack = 12;
                Call(mod, "OnButtonPressed", this, Button(SButton.MouseLeft));
                if (saloonRequest != null) return false;
                Call(mod, "OnButtonPressed", this, Button(SButton.MouseRight));
                return saloonRequest is { TargetName: "Saloon", TargetX: 34, TargetY: 18 };
            }
            finally
            {
                Game1.eventUp = false;
                player.CurrentToolIndex = prior;
                player.Items[slot] = null;
                saloonRequest = null;
                patch.Unpatch(original, prefix);
            }
        });

        Rule("Hana.AdoptWithKrobus", "krobus-crib-gate", mod =>
        {
            const string name = "Krobus";
            if (player.spouse != null || player.friendshipData.ContainsKey(name)) return false;
            var home = Utility.getHomeOfFarmer(player);
            var day = Game1.dayOfMonth;
            var level = player.HouseUpgradeLevel;
            var crib = home.cribStyle.Value;
            var npc = new NPC { Name = name };
            bool Eligible()
            {
                object?[] args = { npc, false };
                Static(Lookup(mod, "AdoptWithKrobus.Patches.CanGetPregnantPatch"), "Postfix", args);
                return args[1] is true;
            }
            try
            {
                Game1.dayOfMonth = 10;
                player.HouseUpgradeLevel = 2;
                player.friendshipData[name] = new Friendship(2500)
                {
                    Status = FriendshipStatus.Married,
                    RoommateMarriage = true,
                    WeddingDate = new WorldDate(1, Season.Spring, 1)
                };
                player.spouse = name;
                home.cribStyle.Value = 0;
                if (Eligible()) return false;
                home.cribStyle.Value = 1;
                return Eligible();
            }
            finally
            {
                player.spouse = null;
                player.friendshipData.Remove(name);
                home.cribStyle.Value = crib;
                player.HouseUpgradeLevel = level;
                Game1.dayOfMonth = day;
            }
        });

        Rule("JohnPeters.FairiesIsCrows", "scarecrow-fairy", mod =>
        {
            var farm = Game1.getFarm();
            var tile = EmptyPair(farm);
            var neighbor = tile + Vector2.UnitX;
            if (farm.IsRainingHere()
                || farm.terrainFeatures.Values.OfType<HoeDirt>().Any(d => d.crop != null)
                || farm.objects.Values.Any(o => o.IsScarecrow())) return false;
            var scarecrow = (SObject)ItemRegistry.Create("(BC)8");
            var before = scarecrow.SpecialVariable;
            var patch = Lookup(mod, "FairiesIsCrows.ObjectPatches");
            object?[] args = { false };
            try
            {
                farm.terrainFeatures.Add(tile, new HoeDirt(0, new Crop("472", (int)tile.X, (int)tile.Y, farm)));
                if (Static(patch, "FairyEvent_setUp_Prefix", args) is not true || args[0] is true) return false;
                farm.objects.Add(neighbor, scarecrow);
                return Static(patch, "FairyEvent_setUp_Prefix", args) is false && args[0] is true
                    && scarecrow.SpecialVariable == before + 1;
            }
            finally
            {
                farm.objects.Remove(neighbor);
                farm.terrainFeatures.Remove(tile);
            }
        });

        Rule("JohnPeters.AutoGrabberVacuum", "coop-vacuum", mod =>
        {
            var farm = Game1.getFarm();
            if (farm.buildings.Any(b => b.indoors.Value?.animals?.Any() == true)) return false;
            var coop = new Building();
            coop.buildingType.Value = "Coop";
            var room = new GameLocation();
            room.name.Value = "MatrixCoop";
            coop.indoors.Value = room;
            AccessTools.Field(typeof(GameLocation), "ParentBuilding").SetValue(room, coop);
            var chicken = new FarmAnimal("White Chicken", 177, player.UniqueMultiplayerID) { home = coop };
            room.animals.Add(177, chicken);
            var machine = (SObject)ItemRegistry.Create("(BC)165");
            var chest = new Chest(true);
            machine.heldObject.Value = chest;
            room.objects.Add(new Vector2(1, 1), machine);
            var eggTile = new Vector2(2, 1);
            var woodTile = new Vector2(3, 1);
            room.objects.Add(eggTile, (SObject)ItemRegistry.Create("(O)176"));
            room.objects.Add(woodTile, (SObject)ItemRegistry.Create("(O)388"));
            try
            {
                farm.buildings.Add(coop);
                Call(mod, "MoveItemsIntoAutoGrabbers", false);
                return !room.objects.ContainsKey(eggTile) && room.objects[woodTile].QualifiedItemId == "(O)388"
                    && chest.Items.Count == 1 && chest.Items[0].QualifiedItemId == "(O)176" && chest.Items[0].Stack == 1;
            }
            finally { farm.buildings.Remove(coop); }
        });

        Rule("ichortower.GrandpasStardrop", "grandpa-reward", mod =>
        {
            var home = Utility.getHomeOfFarmer(player);
            var tile = Utility.PointToVector2(home.getEntryLocation()) - Vector2.UnitY;
            if (home.overlayObjects.ContainsKey(tile) || player.mailReceived.Contains("CF_Spouse")) return false;
            var patch = Lookup(mod, "ichortower.GrandpasStardrop.Patches");
            var money = player.team.totalMoneyEarned.Value;
            var achievements = new[] { 5, 26, 34 }.Where(id => !player.achievements.Contains(id)).ToArray();
            var flags = new[] { "HasRustyKey", "HasSkullKey" }.Where(id => !player.mailReceived.Contains(id)).ToArray();
            try
            {
                player.team.totalMoneyEarned.Value = 1_000_000;
                foreach (int id in achievements) player.achievements.Add(id);
                foreach (string flag in flags) player.mailReceived.Add(flag);
                if (Utility.getGrandpaCandlesFromScore(Utility.getGrandpaScore()) < 4) return false;
                player.mailReceived.Add("CF_Spouse");
                Static(patch, "GrandpaEvaluation_Postfix");
                if (home.overlayObjects.ContainsKey(tile)) return false;
                player.mailReceived.Remove("CF_Spouse");
                Static(patch, "GrandpaEvaluation_Postfix");
                return home.overlayObjects.TryGetValue(tile, out var item) && item is Chest chest
                    && chest.Items.Count == 1 && chest.Items[0].QualifiedItemId == "(O)434";
            }
            finally
            {
                home.overlayObjects.Remove(tile);
                player.mailReceived.Remove("CF_Spouse");
                foreach (string flag in flags) player.mailReceived.Remove(flag);
                foreach (int id in achievements) player.achievements.Remove(id);
                player.team.totalMoneyEarned.Value = money;
            }
        });

        Rule("JohnPeters.GuntherTellsYou", "museum-donations", mod =>
        {
            var patch = Lookup(mod, "GuntherTellsYou.ObjectPatches");
            var donor = AccessTools.Field(patch, "farmerDonatingItems");
            var pending = (List<string>)AccessTools.Field(patch, "newlyDonatedItems").GetValue(null)!;
            var before = (List<string>)AccessTools.Field(patch, "museumIDsBeforeAction").GetValue(null)!;
            var old = before.ToArray();
            var field = AccessTools.Field(typeof(Game1), "instanceGameLocation");
            var location = Game1.currentLocation;
            var tile = new Vector2(5, 5);
            if (Game1.getLocationFromName("ArchaeologyHouse") is not LibraryMuseum museum
                || museum.museumPieces.ContainsKey(tile) || museum.museumPieces.Values.Contains("80")
                || donor.GetValue(null) != null || pending.Count > 0) return false;
            try
            {
                // Avoid warping, entering the menu, or playing a dialogue.
                field.SetValue(Game1.game1, museum);
                Static(patch, "LibraryMuseum_OpenDonationMenu_Postfix");
                Static(patch, "MuseumMenu_receiveLeftClick_Postfix", 0, 0, false);
                if (pending.Count != 0) return false;
                museum.museumPieces.Add(tile, "80");
                Static(patch, "MuseumMenu_receiveLeftClick_Postfix", 0, 0, false);
                Static(patch, "MuseumMenu_receiveLeftClick_Postfix", 0, 0, false);
                if (pending.Count != 1 || pending[0] != "80") return false;
                Static(patch, "LibraryMuseum_OpenRearrangeMenu_Postfix");
                Static(patch, "MuseumMenu_exitThisMenu_Postfix", false);
                return pending.Count == 0 && donor.GetValue(null) == null;
            }
            finally
            {
                field.SetValue(Game1.game1, location);
                museum.museumPieces.Remove(tile);
                donor.SetValue(null, null);
                pending.Clear();
                before.Clear();
                before.AddRange(old);
            }
        });

        Rule("MindMeltMax.HayCollection", "hay-no-silo", mod =>
        {
            var farm = Game1.getFarm();
            if (Game1.locations.Any(l => l.buildings.Any(b => b.buildingType.Value == "Silo"))
                || player.Items.IndexOf(null) < 0 || player.Items.Any(item => item?.QualifiedItemId == "(O)178")) return false;
            try
            {
                var result = Static(Lookup(mod, "HayCollection.Patches"), "tryAddHayToInventory", 3, farm);
                return result is false && player.Items.Single(i => i?.QualifiedItemId == "(O)178").Stack == 3;
            }
            finally
            {
                for (int i = 0; i < player.Items.Count; i++)
                    if (player.Items[i]?.QualifiedItemId == "(O)178") player.Items[i] = null;
            }
        });

        Rule("TheFluffyRobot.RelaxingWeekends", "weekend-soil", mod =>
        {
            const string mail = "This mail was sent via a string";
            var farm = Game1.getFarm();
            var tile = EmptyPair(farm);
            var dirt = new HoeDirt();
            var soil = Game1.locations.SelectMany(l => l.terrainFeatures.Values.OfType<HoeDirt>())
                .Select(d => (d, d.state.Value)).ToArray();
            var pots = Game1.locations.SelectMany(l => l.objects.Values.OfType<IndoorPot>())
                .Select(p => (p, p.showNextIndex.Value)).ToArray();
            var day = Game1.dayOfMonth;
            var queued = player.mailForTomorrow.Contains(mail);
            try
            {
                farm.terrainFeatures.Add(tile, dirt);
                dirt.state.Value = 0;
                Game1.dayOfMonth = 5;
                Call(mod, "OnDayStarted", this, null);
                if (dirt.state.Value != 0) return false;
                Game1.dayOfMonth = 6;
                Call(mod, "OnDayStarted", this, null);
                return dirt.state.Value == 1;
            }
            finally
            {
                Game1.dayOfMonth = day;
                farm.terrainFeatures.Remove(tile);
                foreach (var (d, state) in soil) d.state.Value = state;
                foreach (var (p, show) in pots) p.showNextIndex.Value = show;
                if (!queued) player.mailForTomorrow.Remove(mail);
            }
        });
    }
}
