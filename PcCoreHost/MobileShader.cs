#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Reflection;
using Foundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using TileViewport = xTile.Dimensions.Rectangle;

internal sealed class MobileShader
{
    private static bool searched;
    internal static MobileShader? Current { get; private set; }
    private readonly Func<bool> active, inWorld;
    private readonly Func<float,float,Point> mapMouse;
    private readonly Func<TileViewport> view;
    private readonly Action<Texture2D> markGround;
    private readonly object renderer;
    private readonly MethodInfo rewrite;
    private readonly object groundRule;
    private GameLocation? place;
    private TileViewport viewport;
    private Vector2 drawable,offset;
    private float scale;
    private Texture2D? groundPixel;
    private static long nextTemperatureCheck;
    private static readonly ShaderFrameBudget budget=new();

    private MobileShader(object renderer)
    {
        this.renderer=renderer;
        var type=renderer.GetType();
        active=type.GetProperty("IsProjectionActive")!.GetMethod!.CreateDelegate<Func<bool>>(renderer);
        inWorld=type.GetProperty("IsInWorld")!.GetMethod!.CreateDelegate<Func<bool>>(renderer);
        view=type.GetProperty("ScreenViewport")!.GetMethod!.CreateDelegate<Func<TileViewport>>(renderer);
        mapMouse=type.GetMethod("MapMouse",[typeof(float),typeof(float)])!.CreateDelegate<Func<float,float,Point>>(renderer);
        markGround=type.GetMethod("MarkGroundTexture")!.CreateDelegate<Action<Texture2D>>(renderer);
        rewrite=type.GetMethod("RewriteWorldDraws")!;
        groundRule=Enum.Parse(rewrite.GetParameters()[2].ParameterType,"Ground");
    }

    internal static void FindLoadedShader()
    {
        if(searched || !MobileWorld.Ready)return;
        // SMAPI finishes loading the selected mods before loading the first farm.
        searched=true;
        var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("DynamicShader.Core.Rendering.RenderRuntime"))
            .FirstOrDefault(t=>t!=null);
        if(type==null)return;
        try
        {
            var runtime=type.GetField("_current",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null);
            if(runtime!=null && type.GetProperty("PerspectiveRenderer")?.GetValue(runtime) is {} renderer)
                Current=new MobileShader(renderer);
        }
        catch(Exception e) when(e is ArgumentException or MissingMemberException or NullReferenceException or TargetInvocationException)
        { Console.WriteLine("[Stardew] DynamicShader mobile controls unavailable: "+e.GetBaseException().Message); }
    }

    internal void WorldDrawn()
    {
        place=active() && Game1.currentLocation?.IsOutdoors==true ? Game1.currentLocation : null;
        if(place==null)return;
        viewport=view(); // original screen viewport, before the mod's optional overscan
        var window=Game1.game1.localMultiplayerWindow;
        drawable=new Vector2(window.Width,window.Height);
        Presented(Vector2.Zero,Game1.options.zoomLevel);
    }

    internal void Presented(Vector2 position,float zoom) { offset=position;scale=zoom; }

    internal bool TryPick(Vector2 unit,out Vector2 world)
    {
        world=default;
        if(place==null || !ReferenceEquals(place,Game1.currentLocation) || !active() || scale<=0 ||
            drawable.X<=0 || drawable.Y<=0)return false;
        var pixel=(unit*drawable-offset)/scale;
        var ground=mapMouse(pixel.X,pixel.Y); // includes the mod's terrain-height iteration
        world=new Vector2(viewport.X+ground.X,viewport.Y+ground.Y);
        return true;
    }

    internal Texture2D MarkerPixel(Texture2D original)
    {
        if(place==null || !inWorld())return original;
        if(groundPixel==null || groundPixel.IsDisposed || groundPixel.GraphicsDevice!=original.GraphicsDevice)
        {
            groundPixel?.Dispose();
            groundPixel=new Texture2D(original.GraphicsDevice,1,1);
            groundPixel.SetData(new[]{Color.White});
        }
        // Tag only our marker. The stock white texture is also used by HUD and other mods.
        markGround(groundPixel);
        return groundPixel;
    }

    internal void ProjectCompletedMarker(SpriteBatch batch)
    {
        if(place!=null && !inWorld())
            rewrite.Invoke(renderer,[batch,0,groundRule]);
    }

    internal static bool AsyncCompanionReadback { get; private set; }
    private static long nextSettingsCheck;
    private static string? Setting(string key) =>
        NSUserDefaults.StandardUserDefaults.StringForKey("launcher." + key) ?? Environment.GetEnvironmentVariable(key);

    internal static void UpdateThermal(Game game,bool suspended)
    {
        long now = Environment.TickCount64;
        if (now >= nextSettingsCheck)
        {
            nextSettingsCheck = now + 2000;
            HostedFramePacing.UserFrameCap = Setting("DM_FRAME_CAP") switch { "40" => 40, "30" => 30, _ => 60 };
            AsyncCompanionReadback = Setting("DM_ASYNC_READBACK") == "1";
            HostedFramePacing.ReduceMenuRate = Setting("DM_MENU_FPS") != "0";
        }
        if(suspended || !game.IsActive || !MobileWorld.Ready)
        {
            nextTemperatureCheck=0;
            budget.Reset();
            HostedDynamicShader.MinimumDrawIntervalMilliseconds=0;
            HostedDynamicShader.WarmFrameLimit=false;
            return;
        }
        if(now>=nextTemperatureCheck)
        {
            var thermal = NSProcessInfo.ProcessInfo.ThermalState;
            Microsoft.Xna.Framework.HostedFrameMetrics.Thermal = (int)thermal;
            budget.Sample(thermal,now);
            HostedDynamicShader.MinimumDrawIntervalMilliseconds=budget.MinimumDrawMilliseconds;
            // A loaded but temporarily inactive/manual Radiance controller cannot
            // acknowledge a heat request. Keep the host fallback available.
            HostedDynamicShader.WarmFrameLimit=budget.WarmFrameLimit;
            nextTemperatureCheck=now+2000;
        }
    }
}

internal sealed class ShaderFrameBudget
{
    private long? warmSince,coolSince,belowSeriousSince;
    internal int MinimumDrawMilliseconds {get;private set;}
    internal bool WarmFrameLimit {get;private set;}
    internal void Reset(){warmSince=coolSince=belowSeriousSince=null;MinimumDrawMilliseconds=0;WarmFrameLimit=false;}

    internal void Sample(NSProcessInfoThermalState state,long now)
    {
        if(state==NSProcessInfoThermalState.Nominal)
        {
            warmSince=null;
            coolSince??=now;
            if(now-coolSince.Value>=30000)Reset();
            return;
        }
        coolSince=null;
        warmSince??=now;
        if(state is NSProcessInfoThermalState.Critical or NSProcessInfoThermalState.Serious)
        {
            belowSeriousSince=null;
            WarmFrameLimit=false;
            MinimumDrawMilliseconds=state==NSProcessInfoThermalState.Critical ? 47 : 31;
            return;
        }
        belowSeriousSince??=now;
        if(now-warmSince.Value>=20000 && (MinimumDrawMilliseconds==0 || now-belowSeriousSince.Value>=30000))
        {
            MinimumDrawMilliseconds=0;
            WarmFrameLimit=true;
        }
    }
}
#endif
