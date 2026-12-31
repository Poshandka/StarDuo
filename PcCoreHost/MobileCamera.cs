#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

internal static class MobileCamera
{
    private static readonly MethodInfo StockDraw=typeof(SpriteBatch).GetMethod(nameof(SpriteBatch.Draw),
        [typeof(Texture2D),typeof(Vector2),typeof(Rectangle?),typeof(Color),typeof(float),typeof(Vector2),
         typeof(float),typeof(SpriteEffects),typeof(float)])!;
    private static readonly FieldInfo? ScreenField=typeof(Game1).GetField("_screen",BindingFlags.Instance|BindingFlags.NonPublic);
    // Two RGBA world targets share one limit, including a reusable pinch target.
    private const long WorldTextureBytes=2L*1920*1080*4;
    private static int preferredTier=-2;
    private static Point lastHud;
    private static Point appliedView;
    internal static readonly bool FitZoomAtAllocation =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_ZOOM_ALLOCATION") != "1";
    private static void ConfigureWorldBudget()
    {
        if (preferredTier != -2) return;
        var value = Foundation.NSUserDefaults.StandardUserDefaults.StringForKey("launcher.DM_WORLD_BUDGET")
            ?? Environment.GetEnvironmentVariable("DM_WORLD_BUDGET");
        preferredTier = HostedWorldBudget.Configure(value);
    }

    private static Point TargetSize(int width, int height)
    {
        ConfigureWorldBudget();
        return HostedWorldBudget.Fit(width, height, preferredTier == -1 ? HostedWorldBudget.Tier : preferredTier);
    }

    // Keep the stock assignment and disposal. The first draw after a zoom
    // runs before ApplyWorldBudget can normally replace the oversized target.
    public static RenderTarget2D CreateWorldTarget(GraphicsDevice device,int width,int height,bool mipMap,
        SurfaceFormat format,DepthFormat depth,int samples,RenderTargetUsage usage)
    {
        if(installed && preferredTier!=-2 && !mipMap && format==SurfaceFormat.Color && depth==DepthFormat.None &&
            samples==0 && usage==RenderTargetUsage.PreserveContents && MobileWorld.Ready &&
            Game1.game1 is { takingMapScreenshot:false, screen:{IsDisposed:false,IsContentLost:false} old } game &&
            GameRunner.instance.gameInstances.Count==1 && device==old.GraphicsDevice)
        {
            var wanted=TargetSize(width,height);
            bool carry=MobileHud.Tablet && width==old.Width && height==old.Height &&
                WorldTargetPlan.CanCarryTarget(width,height,old.ActualWidth,old.ActualHeight,wanted,HostedWorldBudget.Holding);
            var window=game.localMultiplayerWindow;
            bool zoom=FitZoomAtAllocation && !carry && device.RenderTargetCount==0 && MobileWorld.WorldInput &&
                Game1.activeClickableMenu==null && !Game1.IsMultiplayer &&
                WorldTargetPlan.CanFitZoom(appliedView,new Point(window.Width,window.Height),
                    new Point(old.Width,old.Height),new Point(old.ActualWidth,old.ActualHeight),
                    width,height,Game1.options.zoomLevel,wanted);
            if(carry || zoom)
            {
                var next=new RenderTarget2D(device,wanted.X,wanted.Y,mipMap,format,depth,samples,usage);
                next.SetHostedWorldSize(width,height);
                if(zoom) HostedTimeline.Add(HostedTimeline.Kind.ZoomAllocation,width,height,(long)wanted.X*wanted.Y);
                return next;
            }
        }
        return new RenderTarget2D(device,width,height,mipMap,format,depth,samples,usage);
    }

