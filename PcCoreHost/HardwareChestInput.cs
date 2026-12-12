#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

internal static partial class HardwareMenuInput
{
    // A normal PC chest click can move the stack and replace the menu all at once.
    // Keep ownership in the source slot until the user finishes the gesture.
    private sealed record ChestPress(ItemGrabMenu Menu, Chest Box, InventoryMenu From, InventoryMenu To,
        int Slot, Item Item, int Stack, int Quality, int Wheel)
    {
        internal bool Accepted;
        internal bool PlaySound;
        internal bool Dragging;
        internal bool OverTarget;
        internal bool CanDrop;
        internal TransferPreview Preview;
    }
    private static ChestPress? chestPress;

    internal static void CancelChest(ItemGrabMenu menu)
    {
        if (chestPress?.Menu==menu) Cancel();
    }

    private static bool Available(ItemGrabMenu menu,Chest box) =>
        ReferenceEquals(Game1.activeClickableMenu,menu) && menu.GetChildMenu()==null &&
        PcCompanion.DrawChest(menu) && !MobileHud.ChestOverlayModal &&
        !menu.shippingBin && !menu.essential && !menu.superEssential &&
        menu.heldItem==null && Game1.player.CursorSlotItem==null &&
        ReferenceEquals(menu.context as Chest ?? menu.sourceItem as Chest,box) &&
        ReferenceEquals(menu.inventory.actualInventory,Game1.player.Items) &&
        ReferenceEquals(menu.ItemsToGrabMenu.actualInventory,box.GetItemsForPlayer());

    private static int ChestSlot(InventoryMenu grid, Point point)
    {
        // Empty chest slots are visible even when clearNulls shortened the item list.
        // The upper grid can also be wider and larger than the farmer's backpack.
        int i=grid.getInventoryPositionOfClick(point.X,point.Y);
        if ((uint)i>=(uint)grid.inventory.Count || grid.inventory[i] is not { visible:true } slot ||
            !slot.bounds.Contains(point)) return -1;
        if (ReferenceEquals(grid.actualInventory,Game1.player.Items) && i>=Game1.player.MaxItems) return -1;
        return i;
    }

    private static bool ControlDown(KeyboardState keys) =>
        keys.IsKeyDown(Keys.LeftControl) || keys.IsKeyDown(Keys.RightControl);

    private static void ArmChest(ItemGrabMenu menu,Point point,int wheel)
    {
        if (menu.GetType()!=typeof(ItemGrabMenu) || menu.ItemsToGrabMenu?.GetType()!=typeof(InventoryMenu) ||
            menu.inventory?.GetType()!=typeof(InventoryMenu) || ControlDown(Keyboard.GetState()) ||
            (menu.context as Chest ?? menu.sourceItem as Chest) is not { } box || box.GetType()!=typeof(Chest) ||
            box.SpecialChestType!=0 || !Available(menu,box)) return;
        var from=menu.inventory;
        var to=menu.ItemsToGrabMenu;
        int i=ChestSlot(from,point);
        if (i<0)
        {
            (from,to)=(to,from);
            i=ChestSlot(from,point);
        }
        if ((uint)i>=(uint)from.actualInventory.Count || from.actualInventory[i] is not Item item) return;
        chestPress=new(menu,box,from,to,i,item,item.Stack,item.Quality,wheel);
        owner=menu;
    }

    public static bool BeforeChestClick(ItemGrabMenu __instance,int x,int y,bool playSound)
    {
        if (chestPress is not { } press || !ReferenceEquals(press.Menu,__instance)) return true;
        if (press.Accepted || !HostedInputDevices.HardwarePointerActive ||
            !Available(__instance,press.Box) || ChestSlot(press.From,new Point(x,y))!=press.Slot)
        {
            Cancel();
            return true;
        }
        // A press swallowed by SMAPI or a modal must not cause a transfer on release.
        press.Accepted=true;
        press.PlaySound=playSound;
        return false;
    }

    // A transfer targets a container, not the particular cell under the pointer.
    // Never use addItem as a preview: it mutates stacks and removes empty slots.
    private static bool CanReceive(ChestPress press)
    {
        if (press.To==press.Menu.inventory)
            return Game1.player.couldInventoryAcceptThisItem(press.Item);
        var items=press.To.actualInventory;
        if (items.Count<press.Box.GetActualCapacity()) return true;
        for (int i=0;i<items.Count;i++)
        {
            var slot=items[i];
            if (slot==null || (slot.Stack<slot.maximumStackSize() && slot.canStackWith(press.Item)))
                return true;
        }
        return false;
    }

