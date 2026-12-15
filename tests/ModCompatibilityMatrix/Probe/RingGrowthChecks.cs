using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Shops;
using StardewValley.Objects;
using StardewValley.Menus;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Only the independent companion is scored. Both farms have the same
    // original GluttonyRing DLL and CP objects, including the starting ring.
    private void CheckRingGrowth(Action<string, string, Func<bool>> check)
    {
        const string id = "StarDuo.GluttonyCompanion";
        const string foods = id + "/Foods", buff = id + "/Growth";
        const string prefix = "(O)AlphaMeece.GluttonyRing_";
        const string apple = "(O)613", salad = "(O)196", egg = "(O)194";
        var player = Game1.player;
        CheckRoots();
        Require(!Context.IsMultiplayer && requested && loaded && !sleeping &&
            StardewModdingAPI.Constants.CurrentSavePath == Path.Combine(root, slot),
            "growth check requires a disposable single-player slot");

        bool Progress(Ring? ring, string stage, params string[] expected)
        {
            if (ring == null || ring.QualifiedItemId != prefix + stage ||
                !ring.modData.TryGetValue(foods, out string? stored) || string.IsNullOrEmpty(stored)) return false;
            var ids = stored.Split(',');
            return ids.Length == expected.Length && ids.ToHashSet(StringComparer.Ordinal).SetEquals(expected);
        }

        check(id, "growth-shop", () =>
        {
            var stock = Helper.GameContent.Load<Dictionary<string, ShopData>>("Data/Shops")
                .GetValueOrDefault("SeedShop")?.Items;
            return stock?.Count(i => i.ItemId == prefix + "PeckishRing") == 1 &&
                stock.Any(i => i.ItemId == prefix + "PeckishRing" && i.Price == 500);
        });

        check(id, "growth-foods", () =>
        {
            Require(player.rightRing.Value == null, "unexpected second ring");
            if (reloading)
            {
                // Observe the original equipped item and day-start bonus before
                // any equip, food or other action could repair the loaded state.
                var loadedRing = player.leftRing.Value;
                Log($"growth reload ring={loadedRing?.ItemId} attack={player.Attack} active={player.hasBuff(buff)}");
                return Progress(loadedRing, "StarvingRing", apple, salad, egg) && player.hasBuff(buff);
            }

            int free = player.Items.IndexOf(null);
            Require(free >= 0 && !player.isEating && !Game1.fadeToBlack &&
                player.leftRing.Value == null && !player.hasBuff(buff), "invalid feeding fixture");
            var initial = ItemRegistry.Create<Ring>(prefix + "PeckishRing");
            Require(initial.QualifiedItemId == prefix + "PeckishRing", "missing CP ring");
            int start = player.Attack, index = player.CurrentToolIndex;
            var grabbed = player.mostRecentlyGrabbedItem;
            var priorFood = player.itemToEat;
            var frozen = Game1.freezeControls;
            player.Equip(initial, player.leftRing);
            Require(player.leftRing.Value == initial && player.Attack == start && !player.hasBuff(buff),
                "starting ring state");

            void Eat(string foodId, int stack)
            {
                var food = ItemRegistry.Create<StardewValley.Object>(foodId, stack);
                Require(food.Edibility > 0 && food.Stack == stack, "expected edible stack");
                player.Items[free] = food;
                player.CurrentToolIndex = free;
                Require(player.ActiveObject == food, "food selection");
                player.mostRecentlyGrabbedItem = food;
                player.eatHeldObject();
                Require(player.isEating && player.itemToEat?.QualifiedItemId == foodId, "vanilla meal did not start");
                // Complete the game's own consumption callback synchronously.
                // Never mutate progress, attack, stack or the bonus in the probe.
                player.doneEating();
                Require(!player.isEating && player.Items[free] == food && food.Stack == stack - 1,
                    "vanilla meal must consume exactly one item");
                var equipped = player.leftRing.Value;
                Log($"growth eat={foodId} stack={stack}->{food.Stack} ring={equipped?.ItemId} attack={player.Attack - start} active={player.hasBuff(buff)}");
            }

            try
            {
                // Run all four meals on the negative control as well. Don't
                // short-circuit the sequence on a missing shop entry or bonus.
                Eat(apple, 3);
                bool first = Progress(player.leftRing.Value, "HungryRing", apple) &&
                    player.hasBuff(buff) && player.Attack == start + 1;
                Eat(apple, 2);
                bool duplicate = Progress(player.leftRing.Value, "HungryRing", apple) &&
                    player.hasBuff(buff) && player.Attack == start + 1;
                Eat(salad, 2);
                bool second = Progress(player.leftRing.Value, "HungryRing", apple, salad) &&
                    player.hasBuff(buff) && player.Attack == start + 1;
                Eat(egg, 2);
                bool third = Progress(player.leftRing.Value, "StarvingRing", apple, salad, egg) &&
                    player.hasBuff(buff) && player.Attack == start + 2;
                return first && duplicate && second && third;
            }
            finally
            {
                player.CurrentToolIndex = index;
                player.Items[free] = null;
                player.mostRecentlyGrabbedItem = grabbed;
                player.itemToEat = priorFood;
                Game1.freezeControls = frozen;
            }
        });

        check(id, "growth-reequip", () =>
        {
            var worn = player.leftRing.Value;
            Require(worn != null, "missing equipped test ring");
            int before = player.Attack;
            bool active = player.hasBuff(buff);
            var removed = player.Equip<Ring>(null!, player.leftRing);
            int after = player.Attack;
            bool detached = ReferenceEquals(worn, removed) && player.leftRing.Value == null &&
                !player.hasBuff(buff) && before - after == 2 &&
                Progress(removed, "StarvingRing", apple, salad, egg);
            // Leave this exact ring equipped across the overnight save.
            player.Equip(removed, player.leftRing);
            Log($"growth equip={before}->{after}->{player.Attack} active={active}->{player.hasBuff(buff)}");
            return active && detached && ReferenceEquals(worn, player.leftRing.Value) &&
                Progress(player.leftRing.Value, "StarvingRing", apple, salad, egg) &&
                player.Attack == before && player.hasBuff(buff);
        });

        // A second ring exercises a one-item stack on the other hand,
        // all five transitions and the max-level cap. Leave the first one
        // equipped for the overnight and restore its original food history.
        check(id, "growth-cap", () =>
        {
            int free = player.Items.IndexOf(null);
            Require(free >= 0 && player.rightRing.Value == null, "right-hand test requirements");
            var held = player.Equip<Ring>(null!, player.leftRing);
            var previousFood = player.itemToEat;
            var previousGrab = player.mostRecentlyGrabbedItem;
            var index = player.CurrentToolIndex;
            bool frozen = Game1.freezeControls;
            int attack = player.Attack;
            try
            {
                var fresh = ItemRegistry.Create<Ring>(prefix + "PeckishRing");
                fresh.modData["StarDuoQA.SceneCheck/extra"] = "keep";
                player.Equip(fresh, player.rightRing);
                var choices = new[] { "613", "196", "194", "634", "635", "636", "637", "638", "258",
                    "254", "400", "296", "410", "282", "398", "24", "192", "190", "16" }
                    .Select(n => "(O)" + n).Where(n => ItemRegistry.Create<StardewValley.Object>(n).Edibility > 0).Take(16).ToArray();
                Require(choices.Length == 16, "not enough distinct foods");
                bool ok = true;
                for (int n = 1; n <= choices.Length; n++)
                {
                    var food = ItemRegistry.Create<StardewValley.Object>(choices[n-1]);
                    player.Items[free] = food;
                    player.CurrentToolIndex = free;
                    player.mostRecentlyGrabbedItem = food;
                    player.eatHeldObject();
                    Require(player.isEating && player.itemToEat == food, "single-portion meal not started");
                    player.doneEating();
                    Require(!player.isEating && player.Items[free] == null, "single-portion meal not consumed");
                    int power = n switch { 1 or 2 => 1, < 6 => 2, < 10 => 3, < 15 => 4, _ => 5 };
                    string name = power switch { 1 => "HungryRing", 2 => "StarvingRing", 3 => "RavenousRing",
                        4 => "GluttonousRing", _ => "GluttonousRingTrue" };
                    var current = player.rightRing.Value;
                    ok &= Progress(current, name, choices.Take(Math.Min(15,n)).ToArray()) &&
                        player.Attack == attack + power && current != null && current.modData.TryGetValue("StarDuoQA.SceneCheck/extra", out var v) &&
                        v == "keep";
                    if (n is 1 or 3 or 6 or 10 or 15 or 16)
                        Log($"growth-cap foods={n} ring={current?.ItemId} attack={player.Attack - attack}");
                }
                // Equip the saved +2 alongside the +5. Removing the stronger
                // ring should restore +2, not clear it or stack the bonuses.
                player.Equip(held, player.leftRing);
                int both = player.Attack;
                player.Equip<Ring>(null!, player.rightRing);
                int lesser = player.Attack;
                player.Equip<Ring>(null!, player.leftRing);
                Log($"growth both={both-attack} afterRightOff={lesser-attack} afterBothOff={player.Attack-attack}");
                return ok && both == attack + 5 && lesser == attack + 2 &&
                    !player.hasBuff(buff) && player.Attack == attack;
            }
            finally
            {
                if (player.rightRing.Value != null) player.Equip<Ring>(null!, player.rightRing);
                player.Equip(held, player.leftRing);
                player.CurrentToolIndex = index;
                player.Items[free] = null;
                player.mostRecentlyGrabbedItem = previousGrab;
                player.itemToEat = previousFood;
                Game1.freezeControls = frozen;
            }
        });

        // Exercise the real shop's stock resolution, hit test and purchase.
        // Discard the product and restore the isolated farmer's wallet.
        check(id, "growth-buy", () =>
        {
            if (Game1.activeClickableMenu != null) return false;
            bool IsProduct(object? o) => o is Ring ring && ring.QualifiedItemId == prefix + "PeckishRing" && ring.Stack == 1;
            if (player.Items.Any(IsProduct)) return false;
            int before = player.Money;
            var subscriber = Game1.keyboardDispatcher.Subscriber;
            bool canMove = player.CanMove, menuOpen = player.hasMenuOpen.Value;
            int fade = Game1.timerUntilMouseFade;
            try
            {
                if (!Utility.TryOpenShopMenu("SeedShop", "Pierre", false) ||
                    Game1.activeClickableMenu is not ShopMenu shop || shop.ShopId != "SeedShop") return false;
                int index = shop.forSale.FindIndex(x => x is Ring r && r.QualifiedItemId == prefix + "PeckishRing");
                if (index < 0 || shop.forSaleButtons.Count == 0 || before < 500 || shop.heldItem != null) return false;
                // The constructor enables click protection. Run the menu's own
                // update code, without changing the timer or the game clock.
                var timer = HarmonyLib.AccessTools.Field(typeof(ShopMenu), "safetyTimer");
                int start = (int)timer.GetValue(shop)!;
                var step = TimeSpan.FromSeconds(1d / 60);
                for (int tick = 1; tick <= 60 && (int)timer.GetValue(shop)! > 0; tick++)
                    shop.update(new Microsoft.Xna.Framework.GameTime(step * tick, step));
                if (!ReferenceEquals(Game1.activeClickableMenu, shop)) return false;
                var stock = shop.itemPriceAndStock[shop.forSale[index]];
                Log($"growth shop guard={start}->{timer.GetValue(shop)} stock={stock.Stock} price={stock.Price} funds={before}");
                shop.currentItemIndex = Math.Min(index, Math.Max(0, shop.forSale.Count - shop.forSaleButtons.Count));
                var point = shop.forSaleButtons[index - shop.currentItemIndex].bounds.Center;
                var free = Enumerable.Range(0, player.Items.Count).Where(i => player.Items[i] == null).ToArray();
                shop.receiveLeftClick(point.X, point.Y);
                // SnappyMenus delivers straight to inventory. Cursor mode can
                // hold the purchase instead. Require exactly one delivery.
                bool cursor = IsProduct(shop.heldItem);
                var received = free.Where(i => IsProduct(player.Items[i])).ToArray();
                int count = player.Items.Count(IsProduct);
                Log($"growth buy charge={before-player.Money} cursor={cursor} matching={count} newSlots={received.Length}");
                bool purchased = stock.Price == 500 && before - player.Money == 500 &&
                    ((cursor && count == 0) || (shop.heldItem == null && count == 1 && received.Length == 1));
                if (cursor) shop.heldItem = null;
                foreach (int slot in received) player.Items[slot] = null;
                return purchased;
            }
            finally
            {
                if (Game1.activeClickableMenu != null) Game1.exitActiveMenu();
                if (player.Money != before) player.Money = before;
                Game1.keyboardDispatcher.Subscriber = subscriber;
                player.CanMove = canMove;
                player.hasMenuOpen.Value = menuOpen;
                Game1.timerUntilMouseFade = fade;
            }
        });
    }
}