    private static void ApplyWorldBudget()
    {
        if(!installed || Game1.game1 is not { takingMapScreenshot:false } game || GameRunner.instance.gameInstances.Count!=1 ||
            game.screen is not { IsDisposed:false } world || game.uiScreen is not { IsDisposed:false } hud)return;
        ConfigureWorldBudget();
        var device=world.GraphicsDevice;
        if(device.RenderTargetCount!=0 || !MobileWorld.WorldInput || Game1.activeClickableMenu!=null)return;
        var wanted=TargetSize(world.Width,world.Height);
        if(world.ActualWidth!=wanted.X || world.ActualHeight!=wanted.Y)
        {
            var window=game.localMultiplayerWindow;
            ResizeWorldBuffer(game,device,new Point(window.Width,window.Height),world.Width,world.Height);
            world=game.screen;
        }
        var view=game.localMultiplayerWindow;
        appliedView=new Point(view.Width,view.Height);
        bool changed=HostedWorldBudget.LogicalWidth!=world.Width || HostedWorldBudget.LogicalHeight!=world.Height ||
            HostedWorldBudget.PixelWidth!=world.ActualWidth || HostedWorldBudget.PixelHeight!=world.ActualHeight;
        if(changed || lastHud.X!=hud.ActualWidth || lastHud.Y!=hud.ActualHeight)
        {
            lastHud=new Point(hud.ActualWidth,hud.ActualHeight);
            HostedWorldBudget.SetGeometry(world.Width,world.Height,world.ActualWidth,world.ActualHeight);
            if(changed)HostedFrameMetrics.WorldBudgetChanged();
            HostedTimeline.Add(HostedTimeline.Kind.WorldTargets,world.Width,world.Height,0);
            HostedTimeline.Add(HostedTimeline.Kind.WorldTargets,world.ActualWidth,world.ActualHeight,1);
            HostedTimeline.Add(HostedTimeline.Kind.WorldTargets,lastHud.X,lastHud.Y,2);
        }
    }
    private static RenderTarget2D? spare;
    private static Point spareDrawable;
    private static long spareExpiry;
    private static bool installed,committing;
    private static GameLocation? location;
    private static float presentedZoom;
    private static float? requestedRenderZoom;

    private static bool CanPresent => installed && MobileWorld.WorldInput && Game1.game1 is { takingMapScreenshot:false } &&
        GameRunner.instance.gameInstances.Count==1 && Game1.game1.screen is { IsDisposed:false };
    private static bool Presenting => location!=null && ReferenceEquals(location,Game1.currentLocation) && CanPresent;

    public static IEnumerable<T> ReplaceWorldComposite<T>(IEnumerable<T> instructions) where T:class
    {
        var operand=typeof(T).GetField("operand")!;
        var opcode=typeof(T).GetField("opcode")!;
        var body=instructions.ToArray();
        var world=body.FirstOrDefault(item=>Equals(operand.GetValue(item),StockDraw));
        if(world!=null)
        {
            // The original method composites the world before either HUD branch.
            // Preserve its batch state and all other draw calls.
            operand.SetValue(world,typeof(MobileCamera).GetMethod(nameof(DrawWorld))!);
            opcode.SetValue(world,OpCodes.Call);
            installed=true;
            AppContext.SetData("Stardew.WorldPresentation", (Func<Texture2D,float,Vector3>)WorldPresentation);
        }
        return body;
    }

    public static void KeepWorldBuffer(Game1 __instance,ref bool __result)
    {
        if(!__result && __instance==Game1.game1 && (Presenting ||
            !__instance.takingMapScreenshot && __instance.screen is { } world && (world.Width!=world.ActualWidth || world.Height!=world.ActualHeight)))__result=true;
    }

    internal static void Begin(float zoom)
    {
        location=CanPresent?Game1.currentLocation:null;
        presentedZoom=zoom;
        committing=false;
    }

    internal static void Update()
    {
        ApplyWorldBudget();
        if(spare is not null && (HostedWorldBudget.MemoryHold || !MobileWorld.WorldInput || Stopwatch.GetTimestamp()>=spareExpiry))
            ReleaseSpare();
        if(location!=null && (!ReferenceEquals(location,Game1.currentLocation) ||
            committing && Math.Abs(Game1.options.zoomLevel-presentedZoom)<.0001f))Clear();
    }

    internal static void SetZoom(float zoom,float target,bool complete)
    {
        if(!Presenting)
        {
            Clear();
            Game1.options.desiredBaseZoomLevel=zoom;
            return;
        }
        presentedZoom=zoom;
        committing=complete;
        if(complete)
        {
            RequestRenderZoom(zoom);
            return;
        }
        // Prepare a wider buffer before the displayed zoom reaches it. Keep
        // small gestures at high zoom from needing a full wide-angle buffer.
        float renderZoom=Game1.options.desiredBaseZoomLevel;
        float needed=Math.Min(zoom,target);
        if(needed<renderZoom-.0001f)
            RequestRenderZoom(needed switch
            {
                >=1.25f => 1.25f,
                >=.90f => .90f,
                _ => MobileWorld.MinimumZoom
            });
    }

