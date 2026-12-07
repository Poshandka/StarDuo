#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

internal static class MobileMirror
{
    private enum Page { None, Search, Outfits, Name }
    private static IClickableMenu? observed;
    private static Page page;
    private static TextBox? input;
    private static long revision;

    [DllImport("__Internal", EntryPoint = "starduo_mirror_navigation")]
    private static extern void ShowNavigation(int page, long revision);

    internal static void Update()
    {
        var current = Game1.activeClickableMenu;
        if (ReferenceEquals(current, observed)) return;
        observed = current;
        EndEditing();
        input = null;
        var previous = page;
        page = current?.GetType().FullName switch
        {
            "FashionSense.Framework.UI.SearchMenu" => Page.Search,
            "FashionSense.Framework.UI.OutfitsMenu" => Page.Outfits,
            "FashionSense.Framework.UI.NameMenu" => Page.Name,
            _ => Page.None
        };
        if (page == Page.None && previous == Page.None) return;
        if (page is Page.Search or Page.Name)
        {
            string field = page == Page.Search ? "_searchBox" : "_textBox";
            input = current!.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(current) as TextBox;
            // The desktop search grabs keyboard focus in its constructor. Leave the
            // previews visible on touch devices until the player taps the actual box.
            if (page == Page.Search) EndEditing();
        }
        ShowNavigation((int)page, ++revision);
    }

    internal static void FocusAt(long position)
    {
        if (input is null || !ReferenceEquals(observed, Game1.activeClickableMenu)) return;
        int x = (int)(((position >> 32) & 65535) * Game1.uiViewport.Width / 65535);
        int y = (int)((position & 65535) * Game1.uiViewport.Height / 65535);
        if (x >= input.X && x < input.X + input.Width && y >= input.Y && y < input.Y + input.Height)
            input.Selected = true;
    }

    internal static void Back(long token)
    {
        if (token != revision || page == Page.None || observed is null || observed != Game1.activeClickableMenu) return;
        if (!observed.readyToClose()) return;
        EndEditing();
        // Use the mod's own cancel action. It restores the same mirror instance
        // and handles intermediate pages such as outfit presets.
        observed.receiveKeyPress(Keys.Escape);
        if (observed == Game1.activeClickableMenu) ShowNavigation((int)page, ++revision);
        else Update();
    }

    private static void EndEditing()
    {
        if (input is not null && ReferenceEquals(Game1.keyboardDispatcher?.Subscriber, input))
            input.Selected = false;
    }
}
#endif
