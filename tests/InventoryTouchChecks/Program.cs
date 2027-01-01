using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;
using Attachment = StardewValley.Object;

int checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {++checks} {name}");
}

Point start = new(0, 0), end = new(1, 0);
var player = Game1.player;
var bait = new Attachment { Stack = 7 };
var previous = new Attachment();
var tool = new Tool(bait);
var menu = new GameMenu();
Game1.activeClickableMenu = menu;
var grid = menu.Page.inventory;
player.Items[1] = tool;
bool Secondary(bool hold = false) => InventoryTouch.SecondaryTap(menu, end, end, hold);
Check(!Secondary(), "empty hand never detaches on a short tap");
Check(Secondary(true), "hold acts as one right click");
Check(!InventoryTouch.SecondaryTap(menu, start, end, true), "long press must end on the same slot");
player.CursorSlotItem = previous;
Check(!Secondary(), "incompatible material keeps normal click");
player.CursorSlotItem = bait;
Check(Secondary(), "compatible attachment requests secondary click");
grid.inventory[1].visible = false;
Check(!Secondary(true), "hidden slot");
grid.inventory[1].visible = true;
grid.actualInventory = new Item?[] { null, tool };
Check(!Secondary(true), "foreign inventory");
grid.actualInventory = player.Items;
menu.Page.Child = new IClickableMenu();
Check(!Secondary(), "dialog covers page");
menu.Page.Child = null;
GameMenu.forcePreventClose = true;
Check(!Secondary(), "locked menu");
GameMenu.forcePreventClose = false;
Check(InventoryTouch.Capture(menu, start) == null, "do not claim an existing cursor item");

InventoryTouch.Drag PickUp()
{
    menu.Clicks.Clear();
    tool.Attached = previous;
    player.Items[0] = bait;
    player.CursorSlotItem = null;
    var drag = InventoryTouch.Capture(menu, start) ?? throw new Exception("missing source");
    menu.receiveLeftClick(0, 0, true);
    return drag;
}

InventoryTouch.Finish(menu, PickUp(), start, end);
Check(menu.Clicks.SequenceEqual(["L0", "R1", "L0"]) && tool.Attached == bait &&
    player.Items[0] == previous && player.Items[1] == tool && player.CursorSlotItem == null,
    "one attachment and one return, never a second drop");
var single = PickUp();
tool.Attached = null;
InventoryTouch.Finish(menu, single, start, end);
Check(menu.Clicks.SequenceEqual(["L0", "R1"]) && player.CursorSlotItem == null &&
    player.Items[0] == null && tool.Attached == bait, "empty tool consumes the attachment once");

foreach (Point? target in new Point?[] { null, new(-1, -1), start })
{
    InventoryTouch.Finish(menu, PickUp(), start, target);
    Check(player.Items[0] == bait && player.CursorSlotItem == null && tool.Attached == previous,
        $"cancel or return to source {target}");
}

var changed = PickUp();
player.CursorSlotItem = new Item();
InventoryTouch.Finish(menu, changed, start, end);
Check(menu.Clicks.Count == 1 && tool.Attached == previous, "changed cursor");
var stale = PickUp();
var page = menu.Page;
menu.Page = new InventoryPage();
InventoryTouch.Finish(menu, stale, start, end);
Check(menu.Clicks.Count == 1 && player.CursorSlotItem == bait, "different page");
menu.Page = page;
var other = new Item();
menu.AfterRight = () => player.Items[0] = other;
InventoryTouch.Finish(menu, PickUp(), start, end);
Check(player.Items[0] == other && player.CursorSlotItem == previous, "callback filled source");
menu.AfterRight = null;

var swap = PickUp();
player.Items[1] = other;
InventoryTouch.Finish(menu, swap, start, end);
Check(player.Items[0] == other && player.Items[1] == bait && player.CursorSlotItem == null,
    "ordinary drag swaps through stock clicks");
player.Items[0] = bait;
player.Items[1] = tool;
tool.Attached = previous;
InventoryTouch.MoveSlot(player.Items, 0, 1);
Check(player.Items[0] == previous && tool.Attached == bait && player.Items[1] == tool,
    "toolbar and companion return the displaced item to the source");