    private static void RequestRenderZoom(float zoom)
    {
        if(Game1.options.desiredBaseZoomLevel==zoom)return;
        requestedRenderZoom=zoom;
        Game1.options.desiredBaseZoomLevel=zoom;
    }

    public static bool RefreshPinchViewport(Game1 __instance)
    {
        if(requestedRenderZoom is not float requested || requested!=Game1.options.baseZoomLevel)return true;
        requestedRenderZoom=null;
        if(!Presenting || __instance!=Game1.game1 || Game1.graphics.SynchronizeWithVerticalRetrace!=Game1.options.vsyncEnabled ||
            __instance.uiScreen is not {IsDisposed:false} hud)return true;

        var window=__instance.localMultiplayerWindow;
        var device=Game1.graphics.GraphicsDevice;
        var back=device.PresentationParameters;
        if(window.Width!=back.BackBufferWidth || window.Height!=back.BackBufferHeight ||
            window.Width!=(Game1.graphics.IsFullScreen?Game1.graphics.PreferredBackBufferWidth:__instance.Window.ClientBounds.Width) ||
            window.Height!=(Game1.graphics.IsFullScreen?Game1.graphics.PreferredBackBufferHeight:__instance.Window.ClientBounds.Height) ||
            hud.Width!=(int)Math.Ceiling(window.Width/Game1.options.uiScale) ||
            hud.Height!=(int)Math.Ceiling(window.Height/Game1.options.uiScale))return true;

        // A pinch changes the world viewport while the drawable and HUD
        // keep their original size. Keep the stock viewport and lighting
        // updates, without reconfiguring the drawable or rebuilding the HUD.
        int width=(int)Math.Ceiling(window.Width*(1f/Game1.options.zoomLevel));
        int height=(int)Math.Ceiling(window.Height*(1f/Game1.options.zoomLevel));
        if(__instance.screen.Width!=width || __instance.screen.Height!=height)
            ResizeWorldBuffer(__instance,device,new Point(window.Width,window.Height),width,height);
        Game1.updateViewportForScreenSizeChange(false,window.Width,window.Height);
        return false;
    }

    private static void ResizeWorldBuffer(Game1 game,GraphicsDevice device,Point drawable,int width,int height)
    {
        if(spare is { } cached && (cached.IsDisposed || cached.IsContentLost ||
            cached.GraphicsDevice!=device || spareDrawable!=drawable))ReleaseSpare();

        var current=game.screen;
        var size=TargetSize(width,height);
        RenderTarget2D next;
        if(spare is { } reusable && reusable.Width==width && reusable.Height==height && reusable.ActualWidth==size.X && reusable.ActualHeight==size.Y)
        {
            next=reusable;
            spare=null;
        }
        else
        {
            // Dispose the older spare before allocating another target.
            ReleaseSpare();
            next=new RenderTarget2D(device,size.X,size.Y,false,SurfaceFormat.Color,DepthFormat.None,0,RenderTargetUsage.PreserveContents){Name="@Game1.screen"};
            if(size.X!=width || size.Y!=height)next.SetHostedWorldSize(width,height);
        }

        long bytes=(long)current.ActualWidth*current.ActualHeight*4;
        if(!HostedWorldBudget.MemoryHold && ScreenField is not null && !current.IsContentLost &&
            WorldTargetPlan.KeepZoomSpare(current.Width,current.Height,width,height,Presenting) && bytes+(long)size.X*size.Y*4<=WorldTextureBytes)
        {
            // The stock property setter disposes the previous target. Transfer
            // ownership first so the next pinch can reuse this world buffer.
            ReleaseSpare();
            ScreenField.SetValue(game,next);
            spare=current;
            spareDrawable=drawable;
            spareExpiry=Stopwatch.GetTimestamp()+3*Stopwatch.Frequency;
        }
        else game.screen=next;
    }

    internal static void ReleaseSpare()
    {
        spare?.Dispose();
        spare=null;
    }

    internal static void Clear()
    {
        location=null;
        committing=false;
        requestedRenderZoom=null;
    }

