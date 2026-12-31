#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Runtime.InteropServices;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Extensions;
using StardewValley.Menus;
using StardewValley.Objects;

internal static class MobileHud
{
    [DllImport("__Internal",EntryPoint="starduo_hud_revision")]
    private static extern uint CanvasRevision();
    [DllImport("__Internal",EntryPoint="starduo_hud_landscape")]
    private static extern int IsLandscape();
    [DllImport("__Internal",EntryPoint="starduo_phone_landscape")]
    private static extern int PhoneLandscape();
    [DllImport("__Internal",EntryPoint="starduo_phone_hud_right")]
    private static extern float NativePhoneRight(float top,float bottom);
    [DllImport("__Internal",EntryPoint="starduo_phone_clock_top")]
    private static extern float NativeClockTop();
    [DllImport("__Internal",EntryPoint="starduo_hud_safe_bounds")]
    private static extern void NativeSafeBounds(out float left,out float top,out float right,out float bottom);
    [DllImport("__Internal",EntryPoint="starduo_notice_stick")]
    private static extern void NoticeStick(out UnitRect rect);
    [DllImport("__Internal",EntryPoint="starduo_fit_tablet_toolbar")]
    private static extern void FitTabletToolbar(ref float x,ref float width,float bottom,float height,float left,float right);
    [DllImport("__Internal",EntryPoint="starduo_pad_health_left")]
    private static extern void NativeHealthLeft(float fraction);
    [DllImport("__Internal",EntryPoint="starduo_menu_bounds")]
    private static extern void NativeMenuBounds(float left,float top,float right,float bottom,int token);
    [DllImport("__Internal",EntryPoint="starduo_chest_regions")]
    private static extern void NativeChestRegions(in ChestRegions regions);
    [DllImport("__Internal",EntryPoint="starduo_hud_layout")]
    private static extern void NativeLayout(in Layout layout);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct UnitRect(float X,float Y,float Width,float Height)
    {
        public static UnitRect From(Rectangle rect,float w,float h)=>new(rect.X/w,rect.Y/h,rect.Width/w,rect.Height/h);
    }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ChestRegions(UnitRect Top,UnitRect Bag,UnitRect Controls,int Active);
    private static ChestRegions lastChestRegions;
    private static Func<bool>? isChestOverlayModal,isChestOverlayActive;
    internal static bool ChestOverlayModal => isChestOverlayModal?.Invoke()==true;
    private static bool checkedChestApi;
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Layout(float X,float Journal,float Menu,float W,float H,int HasJournal,
        UnitRect Clock,UnitRect Buffs,uint Canvas);
    private static Layout last;
    private static BuffsDisplay? previousBuffs;
    private static readonly FieldInfo? buffField=typeof(BuffsDisplay).GetField("buffs",BindingFlags.Instance|BindingFlags.NonPublic);
    private static Dictionary<ClickableTextureComponent,Buff>? buffIcons;
    internal static bool HideTouchActions { get; set; }
    private static bool Available=>!HideTouchActions && MobileWorld.WorldInput && CompanionMenus.Current==null && Game1.displayHUD &&
        Game1.farmEvent==null && !Game1.dialogueUp &&
        Game1.fadeToBlackAlpha<=0 && !Game1.showingEndOfNightStuff;
    private static string? pending;
    private static GameLocation? pendingLocation;
    private static int pendingTicks;
    private static int deferredDismiss;
    private static IClickableMenu? backdrop;
    private static Rectangle backdropBounds,backdropViewport;
    private static IClickableMenu? leaf;
    private static float backdropScale;
    private static int generation;
    internal static int ToolDraws {get;private set;}

    internal static float ToolbarScale {get;private set;}=1;
    internal static Vector2 ToolbarOffset {get;private set;}
    internal static readonly bool Tablet = UIKit.UIDevice.CurrentDevice.UserInterfaceIdiom == UIKit.UIUserInterfaceIdiom.Pad;
    private const int GaugeBottomInset=16; // Game1.drawHUD ends the energy frame this far above its safe-area anchor.
    private static int toolbarCanvasHeight, bottomToolbarInset;
    // RenderingHud precedes the game's toolbar. Use the last actual frame
    // bounds in UI coordinates. The stock inset is enough for a top toolbar.
    internal static int MoveItHintInset()
    {
        const int standard=140;
        int height=Game1.uiViewport.Height;
        if (bottomToolbarInset<=0 || height!=toolbarCanvasHeight) return standard;
        int line=Math.Max(32,Game1.smallFont.LineSpacing);
        return Math.Max(standard,Math.Min(height-line,bottomToolbarInset+line+12));
    }
    private static SpriteBatch? toolbarBatch;
    private static Matrix? toolbarMatrix;

    internal static void BeginToolbar()
    {
        ToolbarScale=1;ToolbarOffset=Vector2.Zero;
        toolbarCanvasHeight=Game1.uiViewport.Height;
        bottomToolbarInset=0;
    }
    public static IEnumerable<T> ToolbarFrame<T>(IEnumerable<T> instructions) where T:class
    {
        var operand=typeof(T).GetField("operand")!;
        var replacement=typeof(MobileHud).GetMethod(nameof(DrawToolbarFrame))!;
        var tooltip=typeof(MobileHud).GetMethod(nameof(DrawToolbarTooltip))!;
        var stockTooltip=typeof(IClickableMenu).GetMethod(nameof(IClickableMenu.drawToolTip),
            tooltip.GetParameters().Select(p=>p.ParameterType).ToArray());
        foreach(var ins in instructions){
            if(stockTooltip!=null && Equals(operand.GetValue(ins),stockTooltip))operand.SetValue(ins,tooltip);
            if(operand.GetValue(ins) is MethodInfo m && m.DeclaringType==typeof(IClickableMenu) && m.Name==nameof(IClickableMenu.drawTextureBox)
                && m.GetParameters().Length==replacement.GetParameters().Length)operand.SetValue(ins,replacement);
            yield return ins;
        }
    }
    public static void DrawToolbarTooltip(SpriteBatch batch, string description, string title, Item item, bool holding,
        int healOverride, int currency, string? extraItem, int extraAmount, CraftingRecipe? recipe,
        int craftableCount, IList<Item>? containers)
    {
        // The stock tooltip positions itself at the actual screen cursor. Only
        // the slot artwork and its highlights belong in the toolbar transform.
        EndToolbar();
        IClickableMenu.drawToolTip(batch,description,title,item,holding,healOverride,currency,extraItem,extraAmount,
            recipe,craftableCount,containers);
    }

