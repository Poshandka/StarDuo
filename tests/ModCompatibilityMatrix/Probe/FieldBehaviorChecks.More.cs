using System.Reflection;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Minigames;
using StardewValley.Tools;
using StardewValley.Triggers;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void CheckFieldMoreBehaviors(Action<string,string,Func<bool>> check)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;

        // A rule tests one handler with controlled inputs, not its normal
        // invocation from the UI. Keep those checks separate from gameplay.
        void Rule(string id, string name, Func<object, bool> run)
        {
            check(id, "rule-" + name, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                return info != null && HarmonyLib.AccessTools.Property(info.GetType(), "Mod")
                    ?.GetValue(info) is IMod mod && run(mod);
            });
        }
        static Type TypeIn(object mod, string name) => mod.GetType().Assembly.GetType(name, true)!;
        static object? Invoke(object target, string name, params object?[] args)
        {
            var type = target as Type ?? target.GetType();
            var method = type.GetMethod(name, Any) ?? throw new MissingMethodException(type.FullName, name);
            return method.Invoke(method.IsStatic ? null : target, args);
        }

        check("Poplinp.DinoMayoTweak", "dino-price", () =>
        {
            // Book_Artifact uses a simple Stats dictionary. No skill gain,
            // sale, mail or achievement events are needed to test the price.
            if (Game1.IsMultiplayer) return false;
            const string book = "Book_Artifact";
            var stats = Game1.player.stats;
            uint before = stats.Get(book);
            var price = typeof(SObject).GetMethod("getPriceAfterMultipliers", Any)!;
            float Value(string id) => (float)price.Invoke(ItemRegistry.Create(id),
                new object[] { 100f, Game1.player.UniqueMultiplayerID })!;
            try
            {
                stats.Set(book, 0u);
                float dino = Value("(O)807"), plain = Value("(O)306");
                stats.Set(book, 1u);
                return dino > 0 && Math.Abs(Value("(O)807") - dino * 3f) < .001f &&
                       Math.Abs(Value("(O)306") - plain) < .001f;
            }
            finally { stats.Set(book, before); }
        });
        check("InitiaNova.LazyDays", "clock-rate", () =>
            Game1.realMilliSecondsPerGameMinute == 60000 &&
            Game1.realMilliSecondsPerGameTenMinutes == 600000);

        Rule("Saah.AlwaysShowBarValues", "health-stamina", mod =>
        {
            var type = TypeIn(mod, "AlwaysShowBarValues.StatBoxes.MainBox");
            var box = Activator.CreateInstance(type, true)!;
            bool Matches(string member, int current, int maximum)
            {
                var bar = type.BaseType!.GetProperty(member, Any)!.GetValue(box)!;
                var text = (string)bar.GetType().GetField("StatusString", Any)!.GetValue(bar)!;
                return text == $"{current}/{maximum}";
            }
            return Invoke(box, "UpdateCurrentStats") is true &&
                   Matches("TopValue", Game1.player.health, Game1.player.maxHealth) &&
                   Matches("BottomValue", (int)Game1.player.Stamina, Game1.player.MaxStamina);
        });
        Rule("Jboss.Chatter", "chat-day", mod =>
        {
            if (Game1.IsMultiplayer) return false;
            var signs = mod.GetType().GetField("_showWhenNPCNeedsChat", Any)!.GetValue(mod)!;
            var npc = Game1.getCharacterFromName("Abigail");
            if (npc == null || npc.isSleeping.Value || !npc.CanSocialize) return false;
            var friends = Game1.player.friendshipData;
            bool exists = friends.TryGetValue(npc.Name, out var friendship);
            friendship ??= new Friendship(0);
            bool old = friendship.TalkedToToday;
            bool Visible() => Invoke(signs, "ShouldShowChatIndicatorFor", npc) is true;
            try
            {
                if (!exists) friends[npc.Name] = friendship;
                friendship.TalkedToToday = false;
                if (!Visible()) return false;
                friendship.TalkedToToday = true;
                return !Visible();
            }
            finally
            {
                if (exists) friendship.TalkedToToday = old;
                else friends.Remove(npc.Name);
            }
        });
        Rule("Kree.CommunityCenterPins", "pin-item", mod =>
        {
            var resolver = mod.GetType().GetField("bundleResolver", Any)!.GetValue(mod)!;
            var line = TypeIn(mod, "CommunityCenterPins.BundleRequirementLine");
            bool Matches(string id, bool valid)
            {
                var row = Activator.CreateInstance(line, new object?[] { "Parsnip", 5, id, 2, null });
                object?[] args = { row, null };
                var created = Invoke(resolver, "TryCreateItem", args) is true;
                if (!valid) return !created && args[1] == null;
                return created && args[1] is Item item && item.QualifiedItemId == id &&
                       item.Stack == 5 && item.Quality == 2;
            }
            return Matches("(O)24", true) && Matches("", false);
        });
        Rule("binarynova.levelupnotifications", "level-notice", mod =>
        {
            // Divert HUD notifications to a private list for this synchronous
            // handler sequence. Never change the player's real skill levels.
            var counter = mod.GetType().GetField("numOfLevelUpsToday", Any)!;
            var old = counter.GetValue(mod);
            var messages = Game1.hudMessages;
            void Level(int from, int to)
            {
                var args = Activator.CreateInstance(typeof(LevelChangedEventArgs), Any, null,
                    new object[] { Game1.player, default(StardewModdingAPI.Enums.SkillType), from, to }, null);
                Invoke(mod, "Player_LevelChanged", null, args);
            }
            void Reset() => Invoke(mod, "ResetLevelUpCounter", null, EventArgs.Empty);
            try
            {
                Game1.hudMessages = new List<HUDMessage>();
                Reset();
                Level(2, 1);
                Level(1, 2);
                if (Game1.hudMessages.Count != 0 || counter.GetValue(mod) is not 1) return false;
                Level(2, 3);
                if (Game1.hudMessages.Count != 1 || counter.GetValue(mod) is not 2) return false;
                Reset();
                return counter.GetValue(mod) is 0;
            }
            finally
            {
                Game1.hudMessages = messages;
                counter.SetValue(mod, old);
            }
        });
        Rule("selph.SpookyVoidChickens", "egg-rewards", mod =>
        {
            if (!Context.IsMainPlayer || Game1.IsMultiplayer) return false;
            const string prefix = "selph.SpookyVoidChickensCP.";
            var type = mod.GetType();
            var eggs = type.GetField("eggsCollected", Any)!;
            var old = eggs.GetValue(null);
            var key = (string)type.GetProperty("VoidArenaHighScoreKey", Any)!.GetValue(null)!;
            var scores = Game1.player.modData;
            var mail = Game1.player.mailForTomorrow;
            // Use only untouched fixtures. Do not overwrite existing rewards.
            string[] rewards = { "RewardBronze", "RewardSilver", "RewardGold", "RewardMAX",
                                 "VoidTribe", "VoidTribe2" };
            if (scores.ContainsKey(key) || rewards.Any(s => Game1.player.hasOrWillReceiveMail(prefix + s)))
                return false;
            bool Earn(int count, int previous, string reward)
            {
                eggs.SetValue(null, count);
                object[] args = { 0 };
                return Invoke(type, "UpdateHighScore", args) is true && (int)args[0] == previous &&
                       scores[key] == count.ToString() && mail.Contains(prefix + reward);
            }
            try
            {
                return Earn(49, 0, "RewardBronze") && !mail.Contains(prefix + "RewardSilver") &&
                       Earn(50, 49, "RewardSilver") && !mail.Contains(prefix + "RewardGold") &&
                       Earn(100, 50, "RewardGold") && !mail.Contains(prefix + "RewardMAX") &&
                       Earn(200, 100, "RewardMAX");
            }
            finally
            {
                eggs.SetValue(null, old);
                scores.Remove(key);
                foreach (string reward in rewards) mail.Remove(prefix + reward);
            }
        });
        Rule("gulewei.StardewValleyPrairieKingStarterKit", "arcade-pickups", mod =>
        {
            // Don't construct a running arcade game: its constructor resets
            // game state. This helper only reads/writes powerupDuration and
            // appends to the empty minigame powerup list.
            if (Game1.currentMinigame != null || AbigailGame.powerups.Count != 0) return false;
            var game = (AbigailGame)System.Runtime.Serialization.FormatterServices
                .GetUninitializedObject(typeof(AbigailGame));
            game.powerupDuration = 5;
            try
            {
                Invoke(mod, "InitAbigailGamePowerups", game);
                return game.powerupDuration == 5000 && AbigailGame.powerups.Count == 2 &&
                       AbigailGame.powerups[0].which == AbigailGame.POWERUP_SPEED &&
                       AbigailGame.powerups[1].which == AbigailGame.POWERUP_SPREAD;
            }
            finally { AbigailGame.powerups.Clear(); }
        });
        Rule("Pixeltica.SMAPI.Tool_Bundles", "upgrade-guard", mod =>
        {
            // Validation only. The fixture does not grant tools, open menus
            // or load optional Content Patcher animation assets.
            const string command = "Pixeltica_ApplyToolUpgrade";
            if (!TriggerActionManager.TryValidateActionExists(command, out _)) return false;
            var type = TypeIn(mod, "ToolUpgradeBundles.ToolUpgradeHandler");
            bool Reject(string id, string upgrade, string reason)
            {
                object?[] args = { new[] { command, id, upgrade }, null, null };
                return Invoke(type, "ApplyToolUpgrade", args) is false &&
                       args[2] is string error && error.Contains(reason, StringComparison.Ordinal);
            }
            return Reject("(T)StarDuoMissingTool", "(T)CopperAxe", "required tool") &&
                   Reject("not-a-level", "(T)CopperTrashCan", "Expected an integer");
        });

        Rule("Torsang.FarmingToolsPatch", "charged-rectangle", mod =>
        {
            // Use a distinct, non-vanilla area on a detached farmer. Check
            // the patched game method, not merely the postfix in isolation.
            var config = mod.GetType().GetField("config", Any)!;
            var old = config.GetValue(null);
            var fixture = Activator.CreateInstance(config.FieldType, true)!;
            var matrix = (int[,])config.FieldType.GetField("modT", Any)!.GetValue(fixture)!;
            for (int i = 0; i < matrix.GetLength(0); i++)
            {
                matrix[i, 0] = 4;
                matrix[i, 1] = 1;
            }
            var who = new Farmer { FacingDirection = 1 };
            var can = new WateringCan();
            if (who.Items.Count == 0) who.Items.Add(can);
            else who.Items[0] = can;
            who.CurrentToolIndex = 0;
            var origin = new Vector2(8, 8);
            try
            {
                config.SetValue(null, fixture);
                var tiles = (List<Vector2>)typeof(Tool).GetMethod("tilesAffected", Any)!
                    .Invoke(can, new object[] { origin, 2, who })!;
                var expected = from x in Enumerable.Range(0, 4)
                               from y in Enumerable.Range(-1, 3)
                               select origin + new Vector2(x, y);
                return tiles.Count == 12 && tiles.ToHashSet().SetEquals(expected);
            }
            finally { config.SetValue(null, old); }
        });
        Rule("BarleyZP.FunctionalWishingWell.Code", "well-refill", mod =>
        {
            // No Content Patcher pack required. The fixture supplies the
            // well's qualified ID without placing anything on the real map.
            var location = new GameLocation();
            var well = new SObject();
            well.bigCraftable.Value = true;
            typeof(Item).GetProperty("ItemId", Any)!.SetValue(well, "BarleyZP.FunctionalWishingWell_WishingWell");
            location.objects[new Vector2(2, 3)] = well;
            bool Refill(int x)
            {
                object[] args = { location, x, 3, false };
                Invoke(mod, "CanRefillWateringCanOnTile_Postfix", args);
                return (bool)args[3];
            }
            if (!Refill(2) || Refill(3)) return false;
            well.isTemporarilyInvisible = true;
            return !Refill(2);
        });
        Rule("Zamiel.ShiftToolbarWhenPaused", "swap-binding", mod =>
        {
            bool Match(SButton button) =>
                Invoke(mod, "ButtonPressedMatchesConfiguredToolbarSwapButton", button) is true;
            var original = Game1.options.toolbarSwap;
            // Compare the binding itself. InputButton.ToString is localized;
            // comparing its label to SButton repeats the bug under test.
            var bound = original.Select(b => b.mouseLeft ? SButton.MouseLeft :
                b.mouseRight ? SButton.MouseRight : (SButton)b.key).Where(b => b != SButton.None).ToHashSet();
            bool matches = bound.Count != 0 && bound.All(Match);
            bool other = Enum.GetValues<SButton>().Any(b => !bound.Contains(b) && Match(b));
            bool alternate, pointer;
            try
            {
                Game1.options.toolbarSwap = new[] { new InputButton(Microsoft.Xna.Framework.Input.Keys.F8) };
                alternate = Match(SButton.F8) && !Match(SButton.F7);
                Game1.options.toolbarSwap = new[] { new InputButton(mouseLeft: false) };
                pointer = Match(SButton.MouseRight) && !Match(SButton.MouseLeft) && !Match(SButton.None);
            }
            finally { Game1.options.toolbarSwap = original; }
            int translated = original.Count(b => b.ToString() != b.key.ToString());
            Log($"swap-check slots={original.Length} translated={translated} default={matches} unrelated={other} alternate={alternate} pointer={pointer}");
            return matches && !other && alternate && pointer;
        });
        Rule("Zamiel.ShiftToolbarWhenPaused", "swap-paused-rows", mod =>
        {
            var player = Game1.player;
            if (Game1.activeClickableMenu != null || player.Items.Count < 12 || Game1.IsMultiplayer) return false;
            var items = player.Items.ToArray();
            int index = player.CurrentToolIndex;
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            var binding = Game1.options.toolbarSwap;
            void Press(SButton key) => Invoke(mod, "OnButtonPressed", null,
                Activator.CreateInstance(typeof(ButtonPressedEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object?[] { key, null, null }, null)!);
            try
            {
                // Two distinct rows, no changes to the farmer's backpack upgrades.
                player.Items.Clear();
                for (int i = 0; i < 24; i++) player.Items.Add(null);
                var first = ItemRegistry.Create("(O)388");
                var second = ItemRegistry.Create("(O)390");
                player.Items[0] = first;
                player.Items[12] = second;
                player.CurrentToolIndex = 1;
                Game1.options.toolbarSwap = new[] { new InputButton(Microsoft.Xna.Framework.Input.Keys.F8) };
                Press(SButton.F8);
                if (player.Items[0] != first) return false;
                Game1.activeClickableMenu = new StardewValley.Menus.GameMenu();
                Press(SButton.F7);
                if (player.Items[0] != first) return false;
                Press(SButton.F8);
                if (player.Items[0] != second || player.Items[12] != first) return false;
                Press(SButton.F8);
                return player.Items.Count == 24 && player.Items[0] == first && player.Items[12] == second;
            }
            finally
            {
                Game1.activeClickableMenu = null;
                Game1.keyboardDispatcher.Subscriber = subscriber;
                Game1.options.toolbarSwap = binding;
                player.Items.Clear();
                player.Items.AddRange(items);
                player.CurrentToolIndex = index;
            }
        });
        Rule("MindMeltMax.UnbreakableTackles", "rod-durability", mod =>
        {
            var patches = TypeIn(mod, "UnbreakableTackles.Patches");
            var rod = new FishingRod(3);
            var bait = (SObject)ItemRegistry.Create("(O)685", 3);
            var tackle = (SObject)ItemRegistry.Create("(O)686");
            rod.attachments[0] = bait;
            rod.attachments[1] = tackle;
            object[] args = { rod, 0 };
            Invoke(patches, "doDoneFishingPrefix", args);
            if ((int)args[1] != 3 || bait.Stack != 4) return false;
            tackle.uses.Value = 3;
            Invoke(patches, "doDoneFishingPostfix", args);
            return bait.Stack == 3 && tackle.uses.Value == 2;
        });
        Rule("Darkmushu.UnifiedExperienceSystem", "xp-thresholds", mod =>
        {
            for (int level = 1; level <= 10; ++level)
            {
                int needed = (int)Invoke(mod, "UESgetBaseExperienceForLevel", level)!;
                if (needed != Farmer.getBaseExperienceForLevel(level) ||
                    (int)Invoke(mod, "UESlevelFromXp", needed - 1)! != level - 1 ||
                    (int)Invoke(mod, "UESlevelFromXp", needed)! != level)
                    return false;
            }
            return true;
        });
        Rule("ZEMWYK.IamSportsStudents", "max-stamina", mod =>
        {
            if (Game1.IsMultiplayer) return false;
            var max = Game1.player.maxStamina;
            int old = max.Value;
            try
            {
                // Never call the tick handler; it writes the mod's global data.
                Invoke(mod, "ApplyPermanentStaminaIncrease", 3);
                if (max.Value != old + 3) return false;
                Invoke(mod, "LoadPermanentExtraStamina", old + 1);
                return max.Value == old + 1;
            }
            finally { max.Value = old; }
        });
    }
}