    private static void AdvanceChest(ChestPress press,MouseState mouse,Point point)
    {
        var menu=press.Menu;
        var keys=Keyboard.GetState();
        if (!press.Accepted || mouse.ScrollWheelValue!=press.Wheel || ShiftDown(keys) || ControlDown(keys) ||
            !Available(menu,press.Box) ||
            !(ReferenceEquals(menu.inventory,press.From) && ReferenceEquals(menu.ItemsToGrabMenu,press.To) ||
              ReferenceEquals(menu.ItemsToGrabMenu,press.From) && ReferenceEquals(menu.inventory,press.To)) ||
            (uint)press.Slot>=(uint)press.From.actualInventory.Count ||
            !ReferenceEquals(press.From.actualInventory[press.Slot],press.Item) ||
            press.Item.Stack!=press.Stack || press.Item.Quality!=press.Quality)
        { Cancel(); return; }
        if (inputScale!=Game1.options.uiScale || ChestSlot(press.From,start)!=press.Slot ||
            !HostedInputDevices.TryGetPrimaryPath(contact,out var min,out var max,out _))
        { Cancel(); return; }

        // The release position alone can't distinguish a click from a cancelled
        // out-and-back. Use the same eight UI pixels for preview and commitment.
        press.Dragging |= !Inside(new Rectangle(start.X-7,start.Y-7,15,15),min,max) ||
            !Inside(press.From.inventory[press.Slot].bounds,min,max);
        int target = ChestSlot(press.To,point);
        bool released = mouse.LeftButton==ButtonState.Released;
        press.OverTarget = target >= 0;
        if (press.Preview.NeedsCheck(target,press.To.actualInventory.Count,Environment.TickCount64,released))
            press.CanDrop = CanReceive(press);
        else if (!press.OverTarget)
            press.CanDrop = false;
        if (!released) return;
        Cancel();
        if (Game1.oldMouseState.LeftButton!=ButtonState.Pressed) return;
        if (!press.CanDrop && (press.Dragging || ChestSlot(press.From,point)!=press.Slot)) return;
        // The destination is a container. Let Stardew choose the stack and handle
        // capacity, special items, sounds and any callbacks installed by mods.
        menu.receiveLeftClick(start.X,start.Y,press.PlaySound);
    }

    private static void DrawTransferFrame(SpriteBatch b,InventoryMenu grid,bool accepts)
    {
        var slots=grid.inventory;
        int count=ReferenceEquals(grid.actualInventory,Game1.player.Items)
            ? Math.Min(slots.Count,Game1.player.MaxItems) : slots.Count;
        Rectangle bounds=Rectangle.Empty;
        for (int i=0;i<count;i++)
            if (slots[i] is { visible:true } slot)
                bounds=bounds.IsEmpty ? slot.bounds : Rectangle.Union(bounds,slot.bounds);
        if (bounds.IsEmpty) return;

        var pixel=Game1.staminaRect;
        Color ink=accepts ? new Color(52,93,30) : new Color(120,36,26);
        Color light=accepts ? new Color(183,239,85) : new Color(255,110,79);
        bounds.Inflate(3,3);
        void Edge(int x,int y,int width,int height,Color c) =>
            b.Draw(pixel,new Rectangle(x,y,width,height),c);
        void Border(Rectangle r,Color c,int t)
        {
            Edge(r.Left,r.Top,t,r.Height,c);
            Edge(r.Right-t,r.Top,t,r.Height,c);
            Edge(r.Left+t,r.Top,r.Width-2*t,t,c);
            Edge(r.Left+t,r.Bottom-t,r.Width-2*t,t,c);
        }
        Border(bounds,ink,4);
        bounds.Inflate(-1,-1);
        Border(bounds,light,2);
    }

    public static void DrawChestDrag(ItemGrabMenu __instance,SpriteBatch b)
    {
        if (chestPress is not { Accepted:true } press || !ReferenceEquals(press.Menu,__instance) ||
            !HostedInputDevices.HardwarePointerActive || !Available(__instance,press.Box)) return;
        var p=Game1.getMousePosition(true);
        if (!press.Dragging) return;
        if (press.OverTarget) DrawTransferFrame(b,press.To,press.CanDrop);
        press.Item.drawInMenu(b,new Vector2(p.X-32,p.Y-48),1f,.85f,1f,StackDrawType.Hide,Color.White,false);
    }
}
#endif