    public static void DrawToolbarFrame(SpriteBatch b,Texture2D texture,Rectangle source,int x,int y,int width,int height,
        Color color,float pixelScale,bool shadow,float depth)
    {
        var viewport=Game1.uiViewport;
        if((Tablet || PhoneLandscape()!=0) && width>0 && height>0 && viewport.Width>0 && viewport.Height>0 && toolbarBatch==null){
            bool bottom=y+height/2>=viewport.Height/2;
            float factor,dx,dy;
            if(Tablet){
                // The stock toolbar temporarily shortens uiViewport to clear the Home indicator.
                // The gauge is drawn in the full game canvas, including the upper pane in portrait.
                var bounds=SafeBounds(viewport.Width,toolbarCanvasHeight);
                if(bounds.Width<=0 || bounds.Height<=0)bounds=new Rectangle(0,0,viewport.Width,toolbarCanvasHeight);
                int baseline=bounds.Bottom;
                if(bottom){
                    var gauges=gaugeBounds.IsEmpty?ResolveGaugeArea(Game1.graphics.GraphicsDevice.Viewport,bounds):gaugeBounds;
                    baseline=Math.Clamp(gauges.Bottom-GaugeBottomInset,bounds.Top+1,bounds.Bottom);
                    int gauge=GaugeLeft(gauges.Right)+(Game1.showingHealth?0:56)-6;
                    if(gauge>bounds.Center.X)bounds.Width=Math.Min(bounds.Width,gauge-bounds.Left);
                }
                float stockUi=Game1.options.baseUIScale*Game1.game1.zoomModifier;
                float toolbarUi=StarDuo.ModRuntime.TabletUiScale.Compact(1.5f*stockUi);
                float boost=Math.Min(1.5f,toolbarUi/Game1.options.uiScale);
                factor=Math.Min(boost,Math.Min(bounds.Width/(float)width,(baseline-bounds.Top)/(float)height));
                float left=Math.Clamp(x+width*(1-factor)*.5f,bounds.Left,Math.Max(bounds.Left,bounds.Right-width*factor));
                if(bottom && IsLandscape()!=0){
                    float leftUnit=left/viewport.Width,widthUnit=width*factor/viewport.Width;
                    FitTabletToolbar(ref leftUnit,ref widthUnit,baseline/(float)toolbarCanvasHeight,height*factor/toolbarCanvasHeight,
                        bounds.Left/(float)viewport.Width,bounds.Right/(float)viewport.Width);
                    left=leftUnit*viewport.Width;
                    factor=Math.Min(factor,widthUnit*viewport.Width/width);
                }
                float top=bottom?baseline-height*factor:Math.Clamp(y,bounds.Top,Math.Max(bounds.Top,bounds.Bottom-height*factor));
                dx=left-x*factor;
                dy=top-y*factor;
            }else{
                factor=Math.Min(1.2f,viewport.Width/(float)width);
                dx=(x+width*.5f)*(1-factor);
                dy=(bottom?y+height:y)*(1-factor);
            }
            ToolbarScale=factor;
            ToolbarOffset=new Vector2(MathF.Round(dx),MathF.Round(dy));
            if (bottom) bottomToolbarInset=toolbarCanvasHeight-(int)MathF.Floor(y*factor+ToolbarOffset.Y);
            toolbarMatrix=b.HostedHudTransform;
            b.HostedHudTransform=Matrix.CreateScale(factor,factor,1)*Matrix.CreateTranslation(ToolbarOffset.X,ToolbarOffset.Y,0)
                *(toolbarMatrix??Matrix.Identity);
            toolbarBatch=b;
        }
        IClickableMenu.drawTextureBox(b,texture,source,x,y,width,height,color,pixelScale,shadow,depth);
    }
    // iPad draws an enlarged toolbar. Keep the actual mouse and world coordinates
    // unchanged. Only convert points tested against the toolbar's unscaled slots.
    public static void ToolbarPointer(ref int x, ref int y)
    {
        if (!HostedInputDevices.Active || ToolbarScale <= 0) return;
        x = (int)MathF.Floor((x - ToolbarOffset.X) / ToolbarScale);
        y = (int)MathF.Floor((y - ToolbarOffset.Y) / ToolbarScale);
    }
    internal static bool HasToolbarHover(object menu) =>
        HostedInputDevices.HasActiveHover && menu?.GetType() == typeof(Toolbar) &&
        Game1.activeClickableMenu == null && !Game1.dialogueUp && MobileWorld.WorldInput &&
        !Game1.options.gamepadControls && Game1.mouseCursorTransparency > 0;

    public static void ToolbarHover(Toolbar __instance, ref int x, ref int y)
    {
        if (__instance.GetType() == typeof(Toolbar))
            UseCurrentHover(ref x, ref y);
        ToolbarPointer(ref x, ref y);
    }

    internal static void EndToolbar()
    {
        if(toolbarBatch!=null){
            var batch=toolbarBatch;toolbarBatch=null;
            batch.HostedHudTransform=toolbarMatrix;
        }
    }


    private static IClickableMenu? MenuLeaf(IClickableMenu? menu)
    {
        while (menu?.GetChildMenu() is { } child) menu = child;
        return menu;
    }

    internal static float MenuScale()
    {
        if(Tablet || Game1.activeClickableMenu is not GameMenu menu || IsLandscape()==0)return 1;
        // GMCM sizes the table and its scissor rectangle against the UI viewport.
        // Zooming the parent GameMenu would crop the rows and put buttons offscreen.
        if (menu.GetChildMenu() is { } child && ModConfigNavigation.Recognizes(MenuLeaf(child)!.GetType())) return 1;
        return Math.Clamp(Math.Min(Game1.uiViewport.Width/(float)Math.Max(1,menu.width+48),
            Game1.uiViewport.Height/(float)Math.Max(1,menu.height+112)),1,1.6f);
    }

    // SetWindowSize builds the old and new menu bounds from the world camera.
    // Both bounds passed to menu resize callbacks need to use the UI viewport.
    public static IEnumerable<T> WorldWindowResize<T>(IEnumerable<T> instructions) where T:class
    {
        var operand=typeof(T).GetField("operand")!;
        var world=typeof(Game1).GetField(nameof(Game1.viewport))!;
        var ui=typeof(Game1).GetField(nameof(Game1.uiViewport))!;
        var body=instructions.ToArray();
        var opcode=typeof(T).GetField("opcode")!;
        var factory=typeof(MobileCamera).GetMethod(nameof(MobileCamera.CreateWorldTarget))!;
        var ctor=typeof(RenderTarget2D).GetConstructor(factory.GetParameters().Select(p=>p.ParameterType).ToArray());
        // Match only the original @Game1.screen initializer. Keep HUD, other
        // render targets and unknown/ambiguous IL untouched.
        int match=-1;
        for(int i=0;ctor!=null && i+4<body.Length;i++)
        {
            if(!Equals(opcode.GetValue(body[i]),OpCodes.Newobj) || !Equals(operand.GetValue(body[i]),ctor) ||
                !Equals(opcode.GetValue(body[i+1]),OpCodes.Dup) ||
                !Equals(operand.GetValue(body[i+2]),"@Game1.screen") ||
                operand.GetValue(body[i+3]) is not MethodInfo {Name:"set_Name"} ||
                operand.GetValue(body[i+4]) is not MethodInfo {Name:"set_screen"} setter ||
                setter.DeclaringType!=typeof(Game1))continue;
            if(match>=0){match=-1;break;}
            match=i;
        }
        if(match>=0)
        {
            opcode.SetValue(body[match],OpCodes.Call);
            operand.SetValue(body[match],factory);
        }
        foreach(var instruction in body){
            if(Tablet && Equals(operand.GetValue(instruction),world))operand.SetValue(instruction,ui);
            yield return instruction;
        }
    }

    // SetWindowSize constructs a new GameMenu for the current tab. Keep an
    // existing GMCM editor alive instead of reopening it and losing pending edits.
    public readonly record struct ConfigResize(GameMenu? Parent,IClickableMenu? Child,Rectangle Bounds);
    public static void BeforeConfigResize(out ConfigResize __state)
    {
        __state = default;
        if (Game1.activeClickableMenu is GameMenu menu && menu.GetType() == typeof(GameMenu) &&
            menu.GetChildMenu() is { } child)
        {
            // GMCM nests single-mod editors and subpages under the list.
            for (IClickableMenu? item = child; item != null; item = item.GetChildMenu())
                if (!ModConfigNavigation.Recognizes(item.GetType())) return;
            __state = new(menu,child,new Rectangle(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height));
        }
    }

    public static void AfterConfigResize(ConfigResize __state)
    {
        if (__state.Child is not { } child || __state.Parent?.GetChildMenu() != child ||
            Game1.activeClickableMenu is not GameMenu next || next == __state.Parent ||
            next.GetType() != typeof(GameMenu) || next.GetChildMenu() != null ||
            next.currentTab != __state.Parent.currentTab) return;
        __state.Parent.SetChildMenu(null);
        next.SetChildMenu(child);
        var bounds = new Rectangle(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height);
        for (IClickableMenu? item = child; item != null; item = item.GetChildMenu())
            item.gameWindowSizeChanged(__state.Bounds,bounds);
    }

