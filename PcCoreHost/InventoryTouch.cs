#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using SObject = StardewValley.Object;

// Ask the tool about its actual slots, including those provided by mods.
// A null cursor means "detach" to the game and must never match a short tap.
internal static class InventoryTouch
{
    private static Tool? AcceptingTool(Item? held, Item? target) =>
        held is SObject item && target is Tool tool && tool.canThisBeAttached(item) ? tool : null;

    // The toolbar and companion bag have no open InventoryPage or cursor.
    internal static void MoveSlot(IList<Item?> items, int from, int to)
    {
        var item = items[from];
        var target = items[to];
        if (item is SObject attachment && AcceptingTool(attachment, target) is { } tool)
            items[from] = tool.attach(attachment);
        else if (item != null && target != null && target.canStackWith(item))
        {
            item.Stack = target.addToStack(item);
            if (item.Stack == 0) items[from] = null;
        }
        else (items[from], items[to]) = (target, item);
    }

#if !MACOS_PC_CORE
    private static InventoryPage? Bag(IClickableMenu menu)
    {
        if (menu.GetType() != typeof(GameMenu) || menu != Game1.activeClickableMenu ||
            GameMenu.forcePreventClose || menu.GetChildMenu() != null ||
            ((GameMenu)menu).GetCurrentPage() is not InventoryPage page ||
            page.GetType() != typeof(InventoryPage) || page.GetChildMenu() != null ||
            page.inventory.GetType() != typeof(InventoryMenu) ||
            !ReferenceEquals(page.inventory.actualInventory, Game1.player.Items)) return null;
        return page;
    }

    private readonly record struct Slot(ClickableComponent Cell, Item? Item, bool Worn = false);

    private static Slot? Find(InventoryPage page, Point point, bool rings = false)
    {
        if (rings)
            foreach (var icon in page.equipmentIcons)
            {
                if (!icon.visible || !icon.bounds.Contains(point)) continue;
                if (icon.name == "Left Ring") return new(icon, Game1.player.leftRing.Value, true);
                if (icon.name == "Right Ring") return new(icon, Game1.player.rightRing.Value, true);
            }
        var grid = page.inventory;
        int index = grid.getInventoryPositionOfClick(point.X, point.Y);
        if (index < 0 || index >= Game1.player.MaxItems || index >= grid.actualInventory.Count ||
            index >= grid.inventory.Count || grid.inventory[index] is not { visible: true } cell ||
            !cell.bounds.Contains(point)) return null;
        return new(cell, grid.actualInventory[index]);
    }

    internal static bool SecondaryTap(IClickableMenu menu, Point origin, Point end, bool longPress)
    {
        if (Bag(menu) is not { } page || Find(page, end) is not { } slot) return false;
        return AcceptingTool(Game1.player.CursorSlotItem, slot.Item) != null ||
            (longPress && Find(page, origin)?.Cell == slot.Cell);
    }

    internal readonly record struct Drag(InventoryPage Page, ClickableComponent Source, Item Item, bool Worn);

    internal static Drag? Capture(IClickableMenu menu, Point origin)
    {
        if (Game1.player.CursorSlotItem != null || Bag(menu) is not { } page ||
            Find(page, origin, rings: true) is not { Item: { } item } slot) return null;
        return new(page, slot.Cell, item, slot.Worn);
    }

    internal static void Finish(IClickableMenu menu, Drag drag, Point origin, Point? destination)
    {
        bool EmptySource() => Bag(menu) == drag.Page &&
            Find(drag.Page, origin, rings: true) is { Item: null } source && source.Cell == drag.Source;
        if (!ReferenceEquals(Game1.player.CursorSlotItem, drag.Item) || !EmptySource()) return;

        // Leave the game's inventory, equipment effects and attachment rules in charge.
        if (destination is Point end && Find(drag.Page, end, rings: drag.Item is Ring) is { } target &&
            (!drag.Worn || target.Item is null or Ring))
        {
            if (AcceptingTool(drag.Item, target.Item) != null) menu.receiveRightClick(end.X, end.Y, true);
            else menu.receiveLeftClick(end.X, end.Y, true);
        }

        // Cancellation, a displaced attachment or the rest of a full stack.
        // A callback may have changed the menu or filled the source by now.
        if (Game1.player.CursorSlotItem is { } held && (!drag.Worn || held is Ring) && EmptySource())
            menu.receiveLeftClick(origin.X, origin.Y, true);
    }
#endif
}
#endif
