#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using Microsoft.Xna.Framework.Input;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

// Keep GMCM's real menu chain for input, edits and close/save callbacks.
// Only its presentation changes. The game draws the frame, tabs and close button.
internal static partial class ModConfigNavigation
{
    internal static bool CanEmbed;
    private static Frame? frame;
    private static Rectangle infoButton;
    private sealed class EmptyPage : IClickableMenu
    {
        public override void draw(SpriteBatch batch) { }
    }

    internal static bool RenderMenu(IClickableMenu menu,Action draw)
    {
        if (menu is GameMenu root && root.GetChildMenu() is { } child && Recognizes(child.GetType()))
        {
            while (child.GetChildMenu() is { } next) child=next;
            Sync(root,child);
        }
        if (frame is not { } content || owner is not GameMenu game || Game1.activeClickableMenu != game ||
            game.GetChildMenu() == null || game.invisible) return false;
        if (menu == game)
        {
            int index=game.currentTab;
            var page=game.pages[index];
            // Never leave the placeholder installed during input or SMAPI events.
            game.pages[index]=content.Empty;
            try { draw(); }
            finally { game.pages[index]=page; }
            return true;
        }
        if (!Recognizes(menu.GetType())) return false;
        if (menu != view) return menu.GetChildMenu()!=null;
        content.Draw(Game1.spriteBatch);
        return true;
    }

    private static bool Embed(GameMenu game, IClickableMenu page, object table)
    {
        if (game.invisible || (uint)game.currentTab >= (uint)game.pages.Count ||
            game.GetType()!=typeof(GameMenu) || game.width<760 || game.height<480 ||
            table.GetType().Assembly.GetName().Name!="GenericModConfigMenu" ||
            LaunchSettings.Read<object>(page,"Ui",false) is not { } ui ||
            Property(ui,"Children") is not object[] controls ||
            Property(table,"Scrollbar") is not { } scroll ||
            Property(table,"Size") is not Vector2 oldSize || oldSize.X<=0 ||
            list && (options == null || field == null)) return false;
        var drawUi=ui.GetType().GetMethod("Draw",Flags,null,[typeof(SpriteBatch)],null);
        if (drawUi==null) return false;
        var area=new Rectangle(game.xPositionOnScreen,game.yPositionOnScreen,game.width,game.height);
        var content=new Frame(area,drawUi.CreateDelegate<Action<SpriteBatch>>(ui),page);
        panel=area;
        // GameMenu includes the protruding tabs in its logical height.
        int x=area.X+54, y=area.Y+126, right=area.Right-54;
        back=new Rectangle(x,y,118,66);
        keybind=infoButton=search=clear=Rectangle.Empty;
        int tableTop=y+94;
        int colWidth=area.Width-200;
        int maxHeight=area.Bottom-tableTop-(list ? 58 : 124);
        var labels=controls.Where(c=>c.GetType().FullName=="SpaceShared.UI.Label").ToArray();
        if (list)
        {
            var key=controls.FirstOrDefault(c=>c.GetType().FullName=="SpaceShared.UI.Button");
            if (key!=null && Property(key,"Bounds") is Rectangle bounds)
            {
                keybind=new Rectangle(right-bounds.Width,back.Center.Y-bounds.Height/2,bounds.Width,bounds.Height);
                Position(key,keybind.X,keybind.Y);
                right=keybind.Left-8;
            }
            clear=new Rectangle(right-116,y,116,66);
            search=new Rectangle(back.Right+8,y,clear.Left-back.Right-16,66);
        }
        else
        {
            var manifest=Property(page,"Manifest");
            if (manifest!=null && Property(manifest,"UniqueID") as string=="Annosz.UiInfoSuite2" &&
                game.pages.Any(IsInfoPage)) infoButton=new Rectangle(right-162,y,162,66);
            var actions=labels.Where(c=>Property(c,"Callback") is Delegate).ToArray();
            int i=0;
            foreach(var label in labels)
            {
                if (Property(label,"Callback") is Delegate)
                {
                    int space=(right-x)/actions.Length;
                    var button=new Rectangle(x+i++*space,area.Bottom-100,space-4,64);
                    content.Buttons.Add(button);
                    Center(label,button);
                }
                else
                {
                    // The original title can exceed the available space after localization.
                    content.Title=Property(label,"String") as string ?? "";
                    Position(label,-16384,-16384);
                }
            }
            if (Property(table,"Children") is object[] elements && oldSize.X!=colWidth)
            {
                // Match GMCM's resize rule for the value column and slider widths.
                float ratio=colWidth/oldSize.X;
                foreach(var control in elements)
                {
                    if (control==scroll || Property(control,"LocalPosition") is not Vector2 local) continue;
                    if (control.GetType().FullName=="SpaceShared.UI.Slider" && Property(control,"Width") is int size)
                        Set(control,"RequestWidth",Math.Max(1,(int)Math.Round(size*ratio)));
                    Position(control,(int)Math.Round(local.X*ratio),(int)local.Y);
                }
            }
        }
        Set(table,"Size",new Vector2(colWidth,maxHeight));
        Position(table,x+18,tableTop);
        rail=Property(scroll,"Bounds") is Rectangle hit ? hit : Rectangle.Empty;
        rail.Inflate(12,12);
        frame=content;
        return true;
    }

