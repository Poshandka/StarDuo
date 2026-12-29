#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

// Touch uses the existing UI Info Suite hammer when present, or the same
// in-game tab art otherwise. Never insert a page or renumber third-party tabs.
internal static class ModMenuTab
{
    private const string Caption = "Mod选项";

    // UI Info Suite owns the hover callback when the hammer is shared.
    internal static string SharedLabel(string original) =>
        sharedTab && owner != null && Game1.activeClickableMenu == owner && !hit.IsEmpty && button != null
            ? Caption : original;

    private static GameMenu? owner;
    private static OptionsPage? options;
    private static OptionsButton? button;
    private static int index, checkedCount = -1;
    private static Rectangle hit;
    private static bool sharedTab, detached;

    internal static void Sync(GameMenu? menu)
    {
        hit = Rectangle.Empty;
        if (owner != menu)
        {
            Restore();
            owner = menu;
            options = null;
        }
        if (menu == null || (uint)GameMenu.optionsTab >= (uint)menu.pages.Count ||
            menu.pages[GameMenu.optionsTab] is not OptionsPage page) return;
        if (page != options)
        {
            Restore();
            options = page;
        }
        if (button == null && checkedCount != page.options.Count)
        {
            checkedCount = page.options.Count;
            for (int i = 0; i < page.options.Count; i++)
            {
                if (page.options[i] is not OptionsButton candidate ||
                    LaunchSettings.Read<Action>(candidate, "action", false)?.Target?.GetType().FullName !=
                        "GenericModConfigMenu.Mod") continue;
                button = candidate;
                index = i;
                break;
            }
        }
        if (button == null || menu.invisible || GameMenu.forcePreventClose || menu.GetChildMenu() != null ||
            menu.currentTab == GameMenu.mapTab || menu.GetCurrentPage() is CollectionsPage { letterviewerSubMenu: not null })
            return;

        var suite = menu.GetCurrentPage()?.allClickableComponents?.Find(
            static c => c is {visible:true, name:"uiinfosuite2"});
        sharedTab = suite != null;
        var area = suite?.bounds ?? new Rectangle(menu.xPositionOnScreen + menu.width - 165,
            menu.yPositionOnScreen + 16,64,64);
        if (menu.upperRightCloseButton is { visible:true } close && close.bounds.Intersects(area))
        { Restore(); return; }
        foreach (var tab in menu.tabs)
            if (tab.visible && tab.bounds.Intersects(area)) { Restore(); return; }

        // Keep the old keyboard/controller route, and never edit the options
        // list under a running scroll gesture.
        if (menu.currentTab != GameMenu.optionsTab)
        {
            bool keep = Game1.options.gamepadControls || HostedInputDevices.Active;
            if (!keep && !detached && index < page.options.Count && page.options[index] == button)
            {
                page.options.RemoveAt(index);
                detached = true;
            }
            else if (keep && detached) Reattach();
        }
        hit = area;
    }

    private static void Reattach()
    {
        if (detached && button != null && options != null && !options.options.Contains(button))
            options.options.Insert(Math.Min(index, options.options.Count), button);
        detached = false;
    }

    private static void Restore()
    {
        Reattach();
        button = null;
        checkedCount = -1;
    }

    internal static bool Click(GameMenu menu, Point start, Point end)
    {
        if (owner != menu || button == null || !hit.Contains(start) || !hit.Contains(end)) return false;
        if (Game1.activeClickableMenu == menu && menu.GetChildMenu() == null &&
            !GameMenu.forcePreventClose && !menu.invisible && menu.readyToClose() &&
            Game1.player.CursorSlotItem == null)
            button.receiveLeftClick(button.bounds.Center.X,button.bounds.Center.Y);
        return true;
    }

    public static void Draw(GameMenu __instance, SpriteBatch __0)
    {
        if (__instance != owner || hit.IsEmpty || sharedTab || button == null ||
            __instance.GetChildMenu() != null) return;
        DrawHammer(__0,hit);
        if (Hover(out var cursor) && hit.Contains(cursor))
        {
            IClickableMenu.drawHoverText(__0,Caption,Game1.smallFont);
            // This postfix runs after GameMenu drew its cursor.
            __instance.drawMouse(__0);
        }
    }

    // The shared button is omitted by its owner whenever a child menu is open.
    // Only the embedded GMCM frame owns this drawing path. Keep its native
    // selected offset without adding a GameMenu page or another input target.
    internal static void DrawEmbedded(SpriteBatch batch, Rectangle frame)
    {
        var selected = new Rectangle(frame.Right - 165, frame.Y + 24, 64, 64);
        DrawHammer(batch,selected);
    }

    private static void DrawHammer(SpriteBatch batch, Rectangle hit)
    {
        batch.Draw(Game1.mouseCursors, hit, new Rectangle(16,368,16,16), Color.White);
        batch.Draw(Game1.mouseCursors, new Rectangle(hit.X+8,hit.Y+14,48,48),new Rectangle(32,672,16,16),Color.White);
    }

    // HasActiveHover describes a new movement sample only. The game cursor
    // still owns the point when a player pauses to read the label.
    private static bool Hover(out Point cursor)
    {
        cursor=default;
        if(!HostedInputDevices.MouseOwnsWorld || Game1.options.gamepadControls ||
            Game1.mouseCursorTransparency<=0 || Game1.player.CursorSlotItem!=null) return false;
        var mouse=Mouse.GetState();
        if (mouse.LeftButton!=ButtonState.Released || mouse.RightButton!=ButtonState.Released) return false;
        cursor=Game1.getMousePosition(true);
        if(HostedInputDevices.GetHoverMovement(out _,out var current))
        {
            float scale=Game1.options.uiScale;
            if (scale>0) cursor=new Point((int)(current.X/scale),(int)(current.Y/scale));
        }
        return true;
    }

    internal static void DrawEmbeddedTooltip(SpriteBatch batch,Rectangle frame,GameMenu menu)
    {
        if(!Hover(out var cursor))return;
        string? label=null;
        if(new Rectangle(frame.Right-165,frame.Y+24,64,64).Contains(cursor))label=Caption;
        else foreach(var tab in menu.tabs)
            if(tab.visible && tab.bounds.Contains(cursor)){label=tab.label;break;}
        if(!string.IsNullOrEmpty(label))IClickableMenu.drawHoverText(batch,label,Game1.smallFont);
    }
}
#endif