    internal static float VisibleZoom(float renderZoom)=>Presenting?Math.Max(renderZoom,presentedZoom):renderZoom;

    internal static bool AlignMousePress(Microsoft.Xna.Framework.Input.MouseState? action=null,bool primary=false)
    {
        // The desktop game divides the raw sample by zoom; DynamicShader then
        // maps that position to the ground. Undo only our extra crop here.
        float scale=Game1.options.zoomLevel;
        float displayed=VisibleZoom(scale);
        if (displayed<=scale || Game1.game1.screen is not { } scene)
            return Microsoft.Xna.Framework.Input.HostedInputDevices.AlignWorldPress(ref Game1.oldMouseState,action:action,primary:primary);
        float ratio=scale/displayed;
        Vector2 origin=Crop(scene.Width,scene.Height,ratio)*scale;
        return Microsoft.Xna.Framework.Input.HostedInputDevices.AlignWorldPress(ref Game1.oldMouseState,ratio,origin.X,origin.Y,action,primary);
    }

    internal static Vector2 WorldPoint(Vector2 unit)
    {
        if(MobileShader.Current is {} shader && shader.TryPick(unit,out var ground))return ground;
        var viewport=Game1.viewport;
        float renderZoom=Game1.options.zoomLevel;
        float ratio=renderZoom/VisibleZoom(renderZoom);
        return new Vector2(viewport.X,viewport.Y)+Crop(viewport.Width,viewport.Height,ratio)
            +unit*new Vector2(viewport.Width*ratio,viewport.Height*ratio);
    }

    public static void DrawWorld(SpriteBatch batch,Texture2D texture,Vector2 position,Rectangle? source,Color color,
        float rotation,Vector2 origin,float scale,SpriteEffects effects,float layer)
    {
        float displayed=VisibleZoom(scale);
        if(displayed>scale)
        {
            var area=source??texture.Bounds;
            position-=Crop(area.Width,area.Height,scale/displayed)*displayed;
            scale=displayed;
        }
        if(ReferenceEquals(texture,Game1.game1?.screen))MobileShader.Current?.Presented(position,scale);
        batch.Draw(texture,position,source,color,rotation,origin,scale,effects,layer);
    }

    // Mods which combine the world and HUD need the same camera as the
    // stock world draw. Their HUD remains in output coordinates.
    private static Vector3 WorldPresentation(Texture2D scene,float scale)
    {
        float displayed=ReferenceEquals(scene,Game1.game1?.screen)?VisibleZoom(scale):scale;
        var offset=displayed>scale?-Crop(scene.Width,scene.Height,scale/displayed)*displayed:Vector2.Zero;
        if(ReferenceEquals(scene,Game1.game1?.screen))MobileShader.Current?.Presented(offset,displayed);
        return new Vector3(offset,displayed);
    }

    private static Vector2 Crop(int width,int height,float ratio)
    {
        if(ratio>=1)return Vector2.Zero;
        float visibleWidth=width*ratio,visibleHeight=height*ratio;
        if(Game1.viewportFreeze)return new Vector2((width-visibleWidth)/2,(height-visibleHeight)/2);
        var viewport=Game1.viewport;
        var place=Game1.currentLocation;
        var focus=place.forceViewportPlayerFollow?Game1.player.Position:Game1.player.StandingPixel.ToVector2();
        var clamp=Game1.viewportClampArea;
        float left=clamp.IsEmpty?0:clamp.X;
        float mapWidth=clamp.IsEmpty?place.Map.DisplayWidth:clamp.Width;
        return new Vector2(
            CropAxis(viewport.X,width,visibleWidth,focus.X,left,mapWidth,place.forceViewportPlayerFollow),
            CropAxis(viewport.Y,height,visibleHeight,focus.Y,0,place.Map.DisplayHeight,place.forceViewportPlayerFollow));
    }

    private static float CropAxis(float viewOrigin,float full,float visible,float focus,float mapOrigin,float mapSize,bool follow)
    {
        float start=focus-visible/2;
        if(!follow)start=visible>mapSize?mapOrigin+(mapSize-visible)/2:
            Math.Clamp(start,mapOrigin,mapOrigin+mapSize-visible);
        return Math.Clamp(start-viewOrigin,0,Math.Max(0,full-visible));
    }
}
#endif
