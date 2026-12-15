using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // The probe target is a detached room. It records the request without
    // rolling actual drops, awarding a book, or changing the player's stats.
    private sealed class OceanLootRoom : GameLocation
    {
        public Monster? DroppedFor;
        public Farmer? Collector;
        public Point Pixel;
        public int Calls;
        public override void monsterDrop(Monster monster, int x, int y, Farmer who)
        {
            DroppedFor = monster;
            Collector = who;
            Pixel = new Point(x, y);
            Calls++;
        }
    }

    private void CheckOceanMoreBehaviors(Action<string, string, Func<bool>> check)
    {
        void Rule(string id, string key, Func<IMod, bool> test)
        {
            check(id, key, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                return info != null && AccessTools.Property(info.GetType(), "Mod").GetValue(info) is IMod mod && test(mod);
            });
        }
        static Type Lookup(IMod mod, string name) => mod.GetType().Assembly.GetType(name, true)!;
        static object? Static(Type type, string method, params object?[] args) =>
            AccessTools.Method(type, method).Invoke(null, args);
        static object? Call(object target, string method, params object?[] args) =>
            AccessTools.Method(target.GetType(), method).Invoke(target, args);

        // All state substitutions are synchronous, without a frame break.
        // Never switch Game1.player or call the setter (which unloads the farmer).
        static bool Substitute(Type type, string name, object? receiver, object replacement, Func<bool> test)
        {
            var field = AccessTools.Field(type, name);
            if (field.IsStatic && field.IsInitOnly) return false;
            var old = field.GetValue(receiver);
            try
            {
                field.SetValue(receiver, replacement);
                return test();
            }
            finally { field.SetValue(receiver, old); }
        }

        check("selph.CrackerExtractor", "extractor-gems", () =>
        {
            // The separately distributed CP tool is not in this group. Match
            // only its declared tool ID and test the code-side attachment rule.
            var tool = new GenericTool();
            AccessTools.Property(typeof(Item), "ItemId").SetValue(tool, "selph.CrackerExtractorCP.CrackerExtractor");
            return tool.QualifiedItemId == "(T)selph.CrackerExtractorCP.CrackerExtractor" &&
                tool.canThisBeAttached((SObject)ItemRegistry.Create("(O)72")) &&
                tool.canThisBeAttached((SObject)ItemRegistry.Create("(O)74")) &&
                !tool.canThisBeAttached((SObject)ItemRegistry.Create("(O)388"));
        });
        Rule("mistyspring.FrogDropsLoot", "frog-loot-call", mod =>
        {
            var room = new OceanLootRoom();
            room.name.Value = "StarDuo.Matrix.DropRoom";
            var frogMeal = new Monster { currentLocation = room, Position = new Vector2(250, 804) };
            if (!ReferenceEquals(frogMeal.currentLocation, room)) return false;
            Static(mod.GetType(), "DropLoot", (object?)null);
            Static(mod.GetType(), "DropLoot", frogMeal);
            return room.Calls == 1 && room.DroppedFor == frogMeal && room.Pixel == new Point(250,804) &&
                room.Collector == Game1.player;
        });
        Rule("JohnPeters.TrashBearAbides", "bear-greeting", mod =>
        {
            // The base constructor clears its NPC dialogue stack. Skip the check
            // if any non-villager has put text in the vanilla shared empty stack.
            if (AccessTools.Field(typeof(NPC), "_EmptyDialogue").GetValue(null) is Stack<Dialogue> {Count: > 0})
                return false;
            return Substitute(typeof(Game1), "npcDialogues", null, new Dictionary<string,Stack<Dialogue>>(), () =>
            {
                var bear = (NPC)Activator.CreateInstance(Lookup(mod, "TrashBearAbides.CustomTrashBear"))!;
                return !bear.checkAction(Game1.player, Game1.currentLocation) &&
                    AccessTools.Field(typeof(Character), "isEmoting").GetValue(bear) is true &&
                    AccessTools.Field(typeof(Character), "currentEmote").GetValue(bear) is int emote &&
                    emote == Character.heartEmote;
            });
        });
        Rule("Kree.IncreasedPettingArea", "pet-nearby-trigger", mod =>
        {
            var patch = Lookup(mod, "IncreasedPettingArea.FarmAnimalPetPatch");
            var animal = new FarmAnimal();
            bool Trigger(bool auto)
            {
                var args = new object?[] { animal, auto, null };
                Static(patch, "Prefix", args);
                return args[2] is true;
            }
            if (!Trigger(false) || Trigger(true)) return false;
            animal.wasPet.Value = true;
            if (Trigger(false)) return false;
            var sprite = new FarmerSprite { PauseForSingleAnimation = true };
            return Static(patch, "ShouldHonorPauseForSingleAnimation", sprite) is true &&
                Substitute(patch, "_isPettingNearby", null, true, () =>
                    Static(patch, "ShouldHonorPauseForSingleAnimation", sprite) is false);
        });
        Rule("DespairScent.Autonomals", "animal-step-ids", mod =>
        {
            var type = mod.GetType();
            var seen = new HashSet<long>();
            var animal = new FarmAnimal();
            var location = new GameLocation();
            bool Tick(long which, int second)
            {
                animal.myID.Value = which;
                var time = new GameTime(TimeSpan.FromSeconds(second), TimeSpan.FromMilliseconds(16));
                return Static(type, "PatchUpdateWhenCurrentLocation", animal, time, location) is true;
            }
            return Substitute(type, "_updatedAnimals", null, seen, () =>
                Substitute(type, "_updatedAnimalsAt", null, TimeSpan.Zero, () =>
                    Tick(31, 1) && Tick(31, 1) && Tick(42, 1) && seen.SetEquals(new long[] {31,42}) &&
                    Tick(51, 2) && seen.SetEquals(new long[] {51})));
        });
        Rule("rokugin.colorfulfishponds", "pond-population", mod =>
            Substitute(mod.GetType(), "PrismaticPonds", null, new List<FishPond>(), PondPopulation));
        static bool PondPopulation()
        {
            var pond = new FishPond();
            // Only use a non-prismatic, dyeable fish. Keep the real override
            // table and confirm that the live patched game method changes color.
            foreach (string id in new[] {"128", "129", "130", "131", "132", "136", "137", "138", "140", "142"})
            {
                var expected = ItemContextTagManager.GetColorFromTags(ItemRegistry.Create("(O)" + id));
                if (expected == null || expected.Value == Color.White) continue;
                pond.fishType.Value = id;
                pond.currentOccupants.Value = 1;
                Call(pond, "doFishSpecificWaterColoring");
                if (pond.overrideWaterColor.Value != Color.White) return false;
                pond.currentOccupants.Value = 2;
                Call(pond, "doFishSpecificWaterColoring");
                return pond.overrideWaterColor.Value == expected.Value;
            }
            return false;
        }
        Rule("slO.HungryHorse", "horse-pet-once", mod =>
        {
            var horse = new Horse();
            var hearts = new Dictionary<int,int> { [horse.id] = 600 };
            var petted = new Dictionary<int,bool>();
            var messages = new List<HUDMessage>();
            var type = mod.GetType();
            return Substitute(type, "horseFriendship", null, hearts, () =>
                Substitute(type, "wasPetToday", null, petted, () =>
                Substitute(typeof(Game1), "hudMessages", null, messages, () =>
                {
                    Call(mod, "PetHorse", horse);
                    if (hearts[horse.id] != 650 || !petted[horse.id] || messages.Count != 1) return false;
                    Call(mod, "PetHorse", horse);
                    return hearts[horse.id] == 650 && messages.Count == 1;
                })));
        });
        Rule("hankan1918.QuickEat", "food-start", mod =>
        {
            var actor = new Farmer();
            var apple = (SObject)ItemRegistry.Create("(O)613");
            // Farmer.forceCanMove clears a process-wide input flag even on
            // detached actors. Restore it immediately and never use a stardrop.
            var freeze = Game1.freezeControls;
            try
            {
                // The game's eat event can clone the item. Compare gameplay
                // state with the native action on an independent farmer.
                var vanilla = new Farmer();
                vanilla.eatObject((SObject)apple.getOne(), true);
                bool invoked = Call(mod, "TryInvokeVanillaEat", actor, apple) is true;
                Log($"food-result invoked={invoked} vanilla={vanilla.isEating} eating={actor.isEating} canMove={actor.CanMove} id={actor.itemToEat?.QualifiedItemId} sameRef={ReferenceEquals(actor.itemToEat, apple)}");
                return invoked && vanilla.isEating && actor.isEating && !actor.CanMove &&
                    actor.itemToEat?.QualifiedItemId == apple.QualifiedItemId &&
                    actor.itemToEat.Quality == apple.Quality && vanilla.itemToEat?.QualifiedItemId == apple.QualifiedItemId;
            }
            finally { Game1.freezeControls = freeze; }
        });
        Rule("AllanWang.QuickSwap", "tool-history", mod =>
        {
            var active = Game1.player.CurrentTool;
            if (active == null) return false;
            // Only observe; calling QuickSwap itself would alter the live selection.
            var scratch = RuntimeHelpers.GetUninitializedObject(mod.GetType());
            var current = AccessTools.Field(mod.GetType(), "currTool");
            var previous = AccessTools.Field(mod.GetType(), "prevTool");
            var prior = new Axe();
            current.SetValue(scratch, prior);
            Call(scratch, "CheckPlayerActiveTool");
            Call(scratch, "CheckPlayerActiveTool");
            return ReferenceEquals(current.GetValue(scratch), active) && ReferenceEquals(previous.GetValue(scratch), prior);
        });
        Rule("bagel.sv.sleepyhost", "sleep-cutoff", mod =>
        {
            var old = Game1.timeOfDay;
            try
            {
                Game1.timeOfDay = 2550;
                if (Static(mod.GetType(), "IsDayEnding") is not false) return false;
                Game1.timeOfDay = 2600;
                return Static(mod.GetType(), "IsDayEnding") is true;
            }
            finally { Game1.timeOfDay = old; }
        });

        Rule("Veniamin-Arefev.AdventurersGuildMultiplayerSharedKills", "guild-kill-accumulation", mod =>
        {
            var stats = Game1.stats;
            var trial = new Stats().specificMonstersKilled;
            return Substitute(typeof(Stats), "specificMonstersKilled", stats, trial, () =>
            {
                if (!ReferenceEquals(Game1.stats.specificMonstersKilled, trial)) return false;
                Call(mod, "AddKill", "", new[] { "Green Slime" });
                Call(mod, "AddKill", "", new[] { "Green Slime" });
                Call(mod, "AddKill", "", new[] { "Bat" });
                return trial.Count == 2 && trial["Green Slime"] == 2 && trial["Bat"] == 1;
            });
        });
        Rule("JohnPeters.PassiveMessages", "message-scan-reset", mod =>
        {
            var hook = Lookup(mod, "PassiveMessages.ObjectPatches");
            var cache = AccessTools.Field(hook, "tilesAlreadyChecked");
            var seeded = new List<string> { "3,4", "5,6" };
            var ctor = AccessTools.Constructor(typeof(WarpedEventArgs),
                new[] { typeof(Farmer), typeof(GameLocation), typeof(GameLocation) });
            void Warp(Farmer actor) => Static(hook, "PlayerWarped", null,
                ctor.Invoke(new object[] {actor, Game1.currentLocation, Game1.getFarm()}));
            var remote = new Farmer();
            if (remote.IsLocalPlayer) return false;
            return Substitute(hook, "tilesAlreadyChecked", null, seeded, () =>
            {
                Warp(remote);
                if (!ReferenceEquals(cache.GetValue(null), seeded) || seeded.Count != 2) return false;
                Warp(Game1.player);
                return cache.GetValue(null) is List<string> {Count: 0};
            });
        });
        Rule("DespairScent.PrecisionWheel", "wheel-stack-clamp", mod =>
        {
            var type = mod.GetType();
            var config = Activator.CreateInstance(AccessTools.Field(type, "Config").FieldType)!;
            // An unbound top multiplier means a 100-unit action in this
            // mod. Exercise its transfer helper, never the player's inventory.
            AccessTools.Field(config.GetType(), "keybind100").SetValue(config, new KeybindList());
            var menu = (InventoryMenu)RuntimeHelpers.GetUninitializedObject(typeof(InventoryMenu));
            menu.actualInventory = new List<Item> {ItemRegistry.Create("(O)388", 147), ItemRegistry.Create("(O)388", 9)};
            int Move(int slot)
            {
                var item = ItemRegistry.Create("(O)388");
                Static(type, "Patch_rightClick_toAddToNull", menu, slot, item);
                return item.Stack;
            }
            return Substitute(type, "Config", null, config, () =>
                Substitute(type, "movingWithWheel", null, false, () => Move(0) == 1) &&
                Substitute(type, "movingWithWheel", null, true, () => Move(0) == 100 && Move(1) == 9));
        });
        Rule("adham084.fpsviewer", "fps-bucket", mod =>
        {
            // Don't call this handler when it might persist a config toggle.
            var type = mod.GetType();
            var config = AccessTools.Field(type, "_config").GetValue(mod)!;
            var key = (SButton)AccessTools.Property(config.GetType(), "EnableKey").GetValue(config)!;
            if (mod.Helper.Input.GetState(key) == SButtonState.Pressed) return false;
            var elapsed = Game1.currentGameTime.ElapsedGameTime;
            if (elapsed < TimeSpan.Zero || elapsed >= TimeSpan.FromSeconds(1)) return false;
            var copy = AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(mod, null)!;
            var clock = AccessTools.Field(type, "_elapsedTime");
            var count = AccessTools.Field(type, "_frameCounter");
            var rate = AccessTools.Field(type, "_frameRate");
            clock.SetValue(copy, TimeSpan.FromSeconds(1) - elapsed);
            count.SetValue(copy, 43);
            rate.SetValue(copy, 17);
            Call(copy, "OnUpdateTicked", null, null);
            return rate.GetValue(copy) is 43 && count.GetValue(copy) is 0 &&
                clock.GetValue(copy) is TimeSpan rest && rest == TimeSpan.Zero;
        });

        // These two mods alter the threshold for the title-screen secret.
        // Inspect the live game method before/after Harmony's transforms,
        // including the second, unrelated random draw which must not change.
        static bool TitleThreshold(double expected)
        {
            static double[] Chances(IReadOnlyList<CodeInstruction> body)
            {
                var roll = AccessTools.Method(typeof(Random), nameof(Random.NextDouble));
                var thresholds = new List<double>();
                for (int i = 1; i + 1 < body.Count; i++)
                {
                    if (body[i-1].opcode == OpCodes.Callvirt && Equals(body[i-1].operand, roll) &&
                        body[i].opcode == OpCodes.Ldc_R8 && body[i].operand is double chance &&
                        (body[i+1].opcode == OpCodes.Bge_Un_S || body[i+1].opcode == OpCodes.Bge_Un))
                        thresholds.Add(chance);
                }
                return thresholds.ToArray();
            }
            var click = AccessTools.Method(typeof(TitleMenu), "receiveLeftClick", new[] {typeof(int),typeof(int),typeof(bool)});
            return Chances(PatchProcessor.GetOriginalInstructions(click)).SequenceEqual(new[] {.02, .001}) &&
                Chances(PatchProcessor.GetCurrentInstructions(click)).SequenceEqual(new[] {expected, .001});
        }
        check("DespairScent.AlwaysSpecialTitle", "title-secret-always", () => TitleThreshold(1d));
        check("gellingly.LessSecretLogoScreenSecret", "title-secret-quarter", () => TitleThreshold(.25d));

        Rule("sophie.SturdySaplings", "sprout-cut-guard", mod =>
        {
            // Destroying even an isolated vanilla sprout can broadcast a
            // sprite and spawn debris in the current map. Check the actual
            // compiled branch targets instead. Asking Harmony for the body
            // reruns the transpiler, which also replaces its diagnostic cache.
            var tree = AccessTools.Method(typeof(StardewValley.TerrainFeatures.Tree), "performToolAction",
                new[] {typeof(Tool),typeof(int),typeof(Vector2)});
            var old = PatchProcessor.GetOriginalInstructions(tree);
            int melee = old.FindIndex(i => i.opcode == OpCodes.Isinst && Equals(i.operand, typeof(MeleeWeapon)));
            if (melee < 1 || old[melee-1].opcode != OpCodes.Ldarg_1 ||
                (old[melee+1].opcode != OpCodes.Brfalse && old[melee+1].opcode != OpCodes.Brfalse_S)) return false;
            var cache = AccessTools.Field(mod.GetType(), "ilCode");
            var previous = cache.GetValue(null);
            try
            {
                var body = PatchProcessor.GetCurrentInstructions(tree);
                int hoe = body.FindLastIndex(i => i.opcode == OpCodes.Isinst && Equals(i.operand, typeof(Hoe)));
                if (hoe < 0 || hoe + 2 >= body.Count ||
                    (body[hoe+1].opcode != OpCodes.Brtrue && body[hoe+1].opcode != OpCodes.Brtrue_S) ||
                    (body[hoe+2].opcode != OpCodes.Br && body[hoe+2].opcode != OpCodes.Br_S) ||
                    body[hoe+1].operand is not Label cut || body[hoe+2].operand is not Label bypass) return false;
                int destroy = body.FindIndex(i => i.operand is System.Reflection.MethodInfo m && m.Name == "performSproutDestroy");
                int cutPath = body.FindIndex(i => i.labels.Contains(cut));
                int protectedPath = body.FindIndex(i => i.labels.Contains(bypass));
                return cutPath > hoe && cutPath < destroy && protectedPath > destroy &&
                    !body.Any(i => i.opcode == OpCodes.Isinst && Equals(i.operand, typeof(MeleeWeapon)));
            }
            finally { cache.SetValue(null, previous); }
        });

        // Both nameplate mods expose independent color parsing code. This
        // validates their in-game text/background values, not on-screen layout.
        static bool NameplateColors(Type draw)
        {
            var config = AccessTools.Field(draw, "Config").GetValue(null)!;
            bool Matches(string field, Color expected) =>
                Static(draw, "ConvertFromHex", AccessTools.Field(config.GetType(), field).GetValue(config)) is Color c && c == expected;
            return Matches("TextColor", Color.White) && Matches("BackgroundColor", Color.Black) &&
                Static(draw, "ConvertFromHex", "#6b19Fe") is Color custom && custom == new Color(107, 25, 254) &&
                Static(draw, "ConvertFromHex", "bad") is Color fallback && fallback == Color.Gray;
        }
        Rule("JohnPeters.AnimalNametags", "livestock-label-tint",
            mod => NameplateColors(Lookup(mod, "AnimalNametags.ObjectPatches")));
        Rule("JohnPeters.NPCNametags", "villager-label-tint",
            mod => NameplateColors(Lookup(mod, "NPCNametags.ObjectPatches")));
    }
}
