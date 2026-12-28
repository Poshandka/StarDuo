#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

// Handle pointer gestures on stock menus. Placement, transfers, stack splits
// and purchases still run through the original menu methods.
internal static partial class HardwareMenuInput
{
    private static IClickableMenu? owner;
    private static InventoryMenu? source;
    private static Item? dragged;
    private static int sourceSlot;
    private static ISalable? product;
    private static int row, stockIndex, money, purchaseWheel;
    private static int purchasePrice, purchaseStock, purchasePack, purchaseKeys;
    private static bool awaitingPurchase;
    private static object? scrollPage;
    private static long due;
    private static Point start;
    private static uint contact;
    private static float inputScale;

    private static bool Inside(Rectangle bounds, Point min, Point max) =>
        inputScale > 0 && Game1.options.uiScale == inputScale &&
        bounds.Contains((int)(min.X/inputScale),(int)(min.Y/inputScale)) &&
        bounds.Contains((int)(max.X/inputScale),(int)(max.Y/inputScale));
    private static Rectangle viewport;

    private sealed record InterruptedDrag(GameMenu Menu, InventoryMenu Grid, int Slot, Item Item);
    private static InterruptedDrag? interrupted;
    internal static bool HasInterruptedDrag => interrupted != null;

    internal static void Cancel()
    {
        owner=null;
        chestPress=null;
        source=null;
        dragged=null;
        product=null;
    }

    // A disconnect may deliver a mode change before the removal callback
    // returns. Preserve the origin once, and leave placement to the player.
    internal static void Interrupt()
    {
        if (owner is GameMenu menu && menu.GetType()==typeof(GameMenu) &&
            source!=null && dragged!=null && ReferenceEquals(Held(menu),dragged) &&
            ReferenceEquals(source.actualInventory,Game1.player.Items))
            interrupted=new(menu,source,sourceSlot,dragged);
        Cancel();
    }

    // Only an explicit close can put the remaining stack back. Let the stock
    // inventory page handle the click, including restrictions on placement.
    internal static bool ReturnForClose(IClickableMenu menu)
    {
        if (interrupted is not { } drag || !ReferenceEquals(menu,drag.Menu) ||
            !ReferenceEquals(menu,Game1.activeClickableMenu) || menu.GetChildMenu()!=null ||
            GameMenu.forcePreventClose || HostedInputDevices.Editing ||
            !ReferenceEquals(Held(menu),drag.Item) || !ReferenceEquals(Grid(menu),drag.Grid) ||
            !ReferenceEquals(drag.Grid.actualInventory,Game1.player.Items) ||
            (uint)drag.Slot >= (uint)drag.Grid.inventory.Count || ShiftDown(Keyboard.GetState())) return false;

        // getInventoryPositionOfClick tests bounds even for hidden slots.
        // InventoryMenu.leftClick checks visibility and can reject the item.
        if (drag.Grid.inventory[drag.Slot] is not { visible:true } cell) return false;
        Point center=cell.bounds.Center;
        if (Slot(drag.Grid,center)!=drag.Slot || drag.Grid.actualInventory[drag.Slot]!=null) return false;
        // Disarm during callbacks. If placement was vetoed, allow a later
        // explicit close to retry only for the same page, inventory and item.
        interrupted=null;
        try
        {
            drag.Menu.GetCurrentPage().receiveLeftClick(center.X,center.Y,true);
        }
        finally
        {
            if (interrupted==null && ReferenceEquals(Game1.activeClickableMenu,menu) &&
                ReferenceEquals(Grid(menu),drag.Grid) && ReferenceEquals(drag.Grid.actualInventory,Game1.player?.Items) &&
                ReferenceEquals(Held(menu),drag.Item)) interrupted=drag;
        }
        return ReferenceEquals(Game1.activeClickableMenu,menu) && Held(menu)==null &&
            (uint)drag.Slot < (uint)drag.Grid.actualInventory.Count &&
            ReferenceEquals(drag.Grid.actualInventory[drag.Slot],drag.Item);
    }

    public static void BeforeMenuKey(GameMenu __instance, Keys key)
    {
        if (interrupted!=null && Game1.options.menuButton.Contains(new InputButton(key)))
            ReturnForClose(__instance);
    }

    public static bool BeforeMenuClick(GameMenu __instance, int x, int y)
    {
        if (ModMenuTab.Click(__instance,new Point(x,y),new Point(x,y))) return false;
        if (interrupted==null || !ReferenceEquals(interrupted.Menu,__instance) ||
            __instance.upperRightCloseButton is not { visible:true } close || !close.bounds.Contains(x,y))
            return true;
        // A rejected close click must not reach the page's outside-drop area.
        return ReturnForClose(__instance);
    }

