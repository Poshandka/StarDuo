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
    private long nextTemperatureCheck;
    private readonly ShaderFrameBudget budget=new();
    private Func<bool>? useRoofModels;
    private Action<bool>? setRoofModels;
    private GameLocation? lastRoofLocation;
    private bool restoreRoofModels;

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
            {
                Current=new MobileShader(renderer);
                var info=PcSmapi.RegisteredMod("Latteholn.RuralsOfItaly");
                if(info?.GetType().GetProperty("ContentPack")?.GetValue(info)!=null)Current.BindReplacementRoofs();
            }
        }
        catch(Exception e) when(e is ArgumentException or MissingMemberException or NullReferenceException or TargetInvocationException)
        { Console.WriteLine("[Stardew] DynamicShader mobile controls unavailable: "+e.GetBaseException().Message); }
    }

    private void BindReplacementRoofs()
    {
        var type=renderer.GetType();
        var heights=type.GetField("_tileHeights",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(renderer);
        var catalog=heights?.GetType().GetProperty("Buildings")?.GetValue(heights);
        var read=catalog?.GetType().GetProperty("RoofsEnabled")?.GetMethod;
        var write=type.GetMethod("SetRoofsEnabled",[typeof(bool)]);
        if(read?.ReturnType!=typeof(bool) || write?.ReturnType!=typeof(void))return;
        useRoofModels=read.CreateDelegate<Func<bool>>(catalog);
        setRoofModels=write.CreateDelegate<Action<bool>>(renderer);
    }

    private void UpdateReplacementRoofs()
    {
        var location=Game1.currentLocation;
        if(setRoofModels==null || ReferenceEquals(location,lastRoofLocation))return;
        lastRoofLocation=location;
        // These sheets are repainted in place. The tile IDs still match the
        // shader's vanilla roof silhouettes and strips for extruded side walls.
        bool replaced=location?.NameOrUniqueName is "Town" or "Mountain" or "Forest" or "Railroad" or "Beach" or "BeachNightMarket";
        if(replaced && useRoofModels!())
        {
            setRoofModels(false);
            restoreRoofModels=true;
        }
        else if(!replaced && restoreRoofModels)
        {
            setRoofModels(true);
            restoreRoofModels=false;
        }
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

    internal void Update(Game game,bool suspended)
    {
        if(suspended || !game.IsActive || !MobileWorld.Ready)
        {
            nextTemperatureCheck=0;
            budget.Reset();
            HostedDynamicShader.MinimumDrawIntervalMilliseconds=0;
            return;
        }
        UpdateReplacementRoofs();
        long now=Environment.TickCount64;
        if(now>=nextTemperatureCheck)
        {
            budget.Sample(NSProcessInfo.ProcessInfo.ThermalState,now);
            HostedDynamicShader.MinimumDrawIntervalMilliseconds=budget.MinimumDrawMilliseconds;
            nextTemperatureCheck=now+2000;
        }
    }
}

internal sealed class ShaderFrameBudget
{
    private long? warmSince,coolSince;
    internal int MinimumDrawMilliseconds {get;private set;}
    internal void Reset(){warmSince=coolSince=null;MinimumDrawMilliseconds=0;}

    internal void Sample(NSProcessInfoThermalState state,long now)
    {
        if(state==NSProcessInfoThermalState.Nominal)
        {
            warmSince=null;
            coolSince??=now;
            if(now-coolSince.Value>=30000)MinimumDrawMilliseconds=0;
            return;
        }
        coolSince=null;
        warmSince??=now;
        // Allow normal 60 Hz timing jitter while aiming for 30 or 20 drawn frames.
        if(state==NSProcessInfoThermalState.Critical)MinimumDrawMilliseconds=47;
        else if(state==NSProcessInfoThermalState.Serious || now-warmSince.Value>=20000)MinimumDrawMilliseconds=31;
    }
}
#endif
