#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

// GMCM owns the rows, binding modal, editors, underlying config and save/discard
// actions. Restrict this adapter to its known in-game SpaceShared layout.
internal static class ModConfigNavigation
{
    private const string ListName = "GenericModConfigMenu.Framework.ModConfigMenu";
    private const string EditorName = "GenericModConfigMenu.Framework.SpecificModConfigMenu";
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static IClickableMenu? owner, view;
    private static Rectangle panel, rail, back, search, clear, keybind;
    private static int width, height;
    private static TextBox? field;
    private static string query = "";
    private static IList? rows;
    private static object[]? originalRows;
    private static (object Row,string Name)[]? editable;
    private static int matches;
    private static FieldInfo? dropdown;
    private static bool list;
    private static Point? mouseStart;

    internal static bool Recognizes(Type type) => type.FullName is ListName or EditorName;

    internal static void Sync(IClickableMenu? root, IClickableMenu? leaf)
    {
        if (leaf == null || !Recognizes(leaf.GetType()))
        {
            if (view != null) Reset(null);
            return;
        }
        int w = Game1.uiViewport.Width, h = Game1.uiViewport.Height;
        if (view == leaf && width == w && height == h && root == owner)
        {
            if (field != null && query != field.Text) Filter(field.Text, resetScroll: true);
            return;
        }
        bool changed = view != leaf;
        if (changed) Reset(root);
        else owner = root; // the game recreated the parent on rotation
        view = leaf;
        width = w;
        height = h;
        list = leaf.GetType().FullName == ListName;
        int top = Math.Clamp(h/10, 42, 156);
        try
        {
            object? table = LaunchSettings.Read<object>(leaf,"Table",false);
            if (table?.GetType().FullName != "SpaceShared.UI.Table") return;
            var type = table.GetType();
            dropdown = type.Assembly.GetType("SpaceShared.UI.Dropdown")?
                .GetField("ActiveDropdown", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (list && w >= 896 && h >= 400 && type.GetProperty("Size",Flags)?.CanWrite == true &&
                type.GetProperty("LocalPosition",Flags)?.CanWrite == true)
            {
                if (changed) ReadRows(table);
                if (editable != null)
                {
                    // Reserve one fixed strip above the table. The original
                    // scissor, row heights, callbacks and scrollbar stay in GMCM.
                    type.GetProperty("Size",Flags)!.SetValue(table,new Vector2(800,h-top-198));
                    type.GetProperty("LocalPosition",Flags)!.SetValue(table,new Vector2((w-800)/2,top+134));
                    field ??= new TextBox(null,null,Game1.smallFont,Game1.textColor)
                        { Width=470, Height=64, textLimit=48, Text=query };
                    if (changed) Filter(query,resetScroll:false);
                }
            }
            if (type.GetProperty("Bounds",Flags)?.GetValue(table) is not Rectangle box || box.IsEmpty) return;
            box.Inflate(32,32);
            panel = box;
            object? bar = type.GetProperty("Scrollbar",Flags)?.GetValue(table);
            if (bar?.GetType().GetProperty("Bounds",Flags)?.GetValue(bar) is Rectangle bounds)
            {
                rail = bounds;
                rail.Inflate(16,16);
            }
            if (list && field != null)
            {
                back = new Rectangle(panel.Left,top,144,84);
                search = new Rectangle(back.Right+12,top,panel.Width-296,84);
                clear = new Rectangle(search.Right+12,top,128,84);
                // GMCM reuses its keybindings button on rotation but leaves its
                // old absolute X, which otherwise overlaps Back on iPad.
                var ui = LaunchSettings.Read<object>(leaf,"Ui",false);
                if (ui?.GetType().GetProperty("Children",Flags)?.GetValue(ui) is object[] controls)
                {
                    foreach (object control in controls)
                    {
                        if (control.GetType().FullName != "SpaceShared.UI.Button" ||
                            control.GetType().GetProperty("Bounds",Flags)?.GetValue(control) is not Rectangle rect)
                            continue;
                        rect.X = Math.Max(2,panel.Left-rect.Width-10);
                        rect.Y = back.Center.Y-rect.Height/2;
                        if (rect.Right > panel.Left) break;
                        control.GetType().GetProperty("LocalPosition",Flags)?.SetValue(control,new Vector2(rect.X,rect.Y));
                        keybind = rect;
                        break;
                    }
                }
            }
            else
            {
                // The editor has a centered title and a wide row of buttons below.
                back = new Rectangle(Math.Max(24,panel.Left-164),24,Math.Clamp((w-864)/2-24,96,140),76);
            }
        }
        catch (Exception ex) when (ex is MemberAccessException or TargetException or TargetInvocationException
                                   or ArgumentException or NotSupportedException)
        {
            // An incompatible third-party layout should keep its original UI.
            Reset(root);
            view = leaf;
        }
    }

    private static void Reset(IClickableMenu? root)
    {
        if (field?.Selected == true) field.Selected = false;
        if (owner != root || root == null) query = "";
        owner = root;
        view = null;
        mouseStart = null;
        // GMCM keeps the same list underneath an editor. Restore its entire
        // source before attaching to another view so Clear can find every row.
        if (rows != null && originalRows != null)
        {
            rows.Clear();
            foreach (object row in originalRows) rows.Add(row);
        }
        originalRows = null;
        rows = null;
        editable = null;
        field = null;
        dropdown = null;
        panel = rail = back = search = clear = keybind = Rectangle.Empty;
    }

    private static void ReadRows(object table)
    {
        // In 1.16, only labels with callbacks are configurable in this session.
        // Keep the same label objects and let GMCM handle their own clicks.
        if (LaunchSettings.Read<IList>(table,"Rows",false) is not { IsReadOnly:false, IsFixedSize:false } items)
            return;
        var result = new List<(object,string)>();
        foreach (object row in items)
        {
            if (row is not object[] { Length:1 } parts || parts[0]?.GetType().FullName != "SpaceShared.UI.Label")
                return;
            var label = parts[0];
            if (label.GetType().GetProperty("Callback",Flags)?.GetValue(label) is not Delegate) continue;
            if (label.GetType().GetProperty("String",Flags)?.GetValue(label) is not string text) return;
            result.Add((row,text));
        }
        if (result.Count == 0) return;
        originalRows = items.Cast<object>().ToArray();
        rows = items;
        editable = result.ToArray();
    }

    private static void Filter(string text,bool resetScroll)
    {
        if (editable == null || rows == null || view == null) return;
        query = text;
        string key = text.Trim();
        rows.Clear();
        foreach (var item in editable)
            if (item.Name.Contains(key,StringComparison.OrdinalIgnoreCase)) rows.Add(item.Row);
        matches = rows.Count;
        countText = matches + " 项";
        if (resetScroll) view.GetType().GetProperty("ScrollRow",Flags)?.SetValue(view,0);
    }

    private static bool OnMenu(Point p)
    {
        if (panel.Contains(p) || rail.Contains(p) || back.Contains(p) ||
            search.Contains(p) || clear.Contains(p) ||
            view?.upperRightCloseButton?.bounds.Contains(p)==true)
            return true;
        if (list)
            return keybind.IsEmpty ? new Rectangle(panel.Left-128,0,144,208).Contains(p) : keybind.Contains(p);
        // Protect the original editor title and bottom Save / Cancel / Reset bar.
        return (p.Y < panel.Top && Math.Abs(p.X-width/2) <= Math.Max(panel.Width,864)/2)
            || (p.Y >= panel.Bottom && Math.Abs(p.X-width/2) <= 520);
    }

    // Hardware mouse events pass through GMCM normally. Only handle our
    // header on a short click, never during a drag or a binding capture.
    internal static void Pointer(bool down, bool wasDown)
    {
        if (view == null || down == wasDown) return;
        Point p = Game1.getMousePosition(true);
        if (down) mouseStart = p;
        else if (mouseStart is Point start)
        {
            mouseStart = null;
            if (Math.Abs(p.X-start.X) < 12 && Math.Abs(p.Y-start.Y) < 12 &&
                (back.Contains(start) || search.Contains(start) || clear.Contains(start)))
                Tap(view,start,p);
        }
    }

    internal static bool Tap(IClickableMenu page, Point from, Point to)
    {
        if (view != page || panel.IsEmpty || Game1.activeClickableMenu != owner ||
            page.GetChildMenu() != null || Game1.player.CursorSlotItem != null) return false;
        if (LaunchSettings.Read<object>(page,"ActiveKeybindOverlay",false) != null ||
            dropdown?.GetValue(null) != null) return false;
        if (field != null && search.Contains(from) && search.Contains(to))
        {
            field.Selected = true;
            return true;
        }
        if (field != null && clear.Contains(from) && clear.Contains(to))
        {
            field.Selected = false;
            field.Text = "";
            Filter("",resetScroll:true);
            return true;
        }
        bool outside = !OnMenu(from) && !OnMenu(to);
        bool goBack = back.Contains(from) && back.Contains(to);
        if (field?.Selected == true)
        {
            field.Selected = false;
            if (outside) return true;
        }
        if (!outside && !goBack) return false;
        if (Game1.keyboardDispatcher?.Subscriber?.Selected == true)
        {
            if (!goBack) return false;
            Game1.keyboardDispatcher.Subscriber.Selected = false;
        }
        if (!list)
        {
            // SpecificModConfigMenu uses Cancel on its next Update, including
            // BeforeMenuClosed and the original sub-page/list return callback.
            page.receiveKeyPress(Keys.Escape);
        }
        else if (page.readyToClose())
        {
            if (page.upperRightCloseButton is { } close)
                page.receiveLeftClick(close.bounds.Center.X,close.bounds.Center.Y,true);
            else if (page.GetParentMenu() is { } parent && parent.GetChildMenu() == page)
                parent.SetChildMenu(null);
        }
        return true;
    }

    internal static void Draw(SpriteBatch batch)
    {
        if (view == null || panel.IsEmpty || width <= 0 || height <= 0 ||
            LaunchSettings.Read<object>(view,"ActiveKeybindOverlay",false) != null) return;
        float scale = batch.GraphicsDevice.Viewport.Width / (float)width;
        batch.Begin(samplerState:SamplerState.PointClamp,transformMatrix:Matrix.CreateScale(scale));
        try
        {
            Caption(batch,back,"返回");
            if (field != null)
            {
                Caption(batch,search,query.Length==0 ? "搜索 Mod" : query,field.Selected);
                Caption(batch,clear,query.Length==0 ? countText : "清空");
                if (matches == 0) Caption(batch,new Rectangle(panel.Center.X-180,panel.Y+48,360,76),"未找到匹配的 Mod");
            }
        }
        finally { batch.End(); }
    }

    private static string countText = "";
    private static void Caption(SpriteBatch batch,Rectangle r,string text,bool selected=false)
    {
        IClickableMenu.drawTextureBox(batch,r.X,r.Y,r.Width,r.Height,Color.White);
        var font = Game1.smallFont;
        var size = font.MeasureString(text);
        float z = Math.Min(1.2f,Math.Min((r.Width-32)/Math.Max(size.X,1),(r.Height-20)/Math.Max(size.Y,1)));
        var pos = new Vector2((int)(r.Center.X-size.X*z/2),(int)(r.Center.Y-size.Y*z/2));
        batch.DrawString(font,text,pos,selected ? new Color(136,54,26) : Game1.textColor,
            0,Vector2.Zero,z,SpriteEffects.None,1);
        if (selected) batch.Draw(Game1.staminaRect,new Rectangle(r.X+20,r.Bottom-16,r.Width-40,3),new Color(172,88,37));
    }
}
#endif