    internal static void ValidateMenu()
    {
        object? page = Game1.activeClickableMenu;
        if (page is IClickableMenu top && top.GetChildMenu() is { } child) page=child;
        else if (page is GameMenu game && game.GetType()==typeof(GameMenu)) page=game.GetCurrentPage();
        if (interrupted is { } drag && (!ReferenceEquals(drag.Menu,Game1.activeClickableMenu) ||
            !ReferenceEquals(scrollPage,page) || !ReferenceEquals(Held(drag.Menu),drag.Item)))
            interrupted=null;
        if (!ReferenceEquals(scrollPage,page))
        {
            scrollPage=page;
            HostedInputDevices.CancelScroll();
            Cancel();
        }
        if (owner!=null && (owner!=Game1.activeClickableMenu || !HostedInputDevices.HardwarePointerActive ||
            owner.GetChildMenu()!=null || Game1.uiViewport.Width!=viewport.Width || Game1.uiViewport.Height!=viewport.Height))
            Cancel();
    }

    private static InventoryMenu? Grid(IClickableMenu menu)
    {
        if (menu is GameMenu gm && gm.GetCurrentPage() is InventoryPage page && page.GetType()==typeof(InventoryPage))
            return page.inventory;
        return null;
    }

    private static Item? Held(IClickableMenu menu) =>
        menu is ItemGrabMenu chest ? chest.heldItem : Game1.player.CursorSlotItem;

    private static int Slot(InventoryMenu grid,Point point)
    {
        int index=grid.getInventoryPositionOfClick(point.X,point.Y);
        return index>=0 && index<Game1.player.MaxItems && index<grid.actualInventory.Count ? index : -1;
    }