    public readonly record struct ChestLayout(InventoryMenu Grid,Point GridOrigin,Point MenuOrigin);
    public static void BeforeChestResize(ItemGrabMenu __instance,out ChestLayout __state)
    {
        var grid=__instance.ItemsToGrabMenu;
        __state=grid?.GetType()==typeof(InventoryMenu)
            ?new(grid,new(grid.xPositionOnScreen,grid.yPositionOnScreen),new(__instance.xPositionOnScreen,__instance.yPositionOnScreen))
            :default;
    }
    public static void AfterChestResize(ItemGrabMenu __instance,ChestLayout __state)
    {
        var grid=__state.Grid;
        if(grid==null||grid!=__instance.ItemsToGrabMenu)return;
        int dx=__instance.xPositionOnScreen-__state.MenuOrigin.X;
        int dy=__instance.yPositionOnScreen-__state.MenuOrigin.Y;
        // The inherited resize changes the grid origin but leaves its clickable slots
        // behind. Move the existing grid and its buttons together with the lower bag.
        grid.xPositionOnScreen=__state.GridOrigin.X;
        grid.yPositionOnScreen=__state.GridOrigin.Y;
        grid.movePosition(dx,dy);
        if(__instance.lastShippedHolder is {} holder)holder.bounds.Offset(dx,dy);
        __instance.RepositionSideButtons();
    }

    internal static float Project(float coordinate,float size,float scale)=>(coordinate-size*.5f)*scale+size*.5f;
    private static Rectangle SafeBounds(int width,int height)
    {
        NativeSafeBounds(out float left,out float top,out float right,out float bottom);
        int x=(int)MathF.Ceiling(left*width),y=(int)MathF.Ceiling(top*height);
        return new Rectangle(x,y,Math.Max(0,(int)MathF.Floor(right*width)-x),Math.Max(0,(int)MathF.Floor(bottom*height)-y));
    }

    private static int PhoneRight(float top,float bottom)
    {
        float h=Game1.uiViewport.Height;
        return (int)MathF.Floor(NativePhoneRight(top/h,bottom/h)*Game1.uiViewport.Width);
    }
    private static int GaugeHeight(Farmer player)=>240+(int)(Math.Max(0,Math.Max(player.MaxStamina-270,player.maxHealth-100))*.625f);

    public static bool LimitGaugeToMap()=>PhoneLandscape()==0 && Game1.isOutdoorMapSmallerThanViewport();

    private static int GaugeLeft(int right)
    {
        int energy=right-56;
        if(Game1.currentLocation!=null && LimitGaugeToMap() && Game1.currentLocation.Map?.Layers.Count>0)
            energy=Math.Min(energy,-Game1.viewport.X+Game1.currentLocation.Map.Layers[0].LayerWidth*64-48);
        return energy-56;
    }

    // The first plaque extends 12 UI pixels below the stock board. A second
    // plaque adds its 56-pixel sign and the original 8-pixel gap.
    private static int ClockHeight(int boardHeight)=>boardHeight+12+(Game1.player?.hasVisibleQuests==true?64:0);

    private const float CornerScale=.90f;
    private static SpriteBatch? clockBatch;
    private static Matrix? clockMatrix;
    private static bool clockTransformApplied;

    private static void ScaleCorner(SpriteBatch batch, Vector2 anchor, Matrix? original, float lift=0, float inset=0)
    {
        Vector2 offset=anchor*(1-CornerScale);
        offset.X+=inset;
        offset.Y-=lift;
        batch.HostedHudTransform=Matrix.CreateScale(CornerScale,CornerScale,1)
            *Matrix.CreateTranslation(offset.X,offset.Y,0)*(original??Matrix.Identity);
    }

    public static void BeginClock(SpriteBatch b)
    {
        clockBatch=b;
        clockTransformApplied=false;
    }

    public static Exception? EndClock(Exception? __exception)
    {
        var batch=clockBatch;
        clockBatch=null;
        if(clockTransformApplied && batch!=null)batch.HostedHudTransform=clockMatrix;
        clockTransformApplied=false;
        return __exception;
    }

    private static Vector2 ClockAnchor(DayTimeMoneyBox box)=>
        new(box.xPositionOnScreen+DayTimeMoneyBox.width,box.yPositionOnScreen);
    private static Vector2 ClockPoint(Vector2 point,Vector2 anchor)=>anchor+(point-anchor)*CornerScale;
    public static void ClockInput(DayTimeMoneyBox __instance,ref int x,ref int y)
    {
        var anchor=ClockAnchor(__instance);
        x=(int)MathF.Round(anchor.X+(x-anchor.X)/CornerScale);
        y=(int)MathF.Round(anchor.Y+(y-anchor.Y)/CornerScale);
    }

    private static float noticeLift;
    public static void BeginMessage(HUDMessage __instance,SpriteBatch b,int heightUsed,out Matrix? __state)
    {
        var safe=FrameworkExtensions.GetTitleSafeArea(Game1.graphics.GraphicsDevice.Viewport);
        var anchor=new Vector2(safe.Left+16,safe.Bottom-64);
        // All messages share one origin. Moving only the overlapping message
        // would cause the next pickup in the stack to paint over it.
        if(heightUsed==0)noticeLift=NoticeLift(__instance,anchor,safe.Top);
        __state=b.HostedHudTransform;
        // A multiline map warning lifted above the stick can cross the camera cutout.
        float inset=__instance is MapCompatibility.Warning && PhoneLandscape()!=0
            ? Math.Max(0,SafeBounds(Game1.uiViewport.Width,Game1.uiViewport.Height).Left-safe.Left)
            : 0;
        ScaleCorner(b,anchor,__state,noticeLift,inset);
    }
    private static float NoticeLift(HUDMessage current,Vector2 anchor,int safeTop)
    {
        NoticeStick(out var stick);
        if(stick.Width<=0)return 0;
        var view=Game1.uiViewport;
        float left=anchor.X,right=anchor.X,height=0;
        float itemX=Game1.isOutdoorMapSmallerThanViewport()?Math.Max(anchor.X,-view.X+16):anchor.X;
        void Include(HUDMessage note)
        {
            var text=(note.noIcon?Game1.dialogueFont:Game1.smallFont).MeasureString(note.message??"");
            float x=note.noIcon?anchor.X:itemX;
            right=Math.Max(right,x+text.X+(note.noIcon?64:128));
            height+=note.noIcon?text.Y+64:112;
        }
        if(Game1.hudMessages.Count==0)Include(current);
        else foreach(var note in Game1.hudMessages)Include(note);
        right=anchor.X+(right-anchor.X)*CornerScale;
        float bottom=anchor.Y-(view.Width<1400?48*CornerScale:0),top=bottom-height*CornerScale;
        float stickTop=stick.Y*view.Height;
        if(right<=stick.X*view.Width || left>=(stick.X+stick.Width)*view.Width ||
           bottom<=stickTop || top>=(stick.Y+stick.Height)*view.Height)return 0;
        return Math.Clamp(bottom-stickTop,0,Math.Max(0,top-safeTop));
    }
    public static Exception? EndMessage(SpriteBatch b,Matrix? __state,Exception? __exception)
    {
        b.HostedHudTransform=__state;
        return __exception;
    }

    public static void PlaceClock(ref Vector2 position,int width,int height)
    {
        FitClock(ref position,width,height);
        // Both the clock and its money dial call updatePosition. The entire
        // draw, including its two touch signs, shares a single transformed batch.
        if(clockBatch!=null && !clockTransformApplied){
            clockMatrix=clockBatch.HostedHudTransform;
            ScaleCorner(clockBatch,new Vector2((int)position.X+width,(int)position.Y),clockMatrix);
            clockTransformApplied=true;
        }
    }

