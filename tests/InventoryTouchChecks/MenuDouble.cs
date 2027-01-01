// Offline input checks. Model the menu's click boundary, not the game's tool data.
// The simulator exercises the same routes with actual game menus and items.
using Microsoft.Xna.Framework;
using StardewValley.Menus;
using StardewValley.Objects;

namespace Microsoft.Xna.Framework
{
    public readonly record struct Point(int X, int Y);
}

namespace StardewValley
{
    internal static class Game1
    {
        public static readonly Farmer player = new();
        public static IClickableMenu? activeClickableMenu;
    }

    internal sealed class Farmer
    {
        public Item?[] Items = new Item?[3];
        public int MaxItems => Items.Length;
        public Item? CursorSlotItem;
        public readonly (string Name, Ring? Value) leftRing = ("left", null), rightRing = ("right", null);
    }

    internal class Item
    {
        public int Stack = 1;
        public bool canStackWith(Item other) => this is Object && other is Object;
        public int addToStack(Item other)
        {
            int taken = Math.Min(999 - Stack, other.Stack);
            Stack += taken;
            return other.Stack - taken;
        }
    }

    internal class Object : Item;
    internal sealed class Tool(Object accepted) : Item
    {
        public Object? Attached;
        public bool canThisBeAttached(Object item) => item == accepted;
        public Object? attach(Object item)
        {
            if (!canThisBeAttached(item)) throw new InvalidOperationException("Incompatible attachment");
            var previous = Attached;
            Attached = item;
            return previous;
        }
    }
}

namespace StardewValley.Objects
{
    internal sealed class Ring : Item;
}

namespace StardewValley.Menus
{
    internal class IClickableMenu
    {
        public IClickableMenu? Child;
        public IClickableMenu? GetChildMenu() => Child;
        public virtual void receiveLeftClick(int x, int y, bool sound) => throw new NotSupportedException();
        public virtual void receiveRightClick(int x, int y, bool sound) => throw new NotSupportedException();
    }

    internal class GameMenu : IClickableMenu
    {
        public static bool forcePreventClose;
        public InventoryPage Page = new();
        public IClickableMenu GetCurrentPage() => Page;
        public readonly List<string> Clicks = [];
        public Action? AfterRight;

        public override void receiveLeftClick(int x, int y, bool sound)
        {
            Clicks.Add($"L{x}");
            var p = Game1.player;
            (p.Items[x], p.CursorSlotItem) = (p.CursorSlotItem, p.Items[x]);
        }

        public override void receiveRightClick(int x, int y, bool sound)
        {
            Clicks.Add($"R{x}");
            var p = Game1.player;
            p.CursorSlotItem = ((Tool)p.Items[x]!).attach((Object)p.CursorSlotItem!);
            AfterRight?.Invoke();
        }
    }

    internal class InventoryPage : IClickableMenu
    {
        public readonly InventoryMenu inventory = new();
        public readonly List<ClickableComponent> equipmentIcons = [];
    }

    internal class InventoryMenu
    {
        public IList<Item?> actualInventory = Game1.player.Items;
        public List<ClickableComponent> inventory = [new(0), new(1), new(2)];
        public int getInventoryPositionOfClick(int x, int y) => y == 0 ? x : -1;
    }

    internal sealed class ClickableComponent(int index)
    {
        public string name = index.ToString();
        public bool visible = true;
        public ClickableComponent bounds => this;
        public bool Contains(Point p) => p.Y == 0 && p.X == index;
    }
}