    public static void BeforeInput()
    {
        if (!HostedInputDevices.HardwarePointerActive) { if (owner!=null) Cancel(); return; }
        ValidateMenu();
        // SMAPI may deliver the hardware sample one tick after MonoGame.
        // Use the same input snapshot and edge as the menu itself.
        var mouse=Game1.input.GetMouseState();
        ModConfigNavigation.Pointer(mouse.LeftButton==ButtonState.Pressed,Game1.oldMouseState.LeftButton==ButtonState.Pressed);
        bool pressed=mouse.LeftButton==ButtonState.Pressed && Game1.oldMouseState.LeftButton==ButtonState.Released;
        if (owner==null && !pressed) return;
        var menu=Game1.activeClickableMenu;
        if (menu==null || !MobileWorld.Ready || menu.GetChildMenu()!=null || HostedInputDevices.Editing ||
            mouse.RightButton==ButtonState.Pressed)
        { Cancel(); return; }
        var point=Game1.getMousePosition(true);
        if (pressed)
        {
            Cancel();
            start=point;
            contact=HostedInputDevices.PrimaryContact;
            inputScale=Game1.options.uiScale;
            viewport=new Rectangle(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height);
            if (menu is ShopMenu shop && menu.GetType()==typeof(ShopMenu))
            {
                for (int i=0;i<shop.forSaleButtons.Count;i++)
                {
                    if (!shop.forSaleButtons[i].visible || !shop.forSaleButtons[i].bounds.Contains(point)) continue;
                    stockIndex=shop.currentItemIndex+i;
                    if ((uint)stockIndex>=(uint)shop.forSale.Count) return;
                    // The game's initial click always runs, even for special currencies,
                    // barter, recipes and mod offers whose transaction we cannot verify.
                    var offer=shop.forSale[stockIndex];
                    if (shop.readOnly || shop.currency!=0 || shop.ShopId=="ReturnedDonations" ||
                        offer is not Item || offer.IsRecipe || offer.Stack<=0 ||
                        !shop.itemPriceAndStock.TryGetValue(offer,out var listing) ||
                        listing.Price<=0 || listing.Stock<=0 || listing.TradeItem!=null ||
                        Game1.player.Money<listing.Price) return;
                    row=i;
                    product=offer;
                    purchasePrice=listing.Price;
                    purchaseStock=listing.Stock;
                    purchasePack=offer.Stack;
                    money=Game1.player.Money;
                    purchaseWheel=mouse.ScrollWheelValue;
                    purchaseKeys=PurchaseKeys(Game1.oldKBState);
                    awaitingPurchase=true;
                    due=Stopwatch.GetTimestamp()+Stopwatch.Frequency/2;
                    owner=shop;
                    return;
                }
                return;
            }
            var keys=Keyboard.GetState();
            if (keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift) || Held(menu)!=null) return;
            if (menu is ItemGrabMenu chest)
            {
                ArmChest(chest,point,mouse.ScrollWheelValue);
                return;
            }
            var grid=Grid(menu);
            if (grid==null || grid.GetType()!=typeof(InventoryMenu)) return;
            int index=Slot(grid,point);
            if (index<0 || grid.actualInventory[index] is not Item item) return;
            owner=menu;
            source=grid;
            sourceSlot=index;
            dragged=item;
            return;
        }
        if (owner==null) return;
        if (chestPress is { } transfer)
        {
            AdvanceChest(transfer,mouse,point);
            return;
        }
        if (mouse.LeftButton==ButtonState.Pressed)
        {
            if (menu is ShopMenu shop)
            {
                if (purchaseWheel!=mouse.ScrollWheelValue || PurchaseKeys(Keyboard.GetState())!=purchaseKeys ||
                    PurchaseKeys(Game1.oldKBState)!=purchaseKeys) Cancel();
                else RepeatPurchase(shop,point);
            }
            return;
        }
        var previous=source;
        var itemToPlace=dragged;
        Cancel();
        if (Game1.oldMouseState.LeftButton!=ButtonState.Pressed || previous==null || itemToPlace==null ||
            !ReferenceEquals(previous,Grid(menu)) || !ReferenceEquals(itemToPlace,Held(menu)) ||
            Slot(previous,start)!=sourceSlot || previous.actualInventory[sourceSlot]!=null) return;
        int target=Slot(previous,point);
        if (target<0 || target==sourceSlot) return;
        // Never target the trash, a chest transfer, an equipment slot or a
        // different page. Vanilla retains a displaced stack on the cursor.
        menu.receiveLeftClick(point.X,point.Y,true);
    }

    private static bool ShiftDown(KeyboardState keys) =>
        keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift);

    // ShopMenu reads oldKBState, including LeftShift + LeftControl + 1.
    // Keep left and right separate so switching sides can't change the batch.
    private static int PurchaseKeys(KeyboardState keys) =>
        (keys.IsKeyDown(Keys.LeftShift)?1:0) | (keys.IsKeyDown(Keys.RightShift)?2:0) |
        (keys.IsKeyDown(Keys.LeftControl)?4:0) | (keys.IsKeyDown(Keys.RightControl)?8:0) |
        (keys.IsKeyDown(Keys.D1)?16:0);

    private static void RepeatPurchase(ShopMenu shop,Point point)
    {
        // Repeat only a confirmed gold purchase on the same listing. Never
        // catch up missed repeats or follow a sold-out row to another product.
        // A fast exit and return can collapse into a single in-row movement.
        // Stop as soon as the physical contact ends, even if SMAPI still sees it held.
        if (!HostedInputDevices.TryGetPrimaryPath(contact,out var min,out var max,out bool down) || !down ||
            shop.readOnly || shop.currency!=0 || row>=shop.forSaleButtons.Count ||
            !Inside(shop.forSaleButtons[row].bounds,min,max) ||
            !shop.forSaleButtons[row].visible || !shop.forSaleButtons[row].bounds.Contains(point) ||
            stockIndex!=shop.currentItemIndex+row || (uint)stockIndex>=(uint)shop.forSale.Count ||
            product is not Item item || !ReferenceEquals(item,shop.forSale[stockIndex]) ||
            item.Stack!=purchasePack || !shop.itemPriceAndStock.TryGetValue(item,out var listing) ||
            listing.Price!=purchasePrice || listing.Stock<=0 || listing.TradeItem!=null ||
            Game1.player.Money<purchasePrice)
        { Cancel(); return; }
        // Only the update immediately following our click may account for a
        // transaction. Unrelated changes during the hold must never re-arm it.
        int spent=money-Game1.player.Money;
        if (awaitingPurchase)
        {
            if (spent<=0 || spent%purchasePrice!=0 ||
                (listing.Stock!=purchaseStock && (purchaseStock==int.MaxValue ||
                    purchaseStock-listing.Stock!=spent/purchasePrice)))
            { Cancel(); return; }
            awaitingPurchase=false;
            money=Game1.player.Money;
            purchaseStock=listing.Stock;
        }
        else if (spent!=0 || listing.Stock!=purchaseStock) { Cancel(); return; }
        long now=Stopwatch.GetTimestamp();
        if (now<due) return;
        if (now-due>Stopwatch.Frequency/2 ||
            (shop.heldItem is { } held && (!held.canStackWith(item) ||
                held.maximumStackSize()-held.Stack<purchasePack)))
        { Cancel(); return; }
        if (Game1.player.freeSpotsInInventory()==0)
        {
            // Reserve space for the cursor AND the next native batch. A single
            // couldInventoryAcceptThisItem(offer) would count the same space forever.
            var keys=Game1.oldKBState;
            int batch=!keys.IsKeyDown(Keys.LeftShift)?1:!keys.IsKeyDown(Keys.LeftControl)?5:
                keys.IsKeyDown(Keys.D1)?999:25;
            batch=System.Math.Min(batch,System.Math.Min(purchaseStock,money/purchasePrice));
            var stack=shop.heldItem ?? item;
            int carried=shop.heldItem?.Stack ?? 0;
            batch=System.Math.Min(batch,(stack.maximumStackSize()-carried)/purchasePack);
            long needed=carried+(long)batch*purchasePack;
            var slots=Game1.player.Items;
            for (int i=0;i<slots.Count && i<Game1.player.MaxItems && needed>0;i++)
                if (slots[i] is { } slot && slot.canStackWith(stack))
                    needed-=System.Math.Max(0,slot.maximumStackSize()-slot.Stack);
            if (batch<=0 || needed>0) { Cancel(); return; }
        }
        awaitingPurchase=true;
        due=now+Stopwatch.Frequency/6;
        shop.receiveLeftClick(point.X,point.Y,true);
    }
}
#endif