    private static void FitClock(ref Vector2 position,int width,int height)
    {
        Utility.makeSafe(ref position,width,height);
        var safe=SafeBounds(Game1.uiViewport.Width,Game1.uiViewport.Height);
        if(safe.Width<=0||safe.Height<=0)return;
        var player=Game1.player;
        int plaqueBottom=ClockHeight(height);
        float maxY=Math.Max(safe.Top,safe.Bottom-plaqueBottom);
        bool landscape=IsLandscape()!=0;
        position.Y=landscape?Math.Min(maxY,safe.Top+2):Math.Min(maxY,Math.Max(position.Y,safe.Top+8));
        bool phone=PhoneLandscape()!=0;
        int right=safe.Right;
        if(phone){
            position.Y=Math.Min(maxY,Math.Max(position.Y,MathF.Ceiling(NativeClockTop()*Game1.uiViewport.Height)));
            // Only the signs extend past the bottom of the 300-pixel-wide board.
            right=Math.Min(PhoneRight(position.Y,position.Y+240),
                PhoneRight(position.Y+240,position.Y+plaqueBottom)+Math.Max(0,width-256));
        }
        // On a short game canvas the plaques can reach the top of the gauges.
        if(player!=null){
            var gauges=phone?ResolveGaugeArea(Game1.graphics.GraphicsDevice.Viewport,safe):safe;
            int gaugeTop=gauges.Bottom-GaugeHeight(player);
            if(position.Y+plaqueBottom>gaugeTop){
                // Only the narrow signs extend below the board. Keep their real edge clear.
                int signInset=landscape&&position.Y+240<=gaugeTop?Math.Max(0,width-256):0;
                int gaugeLeft=GaugeLeft(gauges.Right)+(landscape&&!Game1.showingHealthBar?56:0);
                right=Math.Min(right,gaugeLeft-4+signInset);
            }
        }
        int maxX=Math.Max(safe.Left,right-width);
        position.X=landscape?maxX:Math.Clamp(position.X,safe.Left,maxX);
    }

    private static Rectangle gaugeBounds;
    public static void CaptureHealthBar()
    {
        var viewport=Game1.graphics.GraphicsDevice.Viewport;
        gaugeBounds=ResolveGaugeArea(viewport,SafeBounds(Game1.uiViewport.Width,Game1.uiViewport.Height));
        if(IsLandscape()!=0 && Game1.currentLocation!=null && Game1.uiViewport.Width>0)
            NativeHealthLeft(GaugeLeft(gaugeBounds.Right)/(float)Game1.uiViewport.Width);
    }
    private static Rectangle ResolveGaugeArea(Viewport viewport,Rectangle safe)
    {
        var stock=FrameworkExtensions.GetTitleSafeArea(viewport);
        if(safe.IsEmpty)return stock;
        var bounds=Rectangle.Intersect(stock,safe);
        if(PhoneLandscape()!=0 && !bounds.IsEmpty && Game1.player is {} player){
            // The bars end 16 game pixels above the lower anchor and can shake by three.
            int right=PhoneRight(bounds.Bottom-GaugeHeight(player)-3,bounds.Bottom-GaugeBottomInset+3);
            bounds.Width=Math.Max(0,right-bounds.Left);
        }
        return bounds;
    }
    public static Rectangle GaugeArea(Viewport viewport)=>gaugeBounds.IsEmpty?FrameworkExtensions.GetTitleSafeArea(viewport):gaugeBounds;

    public static Rectangle BuffArea(Viewport viewport)
    {
        var safe=SafeBounds(Game1.uiViewport.Width,Game1.uiViewport.Height);
        var clock=Game1.dayTimeMoneyBox;
        if(safe.Width<=0||safe.Height<=0||clock==null)return FrameworkExtensions.GetTitleSafeArea(viewport);
        // The game subtracts the clock width and its 288-pixel icon row from
        // this right edge. Wrap the row under the clock on a narrow canvas.
        int visibleWidth=(int)MathF.Ceiling(DayTimeMoneyBox.width*CornerScale);
        int boardLeft=clock.xPositionOnScreen+DayTimeMoneyBox.width-visibleWidth;
        int rowRight=PhoneLandscape()!=0?boardLeft:Math.Min(safe.Right-visibleWidth,boardLeft);
        int rowTop=Math.Max(safe.Top+8,clock.yPositionOnScreen);
        if(rowRight-288<safe.Left){
            rowRight=safe.Left+288;
            rowTop=Math.Clamp(rowTop+(int)MathF.Ceiling(ClockHeight(DayTimeMoneyBox.height)*CornerScale)+4,safe.Top,Math.Max(safe.Top,safe.Bottom-64));
        }
        int top=rowTop-8;
        return new Rectangle(safe.Left,top,rowRight+DayTimeMoneyBox.width-safe.Left,Math.Max(0,safe.Bottom-top));
    }

    private static Rectangle VisibleBuffs()
    {
        var display=Game1.buffsDisplay;
        if(display!=previousBuffs){
            previousBuffs=display;
            buffIcons=display==null?null:buffField?.GetValue(display) as Dictionary<ClickableTextureComponent,Buff>;
        }
        Rectangle area=Rectangle.Empty;
        if(buffIcons!=null){
            foreach(var icon in buffIcons.Keys)
                if(icon.visible)area=area.IsEmpty?icon.bounds:Rectangle.Union(area,icon.bounds);
        }
        return area;
    }

    public static IEnumerable<T> HudAnchors<T>(IEnumerable<T> instructions,MethodBase original) where T:class
    {
        var operand=typeof(T).GetField("operand")!;
        var stockClock=typeof(Utility).GetMethod(nameof(Utility.makeSafe),[typeof(Vector2).MakeByRefType(),typeof(int),typeof(int)])!;
        var stockGauge=typeof(FrameworkExtensions).GetMethod(nameof(FrameworkExtensions.GetTitleSafeArea),[typeof(Viewport)])!;
        var clock=typeof(MobileHud).GetMethod(nameof(PlaceClock))!;
        var area=typeof(MobileHud).GetMethod(original.DeclaringType==typeof(BuffsDisplay)?nameof(BuffArea):nameof(GaugeArea))!;
        var mapLimit=typeof(MobileHud).GetMethod(nameof(LimitGaugeToMap))!;
        var stockLimit=typeof(Game1).GetMethod(nameof(Game1.isOutdoorMapSmallerThanViewport))!;
        foreach(var instruction in instructions){
            if(operand.GetValue(instruction) is MethodInfo call){
                if(call==stockClock)operand.SetValue(instruction,clock);
                else if(call==stockGauge)operand.SetValue(instruction,area);
                else if(original.DeclaringType==typeof(Game1) && call==stockLimit)operand.SetValue(instruction,mapLimit);
            }
            yield return instruction;
        }
    }