    private static bool IsInfoPage(IClickableMenu p)=>p.GetType().FullName=="UIInfoSuite2.Options.ModOptionsPage";
    private static object? Property(object obj,string name)=>obj.GetType().GetProperty(name,Flags)?.GetValue(obj);
    private static void Set(object obj,string name,object value)=>obj.GetType().GetProperty(name,Flags)?.SetValue(obj,value);
    private static void Position(object obj,int x,int y)=>Set(obj,"LocalPosition",new Vector2(x,y));
    private static void Center(object obj,Rectangle box)
    {
        if (Property(obj,"Bounds") is Rectangle bounds)
            Position(obj,box.Center.X-bounds.Width/2,box.Center.Y-bounds.Height/2+6);
    }

    private sealed class Frame(Rectangle area,Action<SpriteBatch> drawUi,IClickableMenu page)
    {
        public readonly EmptyPage Empty=new(){width=area.Width,height=area.Height};
        public readonly List<Rectangle> Buttons=new();
        public string Title="";
        public void Draw(SpriteBatch batch)
        {
            Caption(batch,back,"返回");
            if (list)
            {
                Caption(batch,search,query.Length==0?"搜索 Mod":query,field?.Selected==true);
                Caption(batch,clear,query.Length==0?countText:"清空");
            }
            else
            {
                int right=infoButton.IsEmpty ? area.Right-42 : infoButton.Left-6;
                Caption(batch,new Rectangle(back.Right+6,back.Y,right-back.Right-6,back.Height),Title);
                if (!infoButton.IsEmpty) Caption(batch,infoButton,"存档选项");
                foreach(var b in Buttons) IClickableMenu.drawTextureBox(batch,b.X,b.Y,b.Width,b.Height,Color.White);
            }
            drawUi(batch);
            ModMenuTab.DrawEmbedded(batch,area);
            if (list && matches==0)
                Caption(batch,new Rectangle(area.Center.X-185,area.Center.Y-35,370,70),"未找到匹配的 Mod");
            if (LaunchSettings.Read<object>(page,"ActiveKeybindOverlay",false) is { } overlay)
                overlay.GetType().GetMethod("Draw",Flags,null,[typeof(SpriteBatch)],null)?.Invoke(overlay,[batch]);
            if (HostedInputDevices.Active) page.drawMouse(batch);
        }
    }

    private static bool TrySwitchTab(GameMenu game,IClickableMenu page,Point from,Point to)
    {
        int target=-1;
        bool info=!infoButton.IsEmpty && infoButton.Contains(from) && infoButton.Contains(to);
        if (info) target=game.pages.FindIndex(IsInfoPage);
        else
        {
            foreach(var tab in game.tabs)
                if(tab.visible && tab.bounds.Contains(from) && tab.bounds.Contains(to))
                { target=game.getTabNumberFromName(tab.name);break; }
        }
        bool close=game.upperRightCloseButton is {visible:true} cross &&
            cross.bounds.Contains(from) && cross.bounds.Contains(to);
        if (!close && (uint)target>=(uint)game.pages.Count) return false;
        // SpecificModConfigMenu deliberately reports readyToClose=false and
        // handles cancellation via Escape, including its own sub-pages.
        if (GameMenu.forcePreventClose || list && !page.readyToClose()) return true;
        if (field!=null) field.Selected=false;
        // Let GMCM unwind subpages using its Cancel path. Never discard the
        // menu chain by hand or commit edits on an unrelated tab click.
        switchUntil=Environment.TickCount64+1200;
        requestedTab=target;
        requestedOwner=game;
        requestedClose=close;
        ExitPage(page);
        return true;
    }
    private static int requestedTab;
    private static bool requestedClose;
    private static long switchUntil;
    private static GameMenu? requestedOwner;
    private static void ExitPage(IClickableMenu page)
    {
        if (page.GetType().FullName==EditorName) page.receiveKeyPress(Keys.Escape);
        else if (page.GetParentMenu() is { } parent && parent.GetChildMenu()==page) parent.SetChildMenu(null);
    }

    private static void FinishSwitch(IClickableMenu? root, IClickableMenu? leaf)
    {
        if (requestedOwner is not { } game) return;
        requestedOwner=null;
        if (game!=root || Game1.activeClickableMenu!=game || GameMenu.forcePreventClose || Environment.TickCount64>switchUntil) return;
        if (leaf != game)
        {
            if (leaf!=null && Recognizes(leaf.GetType()))
            {
                requestedOwner=game;
                if (leaf!=view) ExitPage(leaf);
            }
            return;
        }
        if(!game.readyToClose())return;
        if(requestedClose)game.exitThisMenu();
        else if ((uint)requestedTab<(uint)game.pages.Count)
        {
            if (IsInfoPage(game.pages[requestedTab]))
            {
                game.currentTab=game.lastOpenedNonMapTab=requestedTab;
                game.GetCurrentPage().populateClickableComponentList();
            }
            else game.changeTab(requestedTab);
        }
    }
}
#endif
