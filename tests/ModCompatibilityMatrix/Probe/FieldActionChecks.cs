using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Menus;
using StardewValley.Minigames;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Run on a normal 30-tick boundary in the isolated matrix save. Invoke
    // individual handlers, never broadcast synthetic input to other mods.
    private void CheckFieldActions(Action<string,string,Func<bool>> check)
    {
        void Test(string id, string name, Func<IMod, bool> run) =>
            check(id, name, () => Helper.ModRegistry.Get(id) is { } info &&
                AccessTools.Property(info.GetType(), "Mod")?.GetValue(info) is IMod mod && run(mod));

        static void Call(IMod mod, string method, params object?[] args) =>
            AccessTools.Method(mod.GetType(), method).Invoke(mod, args);

        static ButtonPressedEventArgs Press(SButton key) =>
            (ButtonPressedEventArgs)Activator.CreateInstance(typeof(ButtonPressedEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object?[] { key, null, null }, null)!;

        static SButton BoundButton(IMod mod)
        {
            var config = AccessTools.Field(mod.GetType(), "Config").GetValue(mod)!;
            return (SButton)AccessTools.Property(config.GetType(), "Keybind").GetValue(config)!;
        }

        static bool WithConfig(IMod mod, string field, string property, object value, Func<bool> run)
        {
            var config = AccessTools.Field(mod.GetType(), field).GetValue(mod)!;
            var setting = AccessTools.Property(config.GetType(), property);
            var previous = setting.GetValue(config);
            try
            {
                setting.SetValue(config, value);
                return run();
            }
            finally { setting.SetValue(config, previous); }
        }

        var player = Game1.player;
        var tick = new UpdateTickedEventArgs();

        Test("Brogio.AutoPetter", "action-pet-multiplier", mod =>
            WithConfig(mod, "_config", "FriendshipMultiplier", 2f, () =>
            {
                if (Game1.timeOfDay >= 1900)
                    return false; // petting a sleeping animal starts a dialogue
                var actor = new Farmer { currentLocation = Game1.currentLocation };
                FarmAnimal Chicken(long id) => new FarmAnimal("White Chicken", id, player.UniqueMultiplayerID)
                    { currentLocation = Game1.currentLocation };
                var control = Chicken(61001);
                var animal = Chicken(61002);
                int before = control.friendshipTowardFarmer.Value, initial = animal.friendshipTowardFarmer.Value;
                control.pet(actor);
                Call(mod, "PetAnimalWithMultiplier", animal, actor);
                int gain = control.friendshipTowardFarmer.Value - before;
                return control.wasPet.Value && animal.wasPet.Value && gain > 0 &&
                    animal.friendshipTowardFarmer.Value - initial == gain * 2;
            }));

        Test("Goldenrevolver.DropItHotkey", "action-drop-stack", mod =>
        {
            var debris = Game1.currentLocation.debris;
            var baseline = debris.ToHashSet();
            var item = ItemRegistry.Create("(O)24", 3, 2);
            try
            {
                Call(mod, "DropItem", player, item);
                var added = debris.Where(d => !baseline.Contains(d)).ToArray();
                return added.Length == 1 && added[0].item is { QualifiedItemId: "(O)24", Stack: 3, Quality: 2 } &&
                    added[0].DroppedByPlayerID.Value == player.UniqueMultiplayerID && baseline.All(d => debris.Contains(d));
            }
            finally
            {
                foreach (var drop in debris.Where(d => !baseline.Contains(d)).ToArray())
                    debris.Remove(drop);
            }
        });

        Test("renny.infinitejunimocartlives", "action-junimo-lives", mod =>
        {
            if (Game1.currentMinigame != null || !tick.IsMultipleOf(30))
                return false;
            // Avoid the MineCart constructor changing map, music and controls.
            var game = (MineCart)RuntimeHelpers.GetUninitializedObject(typeof(MineCart));
            var current = AccessTools.Field(typeof(Game1), "_currentMinigame");
            var lives = AccessTools.Field(typeof(MineCart), "livesLeft");
            try
            {
                current.SetValue(null, game);
                lives.SetValue(game, 1);
                Call(mod, "Junimo_Lives", this, tick);
                if ((int)lives.GetValue(game)! != 3)
                    return false;
                lives.SetValue(game, 5);
                Call(mod, "Junimo_Lives", this, tick);
                return (int)lives.GetValue(game)! == 5;
            }
            finally { current.SetValue(null, null); }
        });

        Test("Goldenrevolver.JustRelax", "action-relax-regeneration", mod =>
        {
            bool sitting = player.isSitting.Value, paused = Game1.paused;
            bool pauseOnBlur = Game1.options.pauseWhenOutOfFocus;
            int health = player.health;
            float stamina = player.Stamina;
            try
            {
                Game1.options.pauseWhenOutOfFocus = false;
                player.isSitting.Value = true;
                player.Stamina = player.MaxStamina - 2;
                player.health = player.maxHealth - 2;
                Game1.paused = true;
                Call(mod, "RelaxHeal", this, tick);
                if (player.Stamina != player.MaxStamina - 2 || player.health != player.maxHealth - 2)
                    return false;
                Game1.paused = false;
                Call(mod, "RelaxHeal", this, tick);
                return player.Stamina == player.MaxStamina - 1 && player.health == player.maxHealth - 1;
            }
            finally
            {
                Game1.paused = paused;
                Game1.options.pauseWhenOutOfFocus = pauseOnBlur;
                player.isSitting.Value = sitting;
                player.health = health;
                player.Stamina = stamina;
            }
        });

        Test("holythesea.LightSwitch", "action-light-switch", mod =>
            WithConfig(mod, "Config", "EnableLight", false, () =>
            {
                var key = BoundButton(mod);
                if (key == SButton.None || !Context.CanPlayerMove ||
                    Game1.currentLocation.Name.StartsWith("UndergroundMine", StringComparison.Ordinal))
                    return false;
                var ambient = AccessTools.Field(typeof(Game1), "ambientLight");
                var previous = ambient.GetValue(null);
                var lighting = Game1.drawLighting;
                try
                {
                    ambient.SetValue(null, Color.Coral);
                    Game1.drawLighting = true;
                    Call(mod, "GameLoop_UpdateTicked", this, tick);
                    if (!Game1.drawLighting || !Color.Coral.Equals(ambient.GetValue(null)))
                        return false;
                    Call(mod, "Input_ButtonPressed", this, Press(key));
                    Call(mod, "GameLoop_UpdateTicked", this, tick);
                    return !Game1.drawLighting && Color.Transparent.Equals(ambient.GetValue(null));
                }
                finally
                {
                    ambient.SetValue(null, previous);
                    Game1.drawLighting = lighting;
                }
            }));

        Test("pheaux.mannequinroulette", "action-mannequin-swap", mod =>
            WithConfig(mod, "config", "includeFarmer", false, () =>
            {
                var actor = new Farmer();
                var mannequin = new Mannequin();
                actor.hat.Value = new Hat("0");
                mannequin.hat.Value = new Hat("1");
                Call(mod, "mqSwap", new NetObjectList<Mannequin> { mannequin }, actor);
                return mannequin.swappedWithFarmerTonight.Value && actor.hat.Value?.ItemId == "1" &&
                    mannequin.hat.Value?.ItemId == "0";
            }));

        Test("Poplinp.MysteryBoxCrusher", "action-box-crusher", mod =>
        {
            const string stat = "MysteryBoxesOpened";
            const string book = "GotMysteryBook";
            var count = Game1.stats.Get(stat);
            bool hadBook = player.mailReceived.Contains(book);
            var output = AccessTools.Method(mod.GetType(), "GetItemForMysteryBox");
            object?[] args = { ItemRegistry.Create("(BC)182"), ItemRegistry.Create("(O)MysteryBox"), true, null, player, null };
            try
            {
                if (output.Invoke(null, args) != null || count != Game1.stats.Get(stat))
                    return false;
                args[2] = false;
                return output.Invoke(null, args) is Item { Stack: > 0 } reward && args[5] == null &&
                    !ReferenceEquals(reward, args[1]) && Game1.stats.Get(stat) == count + 1 &&
                    (reward.QualifiedItemId != "(O)MysteryBox" || reward.Stack > 1); // nested boxes are valid loot
            }
            finally
            {
                Game1.stats.Set(stat, count);
                if (!hadBook)
                    player.mailReceived.Remove(book);
            }
        });

        Test("leroymilo.CatalogueFramework", "action-catalogue-shop", mod =>
        {
            if (Game1.activeClickableMenu != null)
                return false;
            var shops = (Dictionary<string,string>)AccessTools.Field(mod.GetType(), "shops").GetValue(null)!;
            var furniture = (Furniture)ItemRegistry.Create("(F)0");
            AccessTools.Property(typeof(Furniture), "Location").SetValue(furniture, Game1.currentLocation);
            bool known = shops.TryGetValue(furniture.ItemId, out var previous);
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            bool canMove = player.CanMove, menuOpen = player.hasMenuOpen.Value;
            var fade = Game1.timerUntilMouseFade;
            try
            {
                shops[furniture.ItemId] = "Catalogue";
                furniture.checkForAction(player, true);
                return Game1.activeClickableMenu == null && furniture.checkForAction(player, false) &&
                    Game1.activeClickableMenu is ShopMenu menu && menu.ShopId == "Catalogue" && menu.forSale.Count > 0;
            }
            finally
            {
                if (known) shops[furniture.ItemId] = previous!;
                else shops.Remove(furniture.ItemId);
                if (Game1.activeClickableMenu != null)
                    Game1.exitActiveMenu();
                Game1.keyboardDispatcher.Subscriber = subscriber;
                player.CanMove = canMove;
                player.hasMenuOpen.Value = menuOpen;
                Game1.timerUntilMouseFade = fade;
            }
        });

        Test("irocendar.PetRename", "action-pet-name", mod =>
        {
            if (Game1.activeClickableMenu != null)
                return false;
            var location = new GameLocation();
            var pet = new Pet(5, 5, "0", "Dog") { Name = "Before", Position = player.Position };
            // The pet and farmer use different footprints for their standing tiles.
            pet.Position += (player.Tile - pet.Tile) * Game1.tileSize;
            location.characters.Add(pet);
            var selected = AccessTools.Field(mod.GetType(), "_pet");
            var previous = selected.GetValue(mod);
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            bool canMove = player.CanMove, menuOpen = player.hasMenuOpen.Value;
            var fade = Game1.timerUntilMouseFade;
            void Find() => Call(mod, "CheckNearby", location, player.StandingPixel.X, player.StandingPixel.Y, player);
            try
            {
                pet.hideFromAnimalSocialMenu.Value = true;
                Find();
                if (Game1.activeClickableMenu != null)
                    return false;
                pet.hideFromAnimalSocialMenu.Value = false;
                Find();
                if (Game1.activeClickableMenu is not NamingMenu || !ReferenceEquals(selected.GetValue(mod), pet))
                    return false;
                Call(mod, "RenameAnimal", "After");
                return Game1.activeClickableMenu == null && pet.Name == "After";
            }
            finally
            {
                selected.SetValue(mod, previous);
                if (Game1.activeClickableMenu != null)
                    Game1.exitActiveMenu();
                Game1.keyboardDispatcher.Subscriber = subscriber;
                player.CanMove = canMove;
                player.hasMenuOpen.Value = menuOpen;
                Game1.timerUntilMouseFade = fade;
            }
        });

        Test("steventhorne.QuickHeal", "action-quick-heal", mod =>
        {
            var key = BoundButton(mod);
            int slot = player.Items.IndexOf(null);
            if (key == SButton.None || slot < 0 || player.isEating || player.UsingTool || Game1.activeClickableMenu != null ||
                player.Items.Take(slot).Any(i => i is SObject { Edibility: > 0 } && i.TypeDefinitionId == ItemRegistry.type_object))
                return false;
            var food = ItemRegistry.Create("(O)613", 2);
            int facing = player.FacingDirection, freeze = player.freezePause, health = player.health;
            float stamina = player.Stamina;
            bool canMove = player.CanMove, frozen = Game1.freezeControls;
            var previous = player.itemToEat;
            try
            {
                player.Items[slot] = food;
                Call(mod, "OnButtonPressed", this, Press(key == SButton.J ? SButton.G : SButton.J));
                if (food.Stack != 2 || player.isEating)
                    return false;
                Call(mod, "OnButtonPressed", this, Press(key));
                if (food.Stack != 1 || !player.isEating || player.itemToEat?.QualifiedItemId != "(O)613")
                    return false;
                Call(mod, "OnButtonPressed", this, Press(key));
                return ReferenceEquals(player.Items[slot], food) && food.Stack == 1;
            }
            finally
            {
                player.Items[slot] = null;
                if (player.isEating)
                {
                    player.completelyStopAnimatingOrDoingAction();
                    player.forceCanMove();
                }
                player.itemToEat = previous;
                player.isEating = false;
                player.freezePause = freeze;
                player.FacingDirection = facing;
                player.CanMove = canMove;
                Game1.freezeControls = frozen;
                player.health = health;
                player.Stamina = stamina;
            }
        });
    }
}