    // The game's menu layer owns a complete Begin/End pair, including the SMAPI
    // menu callbacks. Restore the batch transform before any other layer draws.
    private static Matrix? oldMatrix;
    private static float renderScale;
    private static Rectangle originalClip,logicalClip,physicalClip;
    public static bool BeginMenu(out bool __state)
    {
        __state=false;
        if(!PcCompanion.DrawMenuLayer())return false;
        ModMenuTab.Sync(Game1.activeClickableMenu as GameMenu);
        float s=MenuScale();
        if(s<=1)return true;
        oldMatrix=SpriteBatch.globalMatrix;
        var device=Game1.graphics.GraphicsDevice;
        originalClip=logicalClip=physicalClip=device.ScissorRectangle;
        var center=new Vector3(Game1.uiViewport.Width*.5f,Game1.uiViewport.Height*.5f,0);
        var zoom=Matrix.CreateTranslation(-center)*Matrix.CreateScale(s,s,1)*Matrix.CreateTranslation(center);
        SpriteBatch.globalMatrix=zoom*(oldMatrix??Matrix.Identity);
        renderScale=s;__state=true;
        return true;
    }
    public static Exception? EndMenu(Exception? __exception,bool __state)
    {
        if(__state){
            renderScale=0;SpriteBatch.globalMatrix=oldMatrix;
            Game1.graphics.GraphicsDevice.ScissorRectangle=originalClip;
        }
        return __exception;
    }
    public static IEnumerable<T> SocialPageClip<T>(IEnumerable<T> instructions) where T:class
    {
        var clip=typeof(GraphicsDevice).GetProperty(nameof(GraphicsDevice.ScissorRectangle))!;
        var operand=typeof(T).GetField("operand")!;var opcode=typeof(T).GetField("opcode")!;
        foreach(var instruction in instructions){
            var called=operand.GetValue(instruction);
            if(Equals(called,clip.GetMethod)||Equals(called,clip.SetMethod)){
                string name=Equals(called,clip.SetMethod)?nameof(SetMenuClip):nameof(GetMenuClip);
                opcode.SetValue(instruction,OpCodes.Call);operand.SetValue(instruction,typeof(MobileHud).GetMethod(name)!);
            }
            yield return instruction;
        }
    }
    public static void SetMenuClip(GraphicsDevice device,Rectangle clip)
    {
        if(renderScale<=1){device.ScissorRectangle=clip;return;}
        var viewport=device.Viewport.Bounds;
        logicalClip=clip;
        if(clip!=viewport){
            int l=(int)MathF.Floor(Project(clip.Left,viewport.Width,renderScale));
            int t=(int)MathF.Floor(Project(clip.Top,viewport.Height,renderScale));
            int r=(int)MathF.Ceiling(Project(clip.Right,viewport.Width,renderScale));
            int b=(int)MathF.Ceiling(Project(clip.Bottom,viewport.Height,renderScale));
            clip=Rectangle.Intersect(viewport,new Rectangle(l,t,r-l,b-t));
        }
        device.ScissorRectangle=physicalClip=clip;
    }
    public static Rectangle GetMenuClip(GraphicsDevice device)
    {
        var clip=device.ScissorRectangle;
        return renderScale>1&&clip==physicalClip?logicalClip:clip;
    }

