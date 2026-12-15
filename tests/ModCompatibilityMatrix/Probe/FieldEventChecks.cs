using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Characters;
using StardewValley.GameData.Crops;
using StardewValley.Menus;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Run synchronously on the disposable probe farm. Invoke only the handler
    // under test, never broadcast a synthetic day change to the rest of SMAPI.
    private void CheckFieldEvents(Action<string, string, Func<bool>> check)
    {
        void Test(string id, string key, Func<IMod, bool> run) =>
            check(id, key, () => Helper.ModRegistry.Get(id) is { } info &&
                AccessTools.Property(info.GetType(), "Mod").GetValue(info) is IMod mod && run(mod));

        static object? Call(IMod mod, string name, params object?[] args) =>
            AccessTools.Method(mod.GetType(), name).Invoke(mod, args);

        static Farmer Holding(string itemId)
        {
            var actor = new Farmer { Name = "Probe", currentLocation = Game1.currentLocation, CanMove = true };
            if (actor.Items.Count == 0) actor.Items.Add(ItemRegistry.Create(itemId));
            else actor.Items[0] = ItemRegistry.Create(itemId);
            actor.CurrentToolIndex = 0;
            return actor;
        }

        static bool WithDialogue(Func<bool> test)
        {
            if (Game1.activeClickableMenu != null || Game1.dialogueUp) return false;
            var speaker = Game1.currentSpeaker;
            var canMove = Game1.player.CanMove;
            var fade = Game1.timerUntilMouseFade;
            var open = Game1.player.hasMenuOpen.Value;
            try { return test(); }
            finally
            {
                Game1.activeClickableMenu = null;
                Game1.dialogueUp = false;
                Game1.currentSpeaker = speaker;
                Game1.player.CanMove = canMove;
                Game1.player.hasMenuOpen.Value = open;
                Game1.timerUntilMouseFade = fade;
            }
        }

        Test("JonathanFeenstra.SmartSpin", "wheel-wager", mod =>
        {
            var place = Game1.currentLocation;
            if (place.currentEvent != null) return false;
            // Only the wager fields are needed. No festival resources are loaded
            // and no live menu takes keyboard focus or can spend the tokens.
            var wheel = (StardewValley.Event)RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.Event));
            var menu = (NumberSelectionMenu)RuntimeHelpers.GetUninitializedObject(typeof(NumberSelectionMenu));
            var box = new TextBox(null, null, Game1.smallFont, Microsoft.Xna.Framework.Color.Black) { Width = 192 };
            AccessTools.Field(menu.GetType(), "numberSelectedBox").SetValue(menu, box);
            var counter = (Netcode.NetInt)AccessTools.Field(typeof(Farmer), "netFestivalScore").GetValue(Game1.player)!;
            var saved = counter.Value;
            try
            {
                place.currentEvent = wheel;
                float Wager(int luck) => (float)Call(mod, "CalculateOptimalWagerFraction", luck)!;
                wheel.specialEventVariable2 = true;
                if (Math.Abs(Wager(0) - 7f / 15f) > .0001f || Wager(15) != 1f) return false;
                counter.Value = 9995;
                Call(mod, "SetOptimalWager", menu);
                var amount = (int)AccessTools.Field(menu.GetType(), "currentValue").GetValue(menu)!;
                Log($"wheel-wager amount={amount} textMatches={box.Text == "4"}");
                if (amount != 4 || box.Text != "4")
                    return false;
                wheel.specialEventVariable2 = false;
                return Wager(0) == 0f && Wager(20) == 1f;
            }
            finally
            {
                place.currentEvent = null;
                counter.Value = saved;
            }
        });

        Test("Pillow.SpousesHaveStandards", "proposal-rejection", mod => WithDialogue(() =>
        {
            var assembly = mod.GetType().Assembly;
            var standard = assembly.GetType("SpousesHaveStandards.Standard", true)!;
            var prefix = AccessTools.Method(assembly.GetType("SpousesHaveStandards.ModPatches", true)!,
                "NPC_tryToReceiveActionObject_Prefix");
            var load = typeof(ContentManager).GetMethod("Load", new[] { typeof(string) })!
                .MakeGenericMethod(typeof(IDictionary<,>).MakeGenericType(typeof(string), standard));
            var rules = (IDictionary)load.Invoke(Game1.content, new object[] { "Mods/Pillow.SpousesHaveStandards/Standards" })!;
            var npc = Game1.getCharacterFromName("Abigail");
            if (npc == null || !npc.CanReceiveGifts() || rules.Contains(npc.Name)) return false;
            var actor = Holding("(O)460");
            var stack = npc.CurrentDialogue;
            var saved = stack.ToArray();
            var rule = Activator.CreateInstance(standard)!;
            bool Allow(bool probe) => (bool)prefix.Invoke(null, new object[] { actor, probe, npc })!;
            try
            {
                rules.Add(npc.Name, rule);
                if (!Allow(false)) return false;
                standard.GetProperty("Query")!.SetValue(rule, "PLAYER_HAS_MAIL Current StarDuoNeverSent");
                return Allow(true) && !Allow(false) && Game1.activeClickableMenu is DialogueBox;
            }
            finally
            {
                rules.Remove(npc.Name);
                stack.Clear();
                foreach (var line in saved.Reverse()) stack.Push(line);
            }
        }));

        Test("BarleyZP.StopOfferingMyStuff", "farmer-gift-toggle", mod => WithDialogue(() =>
        {
            var config = AccessTools.Field(mod.GetType(), "Config").GetValue(null)!;
            var enabled = AccessTools.Field(config.GetType(), "ModEnabled");
            var old = enabled.GetValue(config);
            var giver = Holding("(O)24");
            var recipient = new Farmer { Name = "Recipient" };
            var room = new GameLocation();
            try
            {
                enabled.SetValue(config, true);
                if (recipient.checkAction(giver, room) || Game1.activeClickableMenu != null) return false;
                enabled.SetValue(config, false);
                return recipient.checkAction(giver, room) && Game1.activeClickableMenu is DialogueBox;
            }
            finally { enabled.SetValue(config, old); }
        }));

        Test("Zamiel.SwapRings", "swap-ring-pairs", mod =>
        {
            var p = Game1.player;
            var slots = Enumerable.Range(0, p.Items.Count).Where(i => p.Items[i] == null).Take(2).ToArray();
            if (slots.Length != 2 || p.Items.Any(x => x is Ring) || p.leftRing.Value != null || p.rightRing.Value != null)
                return false;
            var left = ItemRegistry.Create<Ring>("(O)520");
            var right = ItemRegistry.Create<Ring>("(O)521");
            var other = ItemRegistry.Create<Ring>("(O)522");
            try
            {
                p.Items[slots[0]] = left;
                p.Items[slots[1]] = right;
                Call(mod, "SwapRings");
                if (p.leftRing.Value != left || p.rightRing.Value != right ||
                    p.Items[slots[0]] != null || p.Items[slots[1]] != null) return false;
                p.Items[slots[0]] = other;
                Call(mod, "SwapRings");
                return p.Items[slots[0]] == left && p.leftRing.Value == other && p.rightRing.Value == right;
            }
            finally
            {
                p.Equip<Ring>(null!, p.leftRing);
                p.Equip<Ring>(null!, p.rightRing);
                p.Items[slots[0]] = p.Items[slots[1]] = null;
            }
        });

        Test("TheShwamp.TheQueenOfSauceReminder", "recipe-reminder-day", mod => WithDialogue(() =>
        {
            var day = Game1.dayOfMonth;
            try
            {
                Game1.dayOfMonth = 1;
                Call(mod, "DayStarted", null, null);
                if (Game1.activeClickableMenu != null) return false;
                Game1.dayOfMonth = 7;
                Call(mod, "DayStarted", null, null);
                return Game1.activeClickableMenu is DialogueBox;
            }
            finally { Game1.dayOfMonth = day; }
        }));

        Test("TheShwamp.TravelingCartReminder", "cart-reminder-days", mod =>
        {
            var day = Game1.dayOfMonth;
            var q = Game1.morningQueue;
            var pending = q.ToArray();
            var messages = Game1.hudMessages.ToArray();
            try
            {
                bool Queued(int date, int count)
                {
                    Game1.dayOfMonth = date;
                    Call(mod, "DayStarted", null, null);
                    return q.Count == pending.Length + count;
                }
                if (!Queued(1, 0) || !Queued(5, 1) || !Queued(7, 2)) return false;
                Game1.hudMessages.Clear();
                q.Last().Invoke();
                return Game1.hudMessages.Count == 1 && !string.IsNullOrWhiteSpace(Game1.hudMessages[0].message);
            }
            finally
            {
                Game1.hudMessages.Clear();
                Game1.hudMessages.AddRange(messages);
                Game1.dayOfMonth = day;
                q.Clear();
                foreach (var action in pending) q.Enqueue(action);
            }
        });

        // This build has empty event hooks and no upgrade patches. Report
        // helper operation separately from any player-visible feature.
        if (Helper.ModRegistry.Get("sophie.Calcifer")?.Manifest.EntryDll is null or "EarlyCommunityUpgrades.dll")
            Test("sophie.Calcifer", "calcifer-services-only", mod =>
            {
                var globals = mod.GetType().Assembly.GetType("EarlyCommunityUpgrades.Globals", true)!;
                var content = (IGameContentHelper)globals.GetProperty("GameContent")!.GetValue(null)!;
                var reflection = (IReflectionHelper)globals.GetProperty("ReflectionHelper")!.GetValue(null)!;
                var crops = content.Load<Dictionary<string, CropData>>("Data/Crops");
                var scratch = new Farmer { health = 37 };
                return crops.TryGetValue("472", out var crop) && crop.HarvestItemId == "24" &&
                    reflection.GetField<int>(scratch, "health").GetValue() == 37;
            });

        Test("tylergibbs2.ColdPets", "winter-pet-shelter", mod =>
        {
            if (Utility.getAllPets().Any()) return false;
            var season = Game1.season;
            var farm = Game1.getFarm();
            var home = Utility.getHomeOfFarmer(Game1.player);
            var dog = new Pet(5, 5, "0", "Dog") { currentLocation = farm };
            try
            {
                farm.characters.Add(dog);
                Game1.season = Season.Spring;
                Call(mod, "OnDayStarted", null, null);
                if (!farm.characters.Contains(dog) || home.characters.Contains(dog)) return false;
                Game1.season = Season.Winter;
                Call(mod, "OnDayStarted", null, null);
                return !farm.characters.Contains(dog) && home.characters.Contains(dog);
            }
            finally
            {
                Game1.season = season;
                farm.characters.Remove(dog);
                home.characters.Remove(dog);
            }
        });

        // The executable entry point is empty. Only the paired CP assets
        // can be exercised here, not a hunger or food effect.
        Test("AlphaMeece.GluttonyRing", "gluttony-assets-only", mod =>
        {
            if (!Helper.ModRegistry.IsLoaded("AlphaMeece.CP.GluttonyRing") || Game1.player.leftRing.Value != null) return false;
            const string asset = "AlphaMeece.GluttonyRing/Objects";
            var texture = Helper.GameContent.Load<Texture2D>(asset);
            var names = new[] { "PeckishRing", "HungryRing", "StarvingRing", "RavenousRing",
                "GluttonousRing", "GluttonousRingTrue" };
            for (int i = 0; i < names.Length; i++)
            {
                var id = "AlphaMeece.GluttonyRing_" + names[i];
                if (!Game1.objectData.TryGetValue(id, out var data) || data.Texture != asset || data.SpriteIndex != i ||
                    ItemRegistry.Create("(O)" + id, allowNull: true) is not Ring ring || ring.ItemId != id ||
                    !texture.Bounds.Contains(ItemRegistry.GetDataOrErrorItem(ring.QualifiedItemId).GetSourceRect()))
                    return false;
                try
                {
                    Game1.player.Equip(ring, Game1.player.leftRing);
                    if (Game1.player.leftRing.Value != ring) return false;
                }
                finally { Game1.player.Equip<Ring>(null!, Game1.player.leftRing); }
                if (Game1.player.leftRing.Value != null) return false;
            }
            return true;
        });

        Test("steventhorne.QuickHorse", "horse-flute-gate", mod =>
        {
            var p = Game1.player;
            var slot = Enumerable.Range(0, p.Items.Count).FirstOrDefault(i => p.Items[i] == null, -1);
            // An unavailable mount guarantees this test won't warp a real horse.
            if (!Context.IsPlayerFree || slot < 0 || p.Items.Any(x => x?.QualifiedItemId == "(O)911") ||
                Utility.GetHorseWarpErrorMessage(Utility.GetHorseWarpRestrictionsForFarmer(p)) == null) return false;
            var settings = AccessTools.Field(mod.GetType(), "Config");
            var before = settings.GetValue(mod);
            var temp = Activator.CreateInstance(settings.FieldType)!;
            settings.FieldType.GetProperty("SkipDelay")!.SetValue(temp, true);
            var ctor = typeof(ButtonPressedEventArgs).GetConstructors(BindingFlags.Instance |
                BindingFlags.Public | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 3);
            void Press(SButton key) => Call(mod, "OnButtonPressed", null, ctor.Invoke(new object?[] { key, null, null }));
            var duck = Game1.MusicDuckTimer;
            var messages = Game1.hudMessages.ToArray();
            try
            {
                settings.SetValue(mod, temp);
                Game1.hudMessages.Clear();
                Game1.MusicDuckTimer = 0;
                Press(SButton.H);
                if (Game1.MusicDuckTimer != 0) return false;
                p.Items[slot] = ItemRegistry.Create("(O)911");
                Press(SButton.G);
                if (Game1.MusicDuckTimer != 0) return false;
                Press(SButton.H);
                return Game1.MusicDuckTimer == 2000f && Game1.hudMessages.Count == 1 &&
                    Game1.hudMessages[0].message == Utility.GetHorseWarpErrorMessage(Utility.GetHorseWarpRestrictionsForFarmer(p));
            }
            finally
            {
                settings.SetValue(mod, before);
                p.Items[slot] = null;
                Game1.MusicDuckTimer = duck;
                Game1.hudMessages.Clear();
                Game1.hudMessages.AddRange(messages);
            }
        });
    }
}