    public static void DrawActions(DayTimeMoneyBox __instance,SpriteBatch b)
    {
        if(!Available || __instance.questButton is not { } journal)return;
        float w=Game1.uiViewport.Width,h=Game1.uiViewport.Height;
        uint canvas=CanvasRevision();
        if(w<=0||h<=0||canvas==0)return;
        var bounds=journal.bounds;
        var plaque=journal.sourceRect;
        int unit=Math.Max(1,(int)MathF.Round(journal.baseScale));
        int artWidth=plaque.Width*unit,artHeight=plaque.Height*unit;
        int pitch=artHeight+2*unit;
        bool hasJournal=Game1.player.hasVisibleQuests;
        int x=bounds.X,y=bounds.Y+(hasJournal?pitch:0);
        // Preserve the hooks and bevel of the original journal sign. Sample
        // the sign itself so its fill and list marks follow texture packs.
        b.Draw(journal.texture,new Rectangle(x,y,artWidth,artHeight),plaque,Color.White);
        var fill=new Rectangle(plaque.X+2,plaque.Y+7,1,1);
        var ink=new Rectangle(plaque.X,plaque.Y+7,1,1);
        b.Draw(journal.texture,new Rectangle(x+3*unit,y+4*unit,5*unit,8*unit),fill,Color.White);
        for(int row=0;row<3;row++)
            b.Draw(journal.texture,new Rectangle(x+3*unit,y+(5+row*2)*unit,5*unit,unit),ink,Color.White);
        IClickableMenu clock=__instance;
        var anchor=ClockAnchor(__instance);
        var journalCenter=ClockPoint(new Vector2(x+artWidth*.5f,bounds.Y+artHeight*.5f),anchor);
        var menuCenter=ClockPoint(new Vector2(x+artWidth*.5f,y+artHeight*.5f),anchor);
        var board=ClockPoint(new Vector2(clock.xPositionOnScreen,clock.yPositionOnScreen),anchor);
        var layout=new Layout(menuCenter.X/w,journalCenter.Y/h,menuCenter.Y/h,
            CornerScale*artWidth/(2*w),CornerScale*artHeight/(2*h),hasJournal?1:0,
            new UnitRect(board.X/w,board.Y/h,clock.width*CornerScale/w,clock.height*CornerScale/h),
            UnitRect.From(VisibleBuffs(),w,h),canvas);
        if(Game1.player.UsingTool)ToolDraws++;
        if(layout==last)return;
        last=layout;
        NativeLayout(in last);
    }
    internal static void ClearIfInactive()
    {
        if(last==default||Available)return;
        last=default;
        NativeLayout(in last);
    }
    internal static void Open(string action,MobileWorld world)
    {
        if(!Available||last==default)return;
        if(!Game1.player.CanMove||Game1.player.UsingTool){
            if(Game1.player.UsingTool){pending=action;pendingLocation=Game1.currentLocation;pendingTicks=90;}
            return;
        }
        var box=Game1.dayTimeMoneyBox;
        if(action=="hud.journal" && (!Game1.player.hasVisibleQuests||box?.questButton==null))return;
        world.Cancel();
        if(action=="hud.journal")
        {
            var point=box!.questButton.bounds.Center;
            var displayed=ClockPoint(new Vector2(point.X,point.Y),ClockAnchor(box));
            box.receiveLeftClick((int)MathF.Round(displayed.X),(int)MathF.Round(displayed.Y));
        }
        else Game1.activeClickableMenu=new GameMenu();
        TouchMenu=Game1.activeClickableMenu;
        finger=Game1.getMousePosition(true);
        ClearIfInactive();
    }
    // Windows supplies the prepared game after the portable iOS host is linked.
    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods,
        typeof(StarDuo.ModRuntime.DialogueTextScale))]
    internal static void Update(MobileWorld world)
    {
        if (deferredDismiss!=0 && !HostedInputDevices.HasPendingPointerInput)
        {
            int token=deferredDismiss;
            deferredDismiss=0;
            if (!HostedInputDevices.Active && Mouse.GetState().LeftButton==ButtonState.Released)
                Dismiss(token);
        }
        StarDuo.ModRuntime.DialogueTextScale.Factor=PhoneLandscape()!=0 && PcCompanion.DrawDialogue()?1.2f:1f;
        if(pending==null)return;
        if(!Available || pendingLocation!=Game1.currentLocation || --pendingTicks<=0){pending=null;pendingLocation=null;return;}
        if(Game1.player.UsingTool||!Game1.player.CanMove)return;
        string action=pending;pending=null;pendingLocation=null;Open(action,world);
    }
    internal static void SyncMenuBounds()
    {
        var menu=Game1.activeClickableMenu;
        bool tuner=PcModSettings.IsTuner(menu);
        var chest=menu as ItemGrabMenu;
        if(chest is { essential:true } or { superEssential:true } || (chest!=null&&!chest.showReceivingMenu&&!chest.shippingBin))chest=null;
        // A mod can be a top-level menu, a child of GameMenu, or a tab.
        // Keep inventory grids, mirror editing and the shader tuner on their own paths.
        bool standalone = !tuner && menu is not (GameMenu or ItemGrabMenu or ShopMenu)
            && ModScrollPage(menu);
        if(!standalone && !tuner && chest==null && menu is not (GameMenu or QuestLog or ShopMenu or Billboard or LetterViewerMenu or MineElevatorMenu))menu=null;
        var target=MenuLeaf(menu);
        if (menu is not GameMenu) ModMenuTab.Sync(null);
        ModConfigNavigation.Sync(menu,target);
        var viewport=new Rectangle(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height);
        SyncChestRegions(chest,viewport,target!=menu);
        float scale=MenuScale();
        bool changed=!ReferenceEquals(menu,backdrop)||target!=leaf||viewport!=backdropViewport||scale!=backdropScale;
        if(tuner && menu!=backdrop)
            menu!.GetType().GetProperty("FingerGestures",BindingFlags.Static|BindingFlags.NonPublic)?.SetValue(null,true);
        if(changed){
            EndRail();
            if(draggedRing!=null && ReferenceEquals(menu,backdrop) && ReferenceEquals(target,leaf))
                FinishRingDrag(null);
            draggedRing=null;
            ReleaseModDrag();
            if(tunerPressed){MenuPointer(finger,ButtonState.Released);tunerPressed=false;}
            backdrop=menu;leaf=target;backdropViewport=viewport;backdropScale=scale;
            generation=generation==int.MaxValue?1:generation+1;gestureMenu=null;
            if(TouchMenu!=menu)TouchMenu=null;}
        if(menu==null){if(changed)NativeMenuBounds(0,0,0,0,0);return;}
        var box=new Rectangle(menu.xPositionOnScreen-8,menu.yPositionOnScreen-8,menu.width+16,menu.height+16);
        void Include(ClickableComponent? component){
            if(component?.visible==true && component.bounds.Width>0&&component.bounds.Height>0)
                box=Rectangle.Union(box,component.bounds);
        }
        Include(menu.upperRightCloseButton);
        if(menu is Billboard board)Include(board.acceptQuestButton);
        if(menu is MineElevatorMenu elevator)
            foreach(var floor in elevator.elevators)Include(floor);
        if(target is LetterViewerMenu letter)
        {
            if(letter.page>0)Include(letter.backButton);
            if(letter.page+1<letter.mailMessage.Count)Include(letter.forwardButton);
            if(letter.ShouldShowInteractable()){
                Include(letter.acceptQuestButton);
                foreach(var item in letter.itemsToGrab)Include(item);
            }
        }
        if(menu is GameMenu gm){
            foreach(var tab in gm.tabs)Include(tab);
            if (target == menu && gm.GetCurrentPage() is OptionsPage settings && settings.GetType()==typeof(OptionsPage))
            {
                // The stock rail sits outside the page and isn't a tab-stop.
                // Include its whole track, even where no focusable widget exists.
                Include(LaunchSettings.Read<ClickableTextureComponent>(settings,"upArrow",false));
                Include(LaunchSettings.Read<ClickableTextureComponent>(settings,"downArrow",false));
                var track = OptionsRail(settings);
                if (!track.IsEmpty) box = Rectangle.Union(box,track);
            }
            if(gm.currentTab>=0&&gm.currentTab<gm.pages.Count && gm.pages[gm.currentTab].allClickableComponents is {} controls)
                foreach(var component in controls)
                    if(component?.visible==true && component.bounds.Intersects(viewport) &&
                        !box.Contains(component.bounds))Include(component);
        }
        if(menu is ShopMenu shop){
            Include(shop.upArrow);Include(shop.downArrow);Include(shop.scrollBar);
            foreach(var row in shop.forSaleButtons)Include(row);
            foreach(var slot in shop.inventory.inventory)Include(slot);
        }
        if(target!=menu || tuner || standalone)box=viewport;
        if(viewport.Width<=0||viewport.Height<=0||(!changed&&box==backdropBounds))return;
        backdropBounds=box;
        NativeMenuBounds(Project(box.Left,viewport.Width,scale)/viewport.Width,Project(box.Top,viewport.Height,scale)/viewport.Height,
            Project(box.Right,viewport.Width,scale)/viewport.Width,Project(box.Bottom,viewport.Height,scale)/viewport.Height,generation);
    }
    private static readonly ModSearchFocus spawnerFocus = new();

    internal static void FinishSearch(object field)
    {
        if (HostedInputDevices.Active || TouchMenu == null || TouchMenu != Game1.activeClickableMenu ||
            !ItemSpawner(TouchMenu) || !ReferenceEquals(LaunchSettings.Read<TextBox>(TouchMenu,"SearchBox",false),field))
            return;
        spawnerFocus.Finish(TouchMenu,field);
    }

    internal static bool SuppressSearch(object? subscriber) =>
        spawnerFocus.Suppress(Game1.activeClickableMenu,subscriber,HostedInputDevices.Active);

    private static bool ItemSpawner(IClickableMenu? page) => page is ItemGrabMenu &&
        page.GetType().FullName == "CJBItemSpawner.Framework.ItemMenu";

    private static void SyncChestRegions(ItemGrabMenu? chest,Rectangle viewport,bool hasChild)
    {
        ChestRegions next=default;
        if(chest!=null && viewport.Width>0 && viewport.Height>0){
            if(!checkedChestApi){
                checkedChestApi=true;
                var meta=PcSmapi.RegisteredMod("Pathoschild.ChestsAnywhere");
                var api=meta?.GetType().GetProperty("Api")?.GetValue(meta);
                isChestOverlayModal=api?.GetType().GetMethod("IsOverlayModal",Type.EmptyTypes)?.CreateDelegate<Func<bool>>(api);
                isChestOverlayActive=api?.GetType().GetMethod("IsOverlayActive",Type.EmptyTypes)?.CreateDelegate<Func<bool>>(api);
            }
            Rectangle Panel(InventoryMenu? grid){
                if(grid?.inventory is not { Count:>0 } slots)return Rectangle.Empty;
                var area=Rectangle.Union(slots[0].bounds,slots[^1].bounds);
                area.Inflate(32,32);
                return area;
            }
            static void Include(ref Rectangle area,Rectangle other){
                if(!other.IsEmpty)area=area.IsEmpty?other:Rectangle.Union(area,other);
            }
            static void Button(ref Rectangle area,ClickableComponent? component){
                if(component?.visible==true)Include(ref area,component.bounds);
            }
            var top=Panel(chest.ItemsToGrabMenu);
            var bag=Panel(chest.inventory);
            var controls=Rectangle.Empty;
            // CJB subclasses ItemGrabMenu. Its header, filter and paging arrows
            // sit outside both inventory grids. Only its upper pane owns swipes.
            bool spawner = ItemSpawner(chest);
            if (spawner)
            {
                Include(ref top, LaunchSettings.Read<Rectangle>(chest, "SearchBoxBounds", false));
                Button(ref top, LaunchSettings.Read<ClickableComponent>(chest, "QualityButton", false));
                Button(ref top, LaunchSettings.Read<ClickableComponent>(chest, "SortButton", false));
                Button(ref top, LaunchSettings.Read<ClickableComponent>(chest, "UpArrow", false));
                Button(ref top, LaunchSettings.Read<ClickableComponent>(chest, "DownArrow", false));
                top.Inflate(12, 12);
            }
            else if(isChestOverlayActive?.Invoke()==true){top.Y-=64;top.Height+=64;}
            if(chest.chestColorPicker is {visible:true} picker)
                Include(ref top,new Rectangle(picker.xPositionOnScreen,picker.yPositionOnScreen,picker.width,picker.height));
            Button(ref top,chest.lastShippedHolder);
            Button(ref controls,chest.okButton);Button(ref controls,chest.trashCan);
            Button(ref controls,chest.fillStacksButton);Button(ref controls,chest.organizeButton);
            Button(ref controls,chest.colorPickerToggleButton);Button(ref controls,chest.specialButton);
            Button(ref controls,chest.junimoNoteIcon);Button(ref controls,chest.upperRightCloseButton);
            if(hasChild||isChestOverlayModal?.Invoke()==true)top=viewport;
            UnitRect Unit(Rectangle r)=>UnitRect.From(r,viewport.Width,viewport.Height);
            next=new ChestRegions(Unit(top),Unit(bag),Unit(controls),spawner && !hasChild ? 2 : 1);
        }
        if(next!=lastChestRegions){lastChestRegions=next;NativeChestRegions(in next);}
    }
    private static IClickableMenu? gestureMenu,gesturePage;
    internal static IClickableMenu? TouchMenu;
    private static Point origin,finger;
    private static int scrollY;
    private static bool dragging,scrolling,holdingControl;
    private static Ring? draggedRing;
    private static (bool Valid, bool Worn, Item? Item) RingDragSlot(InventoryPage page, Point point)
    {
        foreach(var icon in page.equipmentIcons){
            if(!icon.visible || !icon.bounds.Contains(point))continue;
            if(icon.name=="Left Ring")return (true,true,Game1.player.leftRing.Value);
            if(icon.name=="Right Ring")return (true,true,Game1.player.rightRing.Value);
        }
        int index=page.inventory.getInventoryPositionOfClick(point.X,point.Y);
        if(index>=0 && index<Game1.player.MaxItems && index<page.inventory.actualInventory.Count)
            return (true,false,page.inventory.actualInventory[index]);
        return default;
    }
    private static void FinishRingDrag(Point? destination)
    {
        var ring=draggedRing;
        draggedRing=null;
        if(ring==null || !ReferenceEquals(Game1.player.CursorSlotItem,ring) ||
            gesturePage is not InventoryPage page || leaf==null || Page(leaf)!=page ||
            backdrop!=Game1.activeClickableMenu)return;
        var source=RingDragSlot(page,origin);
        if(!source.Valid || source.Item!=null)return;
        // InventoryPage equips on a click. Let the game apply its own effects
        // and place any displaced ring back in the slot where this drag began.
        if(destination is Point end){
            var target=RingDragSlot(page,end);
            if(target.Valid && (!source.Worn || target.Item is null or Ring))
                leaf.receiveLeftClick(end.X,end.Y,true);
        }
        if(backdrop==Game1.activeClickableMenu && Page(leaf)==page && Game1.player.CursorSlotItem is {} held &&
            (!source.Worn || held is Ring) && RingDragSlot(page,origin) is { Valid:true, Item:null })
            leaf.receiveLeftClick(origin.X,origin.Y,true);
    }
    private static Type? lastPageType;
    private static bool lastPageScrolls, modDragPressed;
    private static ModMenuGesture modGesture;

    private static bool ModScrollPage(IClickableMenu? page)
    {
        if (page is ItemGrabMenu) return ItemSpawner(page);
        if (page == null || page is ShopMenu) return false;
        var type = page.GetType();
        if (type == lastPageType) return lastPageScrolls;
        lastPageType = type;
        lastPageScrolls = false;
        if (type.Assembly == typeof(IClickableMenu).Assembly ||
            type.FullName?.StartsWith("FashionSense.Framework.UI.", StringComparison.Ordinal) == true)
            return false;
        // Discover a real wheel override only once when the page type changes.
        var method = type.GetMethod(nameof(IClickableMenu.receiveScrollWheelAction), [typeof(int)]);
        return lastPageScrolls = method?.DeclaringType is { } owner &&
            owner.Assembly != typeof(IClickableMenu).Assembly &&
            method.GetBaseDefinition().DeclaringType == typeof(IClickableMenu);
    }

    private static Rectangle OptionsRail(OptionsPage page)
    {
        var track = LaunchSettings.Read<Rectangle>(page,"scrollBarRunner",false);
        if (track.Width <= 0 || track.Height <= 0) return Rectangle.Empty;
        track.Inflate(16,0);
        return track;
    }

    // A stock track click jumps and releases immediately. Begin a real
    // thumb drag instead, even if a finger starts a little beside it.
    private static OptionsPage? railOwner;
    private static int railX;
    private static void EndRail()
    {
        var page = railOwner;
        railOwner = null;
        page?.releaseLeftClick(railX,finger.Y);
    }

    private static bool OnModScrollbar(IClickableMenu page, Point p)
    {
        // GMCM 1.16 uses SpaceShared.Table. Only inspect its optional layout
        // on touch-down. An unknown layout still has ordinary swipe scrolling.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = page.GetType();
        if (ModConfigNavigation.Recognizes(type))
        {
            try
            {
                object? table = type.GetField("Table", flags)?.GetValue(page);
                object? bar = table?.GetType().GetProperty("Scrollbar", flags)?.GetValue(table);
                return bar?.GetType().GetProperty("Bounds", flags)?.GetValue(bar) is Rectangle box &&
                    box.Contains(p);
            }
            catch (TargetInvocationException) { return false; }
        }
        return type.GetField("scrollBar", flags)?.GetValue(page) is ClickableComponent c
            && c.visible && c.bounds.Contains(p);
    }

    private static void ReleaseModDrag()
    {
        if (!modDragPressed) return;
        MenuPointer(finger, ButtonState.Released);
        modDragPressed = false;
    }

    private static void ModDrag(IClickableMenu page, Point point)
    {
        int steps = modGesture.Drag(point.X, point.Y);
        if (modGesture.Kind == ModMenuGesture.Mode.Control)
        {
            // SpaceShared reads physical mouse state in Update. A direct
            // leftClickHeld callback alone never engages the thumb.
            if (!modDragPressed) MenuPointer(origin, ButtonState.Pressed);
            modDragPressed = true;
            MenuPointer(point, ButtonState.Pressed, true);
            return;
        }
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            if (Game1.activeClickableMenu != backdrop || Page(leaf) != page ||
                leaf?.GetChildMenu() != null) break;
            page.receiveScrollWheelAction(Math.Sign(steps) * 120);
            DirectScrolls++;
        }
    }

    private static bool tunerPressed;
    private static void MenuPointer(Point position,ButtonState button,bool movement=false)
    {
        float scale=Game1.options.uiScale;
        Mouse.QueuePointerInput((int)(position.X*scale),(int)(position.Y*scale),button,movement);
    }
    private static void TouchTuner(string phase,Point point)
    {
        if(phase=="menu.touch.begin"){
            TouchMenu=backdrop;gestureMenu=leaf;origin=finger=point;return;
        }
        if(gestureMenu!=leaf)return;
        finger=point;
        // The tuner polls the physical button between events. Feed one held stream
        // through Stardew's input loop so scrolling and sliders see the same press.
        if(phase=="menu.touch.drag"){
            if(!tunerPressed){MenuPointer(origin,ButtonState.Pressed);tunerPressed=true;}
            MenuPointer(point,ButtonState.Pressed,true);
        }else if(phase=="menu.touch.end" || phase=="menu.touch.cancel"){
            if(phase=="menu.touch.end"){
                MenuPointer(point,ButtonState.Pressed,tunerPressed);
                if(!tunerPressed)DirectTaps++;
            }
            if(tunerPressed || phase=="menu.touch.end")MenuPointer(point,ButtonState.Released);
            tunerPressed=false;gestureMenu=null;
        }
    }
    internal static int DirectTaps {get;private set;}
    internal static int DirectScrolls {get;private set;}
    // The game's input snapshot can trail a delivered hover by one update.
    // Replace only the previous position in the stock tooltip hit test. A
    // click, a mod-supplied coordinate and the world's input keep their timing.
    private static void UseCurrentHover(ref int x, ref int y)
    {
        if (!HostedInputDevices.GetHoverMovement(out var previous, out var current)) return;
        float scale = Game1.options.uiScale;
        if (x != (int)(previous.X / scale) || y != (int)(previous.Y / scale)) return;
        x = (int)(current.X / scale);
        y = (int)(current.Y / scale);
    }

    public static void ShopHover(ShopMenu __instance, ref int x, ref int y)
    {
        if (__instance.GetType() == typeof(ShopMenu) && ReferenceEquals(__instance, Game1.activeClickableMenu))
            UseCurrentHover(ref x, ref y);
    }

    public static void MenuHover(ref int x,ref int y)
    {
        if(!HostedInputDevices.Active && TouchMenu!=null&&TouchMenu==Game1.activeClickableMenu){x=finger.X;y=finger.Y;}
        else if(Game1.activeClickableMenu is GameMenu gm && gm.GetCurrentPage()?.GetType()==typeof(InventoryPage))
            UseCurrentHover(ref x, ref y);
    }
    private static IClickableMenu? Page(IClickableMenu? target)=>target is GameMenu gm?gm.GetCurrentPage():target;
    internal static void Touch(string phase,long data)
    {
        if((int)((ulong)data>>32)!=generation||backdrop==null||backdrop!=Game1.activeClickableMenu||leaf==null)return;
        var p=new Point((int)MathF.Round(Project(((data>>16)&65535)*backdropViewport.Width/65535f,backdropViewport.Width,1/backdropScale)),
            (int)MathF.Round(Project((data&65535)*backdropViewport.Height/65535f,backdropViewport.Height,1/backdropScale)));
        if(PcModSettings.IsTuner(leaf)){TouchTuner(phase,p);return;}
        if(phase=="menu.touch.begin"){
            EndRail();
            deferredDismiss=0;
            ReleaseModDrag();
            TouchMenu=backdrop;gestureMenu=leaf;gesturePage=Page(leaf);finger=origin=p;scrollY=p.Y;
            if (gesturePage != null && ModScrollPage(gesturePage))
                modGesture.Begin(p.X, p.Y, OnModScrollbar(gesturePage, p), scrollOnly: ItemSpawner(gesturePage));
            draggedRing=null;
            Game1.setMousePosition(p.X,p.Y,true);
            dragging=scrolling=holdingControl=false;return;
        }
        if(gestureMenu!=leaf||gesturePage!=Page(leaf)){EndRail();ReleaseModDrag();gestureMenu=null;return;}
        if(phase=="menu.touch.cancel"){
            EndRail();
            ReleaseModDrag();
            FinishRingDrag(null);
            if(holdingControl)leaf.releaseLeftClick(finger.X,finger.Y);
            holdingControl=false;gestureMenu=null;return;
        }
        finger=p;
        Game1.setMousePosition(p.X,p.Y,true);
        if(phase=="menu.touch.move")return;
        if (railOwner == null && !dragging && gesturePage is OptionsPage page &&
            page.GetType() == typeof(OptionsPage) && !GameMenu.forcePreventClose &&
            OptionsRail(page).Contains(origin) &&
            LaunchSettings.Read<ClickableTextureComponent>(page,"scrollBar",false) is { visible:true } thumb &&
            (phase=="menu.touch.drag" || !thumb.bounds.Contains(origin)))
        {
            railX = thumb.bounds.Center.X;
            page.receiveLeftClick(railX,thumb.bounds.Center.Y,true);
            railOwner = page;
        }
        if (railOwner is { } activeRail)
        {
            activeRail.leftClickHeld(railX,p.Y);
            dragging = true;
            if (phase=="menu.touch.end") { EndRail(); gestureMenu=null; }
            return;
        }
        // UI Info Suite handles its tab in SMAPI before GameMenu.receiveLeftClick.
        // Consume this one stationary gesture before enqueuing a synthetic mouse edge.
        if (phase=="menu.touch.end" && !dragging && leaf is GameMenu gm &&
            ModMenuTab.Click(gm,origin,p))
        {
            DirectTaps++;
            gestureMenu=null;
            return;
        }
        if (gesturePage != null && ModScrollPage(gesturePage))
        {
            if (phase == "menu.touch.drag") { dragging = true; ModDrag(gesturePage, p); return; }
            gestureMenu = null;
            if (modGesture.Kind == ModMenuGesture.Mode.Tap)
            {
                DirectTaps++;
                if (ModConfigNavigation.Tap(gesturePage,origin,p)) return;
                if (ItemSpawner(gesturePage) &&
                    LaunchSettings.Read<Rectangle>(gesturePage!,"SearchBoxBounds",false).Contains(p))
                    spawnerFocus.Tap(gesturePage);
                MenuPointer(p, ButtonState.Pressed);
                MenuPointer(p, ButtonState.Released);
            }
            else ReleaseModDrag();
            return;
        }
        if(phase=="menu.touch.drag"){
            if(!dragging){
                dragging=true;
                int dx=Math.Abs(p.X-origin.X),dy=Math.Abs(p.Y-origin.Y);
                // Keep the scroll thumb and horizontal sliders directly draggable.
                if(gesturePage is ShopMenu shop){
                    scrolling=dy>dx&&shop.forSaleButtons.Any(row=>row.bounds.Contains(origin));
                    // Keep purchases and sales on the tap path. A drag can
                    // take hold of the native scrollbar without buying stock.
                    holdingControl=!scrolling&&shop.scrollBar.bounds.Contains(origin);
                }else{
                    scrolling=dy>dx&&gesturePage is (OptionsPage or SocialPage or CraftingPage or QuestLog)
                        &&origin.X<gesturePage.xPositionOnScreen+gesturePage.width-52;
                    holdingControl=!scrolling;
                }
                if(holdingControl){
                    var ring=gesturePage is InventoryPage inventory && Game1.player.CursorSlotItem==null
                        ? RingDragSlot(inventory,origin).Item as Ring : null;
                    leaf.receiveLeftClick(origin.X,origin.Y,true);
                    if(ReferenceEquals(Game1.player.CursorSlotItem,ring))draggedRing=ring;
                }
            }
            if(backdrop!=Game1.activeClickableMenu||gesturePage!=Page(leaf))return;
            if(scrolling){
                int steps=(p.Y-scrollY)/48;
                scrollY+=steps*48;
                for(int i=0;i<Math.Abs(steps);i++){leaf.receiveScrollWheelAction(Math.Sign(steps)*120);DirectScrolls++;}
            }else if(holdingControl)leaf.leftClickHeld(p.X,p.Y);
            return;
        }
        gestureMenu=null;
        if(!dragging){
            // A tap ends at its absolute touch position. Deliver one edge pair
            // through the game so SMAPI can consume its own painted controls.
            DirectTaps++;
            var position=Mouse.GetState();
            Mouse.QueuePointerInput(position.X,position.Y,ButtonState.Pressed,false);
            Mouse.QueuePointerInput(position.X,position.Y,ButtonState.Released,false);
            return;
        }
        if(holdingControl&&backdrop==Game1.activeClickableMenu&&leaf.GetChildMenu()==null&&gesturePage==Page(leaf)){
            FinishRingDrag(p);
            leaf.releaseLeftClick(p.X,p.Y);
        }
        holdingControl=false;
    }
    internal static void Dismiss(long token)
    {
        if(token!=generation||backdrop==null||!ReferenceEquals(Game1.activeClickableMenu,backdrop)||
            backdrop.GetChildMenu()!=null||
            (backdrop is ItemGrabMenu chest && (chest.heldItem!=null||isChestOverlayModal?.Invoke()==true))||
            (backdrop is GameMenu && GameMenu.forcePreventClose))return;
        // A touch placement was queued for the next game update. Do not
        // return the stack before that tap has had a chance to merge it.
        if(HardwareMenuInput.HasInterruptedDrag && HostedInputDevices.HasPendingPointerInput)
        {
            deferredDismiss=generation;
            return;
        }
        if(Game1.player.CursorSlotItem!=null && !HardwareMenuInput.ReturnForClose(backdrop))return;
        if(!backdrop.readyToClose())return;
        backdrop.exitThisMenu();
        SyncMenuBounds();
    }
}
#endif
