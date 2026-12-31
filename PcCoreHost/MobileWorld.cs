#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using Foundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject=StardewValley.Object;

/// <summary>Mobile intents driven through the PC game's collision, input and tool APIs.</summary>
internal sealed class MobileWorld
{
    internal enum Intent { Walk, Check, Talk, Chest, Exit, Approach, Seed, Gather, CollectDrop, LoadMachine, Place, Axe, Pick, Hoe, Water, Weed, Grass, Weapon }
    private sealed record Target(Point Tile,Intent Action=Intent.Walk,NPC? Actor=null,object? Subject=null,Item? Input=null,bool Quiet=false,Vector2? GroundPoint=null,bool FromApproach=false,bool AllowNearbyExit=true,int MineAction=-1)
    {
        // An unreachable control can be approached, but it must not activate a different door.
        public Target Approach()=>new(Tile,Intent.Approach,Quiet:Quiet,AllowNearbyExit:AllowNearbyExit && Action is (Intent.Walk or Intent.Approach or Intent.Exit));
    }
    private static MobileWorld? current;
#if !MACOS_PC_CORE
    private MobileMoveIt? moveIt;
    private bool checkedMoveIt;
    internal void CancelMoveIt() => moveIt?.Stop();
    internal void InterruptMoveIt() => moveIt?.Invalidate();
    internal bool CapturesMovePad(in GamePadState state) => moveIt?.CapturesPad(state)==true;
#endif
    [ThreadStatic] private static bool checkingTouchAction;
    private readonly List<Point> route=[];
    private readonly List<Vector2> steering=[];
    private readonly List<Rectangle> characterBounds=[];
    private int steeringNode=-1,steeringLeg;
    private Vector2 steeringOrigin,steeringGoal;
    private Target? target,swing;
    private GameLocation? location,swingLocation,markerLocation;
    private Tool? swingTool;
    private int next,ticks,lastPlan,markerState,detourCorners;
    private bool held,dragging,replanned,pending;
    private Vector2 pendingPoint;
    private GameLocation? pendingLocation;
    private bool pendingQuiet,pendingHeld;
    private SObject? pendingTapItem;
    private (GameLocation Location, DialogueBox Menu, GameLocation.afterQuestionBehavior Answer)? foodQuestion;
    // A held touch must never trigger an action in the next location.
    // Keep that guard without retaining the previous world after a warp.
    private WeakReference<GameLocation>? pressedLocation;
    private bool PressMatches => pressedLocation != null && pressedLocation.TryGetTarget(out var map)
        && ReferenceEquals(map, Game1.currentLocation);
    private Point pressedTile;
    private bool showPress;
    private Target? tapDestination;
    private IEnumerator<List<Point>?>? tapSearch;
    private Point tapOrigin;
    private long nextSearchSlice,requestTime,walkingSince;
    private Vector2 walkStart;
    private double? lastTapToMoveMilliseconds;
    private Vector2 progressPosition;
    private double stalled,markerUntil,clock;
    private double nextDetour,nextProbe,nextActorPlan;
    private Point markerTile;
    private bool groundMarker;
    internal const float MinimumZoom=.75f;
    private float zoomStart,zoomVisual,zoomTarget;
    private double zoomCommitAt;
    private bool zooming,zoomSettling,settingsApplied;
    private static readonly bool PinchTest=Environment.GetEnvironmentVariable("STARDUO_PINCH_UI_TEST")=="1";
    private bool testGesture,testWalkingAtStart,testGoalRetained;
    private Point? testGoal;
    private Vector2 testPrevious;
    private int testFrames,testMovingFrames,testStoppedFrames,testStoppedRun,testMaxStoppedRun,testBeginTick,testEndTick,testLastSampleTick;
    private float testDistance,testStartZoom,testEndZoom;
    private int swings,selections;
    private const double MovementBetweenAttacks = .25;
    private double combatTravelSeconds;
    private double planMilliseconds;
    private readonly Queue<string> recentInputs=new();
    private void Trace(string value){recentInputs.Enqueue(ticks+":"+value);while(recentInputs.Count>8)recentInputs.Dequeue();}
    public bool AutoCombat {get;private set;}=NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.PcAutoCombat");
    public bool Walking=>target!=null&&next<route.Count;
    public static bool Ready=>Game1.gameMode==3&&Game1.player!=null&&Game1.currentLocation?.Map!=null;
    public static bool WorldInput=>Ready&&CompanionMenus.AllowsWorld&&!Game1.eventUp&&Game1.currentMinigame==null&&!Game1.fadeToBlack;
    private static bool CanNavigate=>WorldInput || (Ready && Game1.eventUp &&
        Game1.CurrentEvent is { isFestival:true, playerControlSequence:true } && Game1.player.CanMove &&
        Game1.activeClickableMenu==null && Game1.currentMinigame==null && !Game1.dialogueUp &&
        !Game1.freezeControls && !Game1.fadeToBlack && Game1.locationRequest==null);
    public MobileWorld(){current=this;}
    public int PointerMode
    {
        get
        {
            if(Ready && Game1.activeClickableMenu is DialogueBox dialogue){
                if(ReadField<Response[]>(dialogue,"responses") is not {Length:>0})return 2;
                if(CompanionMenus.ShowsWorldDialogue)return 6;
            }
            return CanNavigate?1:0;
        }
    }
    public object Diagnostic=>new {walking=Walking,action=target?.Action.ToString(),tile=target?.Tile.ToString(),
        routeNodes=route.Count,routeIndex=next,marker=markerState,quiet=target?.Quiet??false,
        planning=tapDestination!=null,lastTapToMoveMilliseconds,
        tool=Ready?Game1.player.CurrentTool?.GetType().Name:null,swings,selections,planMilliseconds,
        position=Ready?Game1.player.Position.ToString():null,usingTool=Ready&&Game1.player.UsingTool,
        canMove=Ready&&Game1.player.CanMove,recentInputs=recentInputs.ToArray(),
        autoCombat=AutoCombat,zoom=Ready?VisibleZoom:0,zoomTarget,
        pinch=PinchTest?PinchDiagnostic:null};
    private object PinchDiagnostic=>new {active=testGesture,walkingAtStart=testWalkingAtStart,
        goalRetained=testGoalRetained,goal=testGoal?.ToString()??"",frames=testFrames,movingFrames=testMovingFrames,
        stoppedFrames=testStoppedFrames,maxStoppedRun=testMaxStoppedRun,distance=testDistance,
        beginTick=testBeginTick,endTick=testEndTick,startZoom=testStartZoom,endZoom=testEndZoom};
    public void Publish(Action<string,object?> put)
    {
        put("touch.mode",PointerMode);put("combat.enabled",AutoCombat?1:0);
#if !MACOS_PC_CORE
        if (moveIt!=null)
        {
            put("moveIt.available",1);put("moveIt.active",moveIt.Active?1:0);
            put("moveIt.repeat",moveIt.Continuous?1:0);put("moveIt.undo",moveIt.CanUndo?1:0);
            put("moveIt.multi",moveIt.MultiSelect?1:0);put("moveIt.copy",moveIt.CopyMode?1:0);
        }
#endif
        put("walk.active",Walking?1:0);put("walk.action",target?.Action.ToString()??"");
        put("walk.marker",markerState);put("camera.zoom",Ready?VisibleZoom:1);
        if(PinchTest&&Ready)
        {
            put("touch.test.fixtureReady",Environment.GetEnvironmentVariable("STARDUO_PINCH_FIXTURE_READY")=="1");
            put("touch.test.tick",ticks);put("touch.test.x",Game1.player.Position.X);put("touch.test.y",Game1.player.Position.Y);
            put("touch.test.zoom",VisibleZoom);put("touch.test.width",Game1.viewport.Width);
            put("touch.test.renderZoom",Game1.options.zoomLevel);
            put("touch.test.height",Game1.viewport.Height);put("touch.test.viewportX",Game1.viewport.X);put("touch.test.viewportY",Game1.viewport.Y);
            put("touch.test.walking",Walking);put("touch.test.goal",target?.Tile.ToString()??"");
            put("touch.test.press",showPress);put("touch.test.planning",tapSearch!=null);
            put("touch.test.tapToMoveMs",lastTapToMoveMilliseconds??0);
            put("touch.test.pinch",PinchDiagnostic);
        }
    }
    internal double? LastTapToMoveMilliseconds => lastTapToMoveMilliseconds;
    private static float VisibleZoom =>
#if MACOS_PC_CORE
        Game1.options.zoomLevel;
#else
        MobileCamera.VisibleZoom(Game1.options.zoomLevel);
#endif
    private static Vector2 WorldPoint(ulong point)
    {
        var unit=new Vector2((point>>32)/65535f,(point&0xffff)/65535f);
#if MACOS_PC_CORE
        return new Vector2(Game1.viewport.X,Game1.viewport.Y)+unit*new Vector2(Game1.viewport.Width,Game1.viewport.Height);
#else
        return MobileCamera.WorldPoint(unit);
#endif
    }
    private static Point TileAt(Vector2 point) => new((int)MathF.Floor(point.X/64),(int)MathF.Floor(point.Y/64));
    public bool Handle(string name,long argument,long queuedAt)
    {
#if !MACOS_PC_CORE
        if (name=="stardew_move_it")
        {
            if (argument==0) moveIt?.Stop();
            else if (moveIt!=null) { CancelPointerWalk();moveIt.Begin(); }
            return true;
        }
        if (name=="stardew_move_repeat") { moveIt?.Repeat(argument!=0);return true; }
        if (name=="stardew_move_multi") { moveIt?.SetMode(true,argument!=0);return true; }
        if (name=="stardew_move_copy") { moveIt?.SetMode(false,argument!=0);return true; }
        if (name=="stardew_move_history") { CancelPointerWalk();moveIt?.History();return true; }
        if (name=="stardew_move_undo") { moveIt?.Undo();return true; }
        if (moveIt?.Active==true)
        {
            if (name=="camera.begin") moveIt.Gesture(name,default);
            if (name.StartsWith("world.",StringComparison.Ordinal))
            {
                if (Ready)
                {
                    bool point=name is "world.preview" or "world.tap" or "world.drag" or "world.move_release" or "world.hold";
                    moveIt.Gesture(name,point?TileAt(WorldPoint((ulong)argument)):default);
                }
                return true;
            }
        }
        if (name=="world.move_release") return true;
        // A queued overlay tap can outlive the finger which started it. The
        // native direct-touch observer hands back ownership before a real tap.
        if (HostedInputDevices.MouseOwnsWorld && name is ("world.preview" or "world.tap" or "world.hold" or "world.drag"))
        {
            CancelPointerWalk();
            return true;
        }
#endif
        if(name is not ("world.preview" or "world.preview_cancel")&&
            (name.StartsWith("world.",StringComparison.Ordinal)||name.StartsWith("camera.",StringComparison.Ordinal)))Trace(name+":"+argument);
        if(name=="world.preview")
        {
            pressedLocation=Ready?new(Game1.currentLocation):null;
            showPress=CanNavigate&&Game1.fadeToBlackAlpha<=0 && GamePad.GetHostedManualState().ThumbSticks.Left.LengthSquared()<=.01f;
            if(showPress)pressedTile=TileAt(WorldPoint((ulong)argument));
            return true;
        }
        if(name=="world.preview_cancel"){pressedLocation=null;showPress=false;return true;}
        if(name=="stardew_auto_combat")
        {combatTravelSeconds=0;AutoCombat=argument!=0;NSUserDefaults.StandardUserDefaults.SetBool(AutoCombat,"StarDuo.PcAutoCombat");return true;}
        if(name.StartsWith("camera."))
        {
            if(name=="camera.cancel")
            {
                InterruptCamera();
                FinishPinchTest();return true;
            }
            if(name=="camera.begin")
            {
                if(!WorldInput)return true;
                // Discard only the unfinished one-finger gesture. The route and
                // hosted movement remain live throughout the camera gesture.
                if(pendingQuiet||pendingHeld)pending=false;
                showPress=held=dragging=false;zooming=true;zoomSettling=true;
                zoomStart=zoomVisual=zoomTarget=VisibleZoom;
#if !MACOS_PC_CORE
                MobileCamera.Begin(zoomStart);
#endif
                if(PinchTest)
                {
                    testGesture=true;testWalkingAtStart=Walking;testGoal=target?.Tile;testGoalRetained=true;
                    testPrevious=Game1.player.Position;testFrames=testMovingFrames=testStoppedFrames=testStoppedRun=testMaxStoppedRun=0;
                    testDistance=0;testBeginTick=testLastSampleTick=ticks;testEndTick=0;testStartZoom=testEndZoom=VisibleZoom;
                }
            }
            else if(name is "camera.change" or "camera.end")
            {
                if(zooming&&Ready)zoomTarget=Math.Clamp(zoomStart*argument/1000000f,MinimumZoom,1.65f);
                if(name=="camera.end")
                {
                    zooming=false;
                    zoomCommitAt=clock+.12;
                    FinishPinchTest();
                }
            }
            return true;
        }
        if(name=="world.hold_end"){held=false;return true;}
        if(name=="world.drag_end")
        {
            if(dragging&&argument!=0)Cancel();
            dragging=false;return true;
        }
        if(name is "world.tap" or "world.drag" or "world.hold")
        {
            showPress=false;
            if(!CanNavigate||Game1.fadeToBlackAlpha>0||(pressedLocation!=null&&!PressMatches))return true;
            var manual=GamePad.GetHostedManualState();
            if(manual.ThumbSticks.Left.LengthSquared()>.01f)return true;
            var point=WorldPoint((ulong)argument);
#if !MACOS_PC_CORE
            // A texture tool targets the touched pixels directly. Never turn that
            // tap into a chest action, harvest, tool swap or queued movement.
            if (name != "world.drag" && WorldInput && Game1.player.CurrentTool is GenericTool tool &&
                MobileTextures.TryResolve(tool, out var textureAction))
            {
                CancelPointerWalk();
                if (Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.freezeControls &&
                    Game1.player.CanMove && !Game1.player.UsingTool && !Game1.player.isEating && MapTile(TileAt(point)))
                    MobileTextures.Use(tool, textureAction, (int)point.X, (int)point.Y, name == "world.hold");
                return true;
            }
#endif
            pending=true;pendingPoint=point;pendingLocation=Game1.currentLocation;
            pendingQuiet=name=="world.drag";pendingHeld=name=="world.hold";
            pendingTapItem=name=="world.tap"?Game1.player.ActiveObject:null;
            requestTime=name=="world.tap"?queuedAt:0;
            dragging=pendingQuiet;held=pendingHeld;
            if(pendingQuiet)markerState=0;
            return true;
        }
        return false;
    }
#if !MACOS_PC_CORE
    public void CancelPointerWalk()
    {
        Cancel();
        markerState=0;
        pressedLocation=null;
    }
#endif
    public void Cancel()
    {
        pending=held=dragging=showPress=false;target=null;pendingTapItem=null;pendingLocation=null;
        ClearTapSearch();walkingSince=0;
        route.Clear();steeringNode=-1;next=0;stalled=0;GamePad.SetHostedAssistance(Vector2.Zero);
    }
    private void FinishPinchTest()
    {
        if(!PinchTest||!testGesture)return;
        SamplePinchTest();testGesture=false;testEndTick=ticks;testEndZoom=Ready?VisibleZoom:0;
    }
    private void SamplePinchTest()
    {
        if(!PinchTest||!testGesture||!Ready||ticks<=testLastSampleTick)return;
        testLastSampleTick=ticks;
        testGoalRetained&=target?.Tile==testGoal;
        float distance=Vector2.Distance(testPrevious,Game1.player.Position);testPrevious=Game1.player.Position;
        if(ticks<=testBeginTick)return;
        testFrames++;testDistance+=distance;
        if(distance>.1f){testMovingFrames++;testStoppedRun=0;}
        else{testStoppedFrames++;testMaxStoppedRun=Math.Max(testMaxStoppedRun,++testStoppedRun);}
    }
    internal void InterruptCamera()
    {
        bool active=zooming||zoomSettling;
        zooming=zoomSettling=false;
        if(!active||!Ready)return;
        zoomTarget=zoomVisual;
        ApplyZoom();
    }
    private void ApplyZoom()
    {
#if MACOS_PC_CORE
        Game1.options.desiredBaseZoomLevel=zoomVisual;
#else
        MobileCamera.SetZoom(zoomVisual,zoomTarget,!zoomSettling);
#endif
        if(!zoomSettling)NSUserDefaults.StandardUserDefaults.SetDouble(zoomVisual,"StarDuo.PcZoom");
    }
    public void Update(GameTime time)
    {
        ticks++;double dt=Math.Clamp(time.ElapsedGameTime.TotalSeconds,0,.1);clock+=dt;
        SamplePinchTest();
#if !MACOS_PC_CORE
        if (!checkedMoveIt && WorldInput)
        {
            checkedMoveIt=true;
            moveIt=MobileMoveIt.Connect();
        }
        moveIt?.Update();
#endif
        if(foodQuestion is {} previous && (!Ready || Game1.currentLocation!=previous.Location || CompanionMenus.Current!=previous.Menu))
        {
            if(previous.Location.afterQuestion==previous.Answer)previous.Location.afterQuestion=null;
            foodQuestion=null;
        }
        if(!Ready)
        {
            Cancel();markerState=0;settingsApplied=zooming=zoomSettling=false;
            location=markerLocation=swingLocation=null;
            swing=null;swingTool=null;
#if !MACOS_PC_CORE
            MobileCamera.Clear();
            MobileCamera.ReleaseSpare();
#endif
            return;
        }
#if !MACOS_PC_CORE
        MobileCamera.Update();
#endif
        if(walkingSince!=0&&Walking&&Vector2.DistanceSquared(Game1.player.Position,walkStart)>1)
        {
            lastTapToMoveMilliseconds=Math.Round(Stopwatch.GetElapsedTime(walkingSince).TotalMilliseconds,2);
            walkingSince=0;
        }
        if(markerState!=0)
        {
            if(Game1.currentLocation!=markerLocation||Game1.fadeToBlack||(Game1.eventUp&&!CanNavigate))markerState=0;
            else if(target is {Quiet:false} && target.Tile==markerTile)
                markerUntil=Math.Max(markerUntil,clock+.35);
            else if(clock>=markerUntil)markerState=0;
        }
        if(markerState==0)markerLocation=null;
        if(!settingsApplied)
        {
            float saved=(float)NSUserDefaults.StandardUserDefaults.DoubleForKey("StarDuo.PcZoom");
            if(saved>=MinimumZoom&&saved<=1.65f)Game1.options.desiredBaseZoomLevel=saved;
            settingsApplied=true;
        }
        if(zoomSettling&&!WorldInput)InterruptCamera();
        if(zoomSettling)
        {
            zoomVisual+=(zoomTarget-zoomVisual)*(float)(1-Math.Exp(-dt/.018));
            if(!zooming&&Math.Abs(zoomTarget-zoomVisual)<.001f)
            {
                zoomVisual=zoomTarget;
                zoomSettling=clock<zoomCommitAt;
            }
            ApplyZoom();
        }
        if(swing!=null&&(!Game1.player.UsingTool||Game1.currentLocation!=swingLocation||Game1.player.CurrentTool!=swingTool))
        {swing=null;swingTool=null;swingLocation=null;}
        if(location!=null&&location!=Game1.currentLocation){Cancel();markerState=0;location=null;}
        var input=GamePad.GetHostedManualState();
        bool manual=input.ThumbSticks.Left.LengthSquared()>.01f||input.DPad.Up==ButtonState.Pressed||
            input.DPad.Down==ButtonState.Pressed||input.DPad.Left==ButtonState.Pressed||input.DPad.Right==ButtonState.Pressed;
        if(manual)Cancel();
#if !MACOS_PC_CORE
        if (moveIt?.Pad(input,dt)==true)
        {
            if (target!=null || pending || tapSearch!=null || held || dragging) CancelPointerWalk();
            return;
        }
#endif
        if(!CanNavigate){
            pendingLocation=null;pendingTapItem=null;
            combatTravelSeconds=0;
            if(Game1.eventUp && (target!=null || tapSearch!=null || pending || held || dragging))Cancel();
            else {ClearTapSearch();pending=showPress=false;GamePad.SetHostedAssistance(Vector2.Zero);}
            return;
        }
        if(pending && pendingLocation!=Game1.currentLocation)pending=false;
        if(!pending){pendingLocation=null;pendingTapItem=null;}
        if(!pending && ((target?.Action==Intent.Place && !HoldsPlacement(target)) ||
           (tapDestination?.Action==Intent.Place && !HoldsPlacement(tapDestination))))
        {Cancel();markerState=0;}
        if(pending||target!=null||tapSearch!=null)RefreshCharacterBounds();
        if(pending&&(!pendingQuiet||!dragging||ticks-lastPlan>=2))
        {
            var request=Classify(pendingPoint,pendingQuiet);
            var item=pendingTapItem;
            pendingTapItem=null;
            if(item!=null && ReferenceEquals(item,Game1.player.ActiveObject) && WorldInput &&
                CompanionMenus.Current==null && !Game1.dialogueUp && !Game1.freezeControls)
            {
                if(request.Actor==null && item.Edibility!=SObject.inedible && HitSprite(Game1.player,pendingPoint))
                {
                    Cancel();markerState=0;
                    OfferFood(item);
                    return;
                }
                request=PlacementAt(pendingPoint,request,item);
            }
            if(pendingHeld&&request.Action==Intent.Walk)request=request with{Quiet=true};
            pending=false;pendingLocation=null;lastPlan=ticks;
            if(requestTime!=0)
            {
                request=ResolveTarget(request);
                if(!SameTarget(request,tapDestination)&&!SameTarget(request,target))BeginTapSearch(request,requestTime);
                else if(SameTarget(request,target))Mark(target!,true);
            }
            else
            {
                ClearTapSearch();
                if(!SameTarget(request,target))Request(request);
                else if(request.GroundPoint is Vector2 aim){
                    if(target!.GroundPoint is not Vector2 old||Vector2.DistanceSquared(old,aim)>16)
                        target=target with{GroundPoint=aim};
                    if(!request.Quiet)Mark(target,true);
                }else Mark(target!,true);
            }
        }
        AdvanceTapSearch();
        if(target?.Action==Intent.CollectDrop&&target.Subject is Chunk moving){
            if(!Valid(target)){Cancel();return;}
            var landing=DropTile(moving);
            if(landing!=target.Tile)Request(target with{Tile=landing});
        }
        if(target?.Actor is NPC actor && actor.TilePoint!=target.Tile &&
            (clock>=nextActorPlan || Distance(Game1.player.TilePoint,actor.TilePoint)<=1))
        {
            if(!Valid(target)){Cancel();return;}
            nextActorPlan=clock+.3;
            Request(target with{Tile=actor.TilePoint});
        }
        bool steering = manual || Walking || tapDestination != null || dragging;
        if (!steering) combatTravelSeconds = 0;
        if(Game1.player.CanMove&&!Game1.player.UsingTool)
        {
            if (steering) combatTravelSeconds += dt;
            if(!manual&&Walking)Follow(dt);
            else if(!manual&&target!=null)
            {
                if(!Valid(target)){target=null;held=false;}
                else
                {
                    var action=target;
                    if((Perform(action)||action.FromApproach)&&!held)target=null;
                }
            }
            // Give steering real, movable simulation time between native weapon animations.
            if(AutoCombat && (!steering || combatTravelSeconds >= MovementBetweenAttacks) && tapDestination==null &&
                (target==null||target.Action==Intent.Walk) &&
                input.Buttons.A==ButtonState.Released&&input.Buttons.X==ButtonState.Released)
                Fight();
        }
        else GamePad.SetHostedAssistance(Vector2.Zero);
    }
    private static int Distance(Point a,Point b)=>Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y);
    private static Vector2 Center(Point tile)=>new(tile.X*64+32,tile.Y*64+32);
    private static Vector2 Vector(Point tile)=>new(tile.X,tile.Y);
    private static SObject? ObjectAt(Point tile)=>Game1.currentLocation.Objects.TryGetValue(Vector(tile),out var obj)?obj:null;
    private static TerrainFeature? FeatureAt(Point tile)=>Game1.currentLocation.terrainFeatures.TryGetValue(Vector(tile),out var feature)?feature:null;
    private static bool MapTile(Point tile)=>Game1.currentLocation.isTileOnMap(tile);
    private static bool GroundHoe(Point tile)=>MapTile(tile)&&ObjectAt(tile)==null&&FeatureAt(tile)==null&&
        Game1.currentLocation.doesTileHaveProperty(tile.X,tile.Y,"Diggable","Back")!=null;
    private static string? TileAction(Point tile)=>MapTile(tile)?Game1.currentLocation.doesTileHaveProperty(tile.X,tile.Y,"Action","Buildings"):null;
    // ShippingBin implements doAction directly without advertising a building action tile.
    private static bool ShippingBinTile(Building? building,Point tile)=>
        building is ShippingBin && tile.Y==building.tileY.Value && building.occupiesTile(tile.X,tile.Y);
    private static Target? ReadyMachineAt(Vector2 point,Point tile)
    {
        // Object.draw puts the product bubble above its machine. Adjacent bubbles
        // can overlap at the edges, so prefer the closest visible icon.
        Target? best=null;
        float closest=float.MaxValue;
        float bob=4f*(float)Math.Round(Math.Sin(Game1.currentGameTime.TotalGameTime.TotalMilliseconds/250),2);
        for(int y=tile.Y+1;y<=tile.Y+2;y++)
        for(int x=(int)MathF.Floor((point.X-72)/64)+1;x<=(int)MathF.Floor((point.X+8)/64);x++)
        {
            var machineTile=new Point(x,y);
            if(ObjectAt(machineTile) is not {isTemporarilyInvisible:false, readyForHarvest.Value:true, heldObject.Value:not null} machine)continue;
            var relative=point-new Vector2(x*64-8,y*64-112+bob);
            if(relative.Y<0 || relative.Y>=96)continue;
            float distance=Vector2.DistanceSquared(relative,new Vector2(40,40));
            if(distance<=closest){closest=distance;best=new(machineTile,Intent.Check,Subject:machine);}
        }
        return best;
    }
    private static bool HasRaisedAction(Point tile,Point below)
    {
        var map=Game1.currentLocation;
        if(!MapTile(tile)||!MapTile(below))return false;
        var action=TileAction(below);
        if(action=="Mailbox"||action?.StartsWith("Billboard ",StringComparison.Ordinal)==true)return true;
        // A map action may be at the base of a two-row sign. A plain path above
        // an action is still walkable unless the map actually draws a fixture there.
        if(action!=null && (map.getTileIndexAt(tile,"Buildings")>=0 || map.getTileIndexAt(tile,"Front")>=0 ||
            map.getTileIndexAt(tile,"AlwaysFront")>=0))return true;
        foreach(var building in map.buildings)
        {
            if(ShippingBinTile(building,below))return true;
            if(!building.isActionableTile(below.X,below.Y,Game1.player))continue;
            if(building.occupiesTile(tile.X,tile.Y))return true;
            var local=below-new Point(building.tileX.Value,building.tileY.Value);
            if(building.GetData()?.GetActionAtTile(local.X,local.Y)=="Mailbox")return true;
        }
        return false;
    }
    private static bool HitSprite(Character character,Vector2 point)
    {
        var body=character.GetBoundingBox();body.Y-=64;body.Height+=64;
        return body.Contains(point);
    }
    private static bool HitActor(NPC npc,Vector2 point)=>!npc.IsInvisible&&HitSprite(npc,point);

    private static bool FoodAllowed(Farmer farmer,SObject food)
    {
        string? message=null;
        if(farmer.currentLocation is StardewValley.Locations.MineShaft mine && mine.getMineArea()==121 &&
            farmer.team.SpecialOrderRuleActive("SC_NO_FOOD"))
            message="Strings\\StringsFromCSFiles:Object.cs.13053";
        else if(farmer.hasBuff("25")&&!food.HasContextTag("ginger_item"))
            message="Strings\\StringsFromCSFiles:Nauseous_CantEat";
        if(message==null)return true;
        Game1.addHUDMessage(new HUDMessage(Game1.content.LoadString(message),3));
        return false;
    }
    private void OfferFood(SObject food)
    {
        var farmer=Game1.player;
        var map=Game1.currentLocation;
        if(!farmer.CanMove || farmer.UsingTool || farmer.isEating || farmer.canOnlyWalk || farmer.isRidingHorse() ||
            farmer.FarmerSprite.PauseForSingleAnimation || !Game1.objectData.TryGetValue(food.ItemId,out var data) ||
            !FoodAllowed(farmer,food))return;
        bool drink=data.IsDrink && food.preserve.Value!=SObject.PreserveType.Pickle;
        string prompt=Game1.content.LoadString(drink?"Strings\\StringsFromCSFiles:Game1.cs.3159":"Strings\\StringsFromCSFiles:Game1.cs.3160",food.DisplayName);
        void Answer(Farmer who,string choice)
        {
            if(foodQuestion is not {} question || question.Answer!=Answer || CompanionMenus.Current!=question.Menu)return;
            foodQuestion=null;
            if(choice!="Yes" || who!=farmer || who.currentLocation!=map || !ReferenceEquals(who.ActiveObject,food) ||
                food.Stack<=0 || who.isEating || Game1.eventUp || Game1.fadeToBlack || !FoodAllowed(who,food))return;
            // The original Eat_Yes handler consumes or rejects the held stack and runs the eating/drinking animation.
            who.mostRecentlyGrabbedItem=food;
            map.answerDialogueAction("Eat_Yes",Array.Empty<string>());
        }
        farmer.faceDirection(2);
        map.createQuestionDialogue(prompt,map.createYesNoResponses(),Answer);
        if(Game1.activeClickableMenu is DialogueBox menu)foodQuestion=(map,menu,Answer);
    }

    private static Target PlacementAt(Vector2 point,Target existing,SObject item)
    {
        if(!item.isPlaceable() || existing.Action is Intent.Talk or Intent.Weapon or Intent.Chest or Intent.Gather or
            Intent.CollectDrop or Intent.LoadMachine or Intent.Seed)return existing;
        var tile=TileAt(point);
        if(!MapTile(tile) || ((existing.Action is Intent.Check or Intent.Exit) &&
            (existing.Tile==tile || existing.Subject!=null)))return existing;
        var map=Game1.currentLocation;
        var farmer=Game1.player;
        // This probe checks the tile independently of the farmer's current reach.
        if(!farmer.bathingClothes.Value && !farmer.onBridge.Value && !Utility.isPlacementForbiddenHere(map) &&
            item.canBePlacedHere(map,Vector(tile)))
            return new(tile,Intent.Place,Input:item,AllowNearbyExit:false);
        if(existing.Action==Intent.Walk && item.Category!=SObject.SeedsCategory)
            return new(tile,Intent.Approach,AllowNearbyExit:false);
        return existing;
    }
    private static bool HoldsPlacement(Target target)=>target.Input is SObject {Stack:>0} item && ReferenceEquals(Game1.player.ActiveObject,item);
    private static bool CanPlaceNow(Target target)=>HoldsPlacement(target) &&
        Utility.playerCanPlaceItemHere(Game1.currentLocation,target.Input,target.Tile.X*64+32,target.Tile.Y*64+32,Game1.player);
    private static int MineActionAt(StardewValley.Locations.MineShaft mine, Point tile) =>
        MapTile(tile) ? mine.getTileIndexAt(tile, "Buildings", "mine") : -1;

    private static bool TryMineLadder(StardewValley.Locations.MineShaft mine, Point tile, out Point foot, out int action)
    {
        foot = tile;
        action = MineActionAt(mine, tile);
        if (action is 115 or 173 or 174) return true;
        // Only a contiguous ladder on the mine sheet can redirect a tap.
        // The upper three tiles are visible but the game handles the base.
        if (action is not (67 or 83 or 99)) return false;
        while (action < 115)
        {
            foot.Y++;
            action += 16;
            if (MineActionAt(mine, foot) != action) return false;
        }
        return true;
    }

    private static Target Classify(Vector2 point,bool quiet)
    {
        var tile=TileAt(point);
        if(quiet)return new(tile,Quiet:true,GroundPoint:point);
        if(Game1.CurrentEvent is { isFestival:true } festival){
            foreach(var actor in festival.actors)
                if(HitActor(actor,point))return new(actor.TilePoint,Intent.Talk,actor,festival,AllowNearbyExit:false);
            if(MapTile(tile)){
                var box=new Rectangle(tile.X*64,tile.Y*64,64,64);
                var location=Game1.currentLocation;
                // Festival props and booths use Event.checkAction, including stalls
                // whose Buildings tiles have no Action property.
                if(TileAction(tile)!=null || ObjectAt(tile)!=null || festival.festivalProps.Any(prop=>prop.isColliding(box)) ||
                    (location.getTileIndexAt(tile,"Buildings")>=0 && !location.isTilePassable(new xTile.Dimensions.Location(tile.X,tile.Y),Game1.viewport)))
                    return new(tile,Intent.Check,Subject:festival,AllowNearbyExit:false);
            }
            return new(tile,GroundPoint:point,AllowNearbyExit:false);
        }
        if(Game1.currentLocation is Farm && Game1.mailbox.Count>0)
        {
            // Farm.draw positions the 20x24 unread bubble above the current
            // player's mailbox, including a farmhand's cabin or a moved house.
            var mailbox=Game1.player.getMailboxPosition();
            float bob=4f*(float)Math.Round(Math.Sin(Game1.currentGameTime.TotalGameTime.TotalMilliseconds/250),2);
            var relative=point-new Vector2(mailbox.X*64,mailbox.Y*64-144+bob);
            if(relative.X>=0 && relative.X<80 && relative.Y>=0 && relative.Y<96)
                return new(mailbox,Intent.Check);
        }
        // MineShaft.checkAction owns the exit prompt (115), descent (173) and
        // shaft prompt (174). Don't turn a tap into a different action en route.
        if (Game1.currentLocation is StardewValley.Locations.MineShaft mine
            && TryMineLadder(mine, tile, out var foot, out int mineAction))
            return new(foot, Intent.Check, Subject:mine, AllowNearbyExit:false, MineAction:mineAction);
        // Chunks also represent sparks and tool animations. Only target real loot.
        Chunk? closest=null;float nearest=32*32;
        foreach(var debris in Game1.currentLocation.debris){
            if(!Collectible(debris))continue;
            foreach(var chunk in debris.Chunks){
                float distance=Vector2.DistanceSquared(point,chunk.GetVisualPosition()+new Vector2(24,24));
                if(distance<nearest){closest=chunk;nearest=distance;}
            }
        }
        if(closest!=null)return new(DropTile(closest),Intent.CollectDrop,Subject:closest);
        foreach(var npc in Game1.currentLocation.characters)
        {
            if(HitActor(npc,point))return new(npc.TilePoint,npc is Monster?Intent.Weapon:Intent.Talk,npc,npc);
        }
        if(ReadyMachineAt(point,tile) is {} product)return product;
        if(FeatureAt(tile) is Tree tree)return new(tile,Intent.Axe,Subject:tree);
        if(FeatureAt(tile) is FruitTree fruit)return new(tile,fruit.fruit.Count>0?Intent.Gather:Intent.Axe,Subject:fruit);
        if(FeatureAt(tile) is Grass grass)return new(tile,Intent.Grass,Subject:grass);
        foreach(var clump in Game1.currentLocation.resourceClumps)
            if(clump.occupiesTile(tile.X,tile.Y))return new(tile,
                clump.parentSheetIndex.Value is 600 or 602?Intent.Axe:Intent.Pick,Subject:clump);
        var obj=ObjectAt(tile);
        if(obj is Chest chest)return new(tile,Intent.Chest,Subject:chest);
        if(obj!=null)
        {
            if(obj.IsWeeds())return new(tile,Intent.Weed,Subject:obj);
            if(obj.IsTwig())return new(tile,Intent.Axe,Subject:obj);
            if(obj.IsBreakableStone())return new(tile,Intent.Pick,Subject:obj);
            if(obj.IsSpawnedObject)return new(tile,Intent.Gather,Subject:obj);
            if(obj.checkForAction(Game1.player,true))return new(tile,Intent.Check,Subject:obj);
            if(!obj.isTemporarilyInvisible && Game1.player.ActiveObject is {} input && obj.GetMachineData()!=null)
                return new(tile,Intent.LoadMachine,Subject:obj,Input:input);
        }
        if(TileAction(tile)!=null)return new(tile,Intent.Check);
        var dirt=Game1.currentLocation.GetHoeDirtAtTile(Vector(tile));
        if(dirt?.readyForHarvest()==true&&dirt.crop?.GetHarvestMethod()==StardewValley.GameData.Crops.HarvestMethod.Grab)
            return new(tile,Intent.Gather,Subject:dirt);
        if(Game1.player.ActiveObject is SObject seed&&seed.Category==-74&&dirt!=null)
            return new(tile,Intent.Seed,Subject:dirt,Input:seed);
        if(dirt?.state.Value==0)return new(tile,Intent.Water,Subject:dirt);
        var map=Game1.currentLocation;
        if(MapTile(tile) && (map.isActionableTile(tile.X,tile.Y,Game1.player) ||
            ShippingBinTile(map.getBuildingAt(Vector(tile)),tile)))
            return new(tile,Intent.Check);
        var below=new Point(tile.X,tile.Y+1);
        if(map.GetFridgePosition() is Point fridge && (tile==fridge || below==fridge))
            return new(fridge,Intent.Check);
        if(HasRaisedAction(tile,below))return new(below,Intent.Check);
        var entrance=NearbyEntrance(tile,point);
        if(entrance!=null)return entrance;
        if(Game1.player.CurrentTool is Hoe&&GroundHoe(tile))return new(tile,Intent.Hoe);
        return new(tile,GroundPoint:point);
    }
    private static Target? NearbyEntrance(Point tapped,Vector2 point,Func<Target,bool>? reachable=null)
    {
        var map=Game1.currentLocation;
        Target? nearest=null;
        float closest=float.PositiveInfinity;
        void Consider(Point tile,Intent action)
        {
            if(Math.Abs(tile.X-tapped.X)>1||Math.Abs(tile.Y-tapped.Y)>1)return;
            float distance=Vector2.DistanceSquared(point,Center(tile));
            if(distance>=closest)return;
            var candidate=new Target(tile,action);
            if(reachable!=null&&!reachable(candidate))return;
            closest=distance;nearest=candidate;
        }
        foreach(var warp in map.warps)
            if(!warp.npcOnly.Value)Consider(new(warp.X,warp.Y),Intent.Exit);
        foreach(var building in map.buildings)
        {
            if(building.humanDoor.X<0||building.humanDoor.Y<0)continue;
            var door=building.getPointForHumanDoor();
            if(Math.Abs(door.X-tapped.X)<=1&&Math.Abs(door.Y-tapped.Y)<=1&&building.GetIndoors()!=null)
                Consider(door,Intent.Check);
        }
        for(int y=tapped.Y-1;y<=tapped.Y+1;y++)
            for(int x=tapped.X-1;x<=tapped.X+1;x++)
            {
                var tile=new Point(x,y);
                if(!MapTile(tile))continue;
                if(map.doors.ContainsKey(tile)||IsEntranceAction(TileAction(tile)))Consider(tile,Intent.Check);
                else if(IsEntranceAction(map.doesTileHaveProperty(x,y,"TouchAction","Back")))Consider(tile,Intent.Exit);
            }
        return nearest;
    }
    private static bool IsEntranceAction(string? action)
    {
        if(string.IsNullOrWhiteSpace(action))return false;
        var verb=action.AsSpan().TrimStart();
        int end=verb.IndexOf(' ');
        if(end>=0)verb=verb[..end];
        return verb.StartsWith("Warp",StringComparison.OrdinalIgnoreCase)||
            verb.Equals("LockedDoorWarp",StringComparison.OrdinalIgnoreCase)||verb.Equals("Door",StringComparison.OrdinalIgnoreCase)||
            verb.Equals("MagicWarp",StringComparison.OrdinalIgnoreCase);
    }
    private static bool Valid(Target value)
    {
        if (value.Subject is StardewValley.Locations.MineShaft mine)
            return ReferenceEquals(mine, Game1.currentLocation) && Game1.locationRequest == null &&
                !Game1.fadeToBlack && value.MineAction >= 0 && MineActionAt(mine, value.Tile) == value.MineAction;
        if(value.Subject is Event festival)return ReferenceEquals(Game1.CurrentEvent,festival) &&
            (value.Actor==null || festival.actors.Contains(value.Actor));
        if(value.Subject is Chunk chunk)return Game1.currentLocation.debris.Any(d=>Collectible(d)&&d.Chunks.Contains(chunk));
        if(value.Actor!=null)return Game1.currentLocation.characters.Contains(value.Actor) &&
            (value.Actor is not Monster monster||monster.Health>0);
        if(value.Subject is ResourceClump clump)return Game1.currentLocation.resourceClumps.Contains(clump);
        if(value.Subject is TerrainFeature feature)return ReferenceEquals(FeatureAt(value.Tile),feature);
        if(value.Subject is SObject obj)return ReferenceEquals(ObjectAt(value.Tile),obj);
        return value.Action!=Intent.Hoe||GroundHoe(value.Tile);
    }
    private static bool Collectible(Debris debris)=>
        debris.debrisType.Value is Debris.DebrisType.OBJECT or Debris.DebrisType.ARCHAEOLOGY or Debris.DebrisType.RESOURCE;
    private static Point DropTile(Chunk chunk){
        Vector2 p=chunk.position.Value+new Vector2(24,24);return new((int)Math.Floor(p.X/64),(int)Math.Floor(p.Y/64));
    }
    private static int ToolScore(Item? item,Intent action)
    {
        if(item==null)return 0;
        return action switch {
            Intent.Axe=>item is Axe?10:0,Intent.Pick=>item is Pickaxe?10:0,
            Intent.Hoe=>item is Hoe?10:0,Intent.Water=>item is WateringCan water&&water.WaterLeft>0?10:0,
            Intent.Grass or Intent.Weed=>item is MeleeWeapon weapon?(weapon.isScythe()?30:20):
                action==Intent.Weed&&item is Axe or Pickaxe?10:0,
            Intent.Weapon=>item is MeleeWeapon melee&&!melee.isScythe()?10+melee.maxDamage.Value:0,_=>0};
    }
    private static int FindTool(Intent action)
    {
        int result=-1,score=0;var farmer=Game1.player;
        for(int slot=0;slot<Math.Min(farmer.MaxItems,farmer.Items.Count);slot++)
        {
            int rank=ToolScore(farmer.Items[slot],action);
            if(rank>score||rank>0&&rank==score&&slot==farmer.CurrentToolIndex){result=slot;score=rank;}
        }
        return result;
    }
    private static bool NeedsTool(Intent action)=>action>=Intent.Axe;
    private static bool SameTarget(Target candidate,Target? active)=>active!=null&&candidate.Tile==active.Tile&&
        candidate.Action==active.Action&&candidate.Subject==active.Subject&&candidate.Input==active.Input&&candidate.Quiet==active.Quiet&&
        candidate.MineAction==active.MineAction;
    private static bool CanLoadMachine(Target value)=>
        value.Subject is SObject machine && !machine.isTemporarilyInvisible &&
        value.Input is SObject input && ReferenceEquals(input,Game1.player.ActiveObject) &&
        machine.GetMachineData() is {} data &&
        machine.PlaceInMachine(data,input,probe:true,Game1.player,showMessages:false,playSounds:false);
    private static Target ResolveTarget(Target value)
    {
        bool unavailable=(value.Action==Intent.LoadMachine&&!CanLoadMachine(value))||
            (value.Action==Intent.Seed&&(!(value.Input is SObject seed)||
            Game1.currentLocation.GetHoeDirtAtTile(Vector(value.Tile))?.canPlantThisSeedHere(seed.ItemId)!=true))||
            (NeedsTool(value.Action)&&FindTool(value.Action)<0)||(value.Action!=Intent.Walk&&!Valid(value));
        return unavailable?value.Approach():value;
    }
    private void BeginTapSearch(Target value,long requestedAt)
    {
        Cancel();
        location=Game1.currentLocation;tapOrigin=Game1.player.TilePoint;
        tapDestination=value;tapSearch=Search(value,sliced:true).GetEnumerator();
        nextSearchSlice=0;requestTime=requestedAt;
    }
    private void ClearTapSearch()
    {
        tapSearch?.Dispose();tapSearch=null;tapDestination=null;
    }
    private void AdvanceTapSearch()
    {
        if(tapSearch==null||tapDestination is not Target value||!Game1.player.CanMove||Game1.player.UsingTool||Game1.fadeToBlackAlpha>0)return;
        if(Stopwatch.GetTimestamp()<nextSearchSlice)return;
        if(tapOrigin!=Game1.player.TilePoint)BeginTapSearch(value,requestTime);
        if(tapSearch!.MoveNext())
        {
            if(tapSearch.Current is not List<Point> path)
            {
                // Fixed-step catch-up can call Update more than once per draw.
                nextSearchSlice=Stopwatch.GetTimestamp()+Stopwatch.Frequency/100;
                return;
            }
            ClearTapSearch();
            ApplyRoute(value,path);
            if(Walking){walkingSince=requestTime;walkStart=Game1.player.Position;}
        }
        else if(value.Action!=Intent.Approach)
            BeginTapSearch(value.Approach(),requestTime);
        else
        {
            ClearTapSearch();
            Mark(value,false);
        }
    }
    private void Request(Target value)
    {
        value=ResolveTarget(value);
        var plan=Plan(value);
        if(plan==null&&value.Action!=Intent.Approach)
        {
            value=value.Approach();
            plan=Plan(value);
        }
        if(plan==null){Cancel();Mark(value,false);return;}
        ApplyRoute(value,plan);
    }
    private void ApplyRoute(Target value,List<Point> plan)
    {
        if(value.Action==Intent.Walk&&(plan.Count==0?Game1.player.TilePoint:plan[^1])!=value.Tile)
            value=value.Approach();
        Mark(value,true);
        if(plan.Count==0&&value.Action is Intent.Walk or Intent.Approach){Cancel();FinishGroundRoute(value);return;}
        StartRoute(value,plan);
    }
    private void StartRoute(Target value,List<Point> plan)
    {
        target=value;location=Game1.currentLocation;route.Clear();route.AddRange(plan);next=detourCorners=0;steeringNode=-1;replanned=false;
        progressPosition=Game1.player.Position;stalled=nextDetour=nextProbe=0;
    }
    private void FinishGroundRoute(Target arrived)
    {
        target=null;
        if(arrived.Action!=Intent.Approach || !arrived.AllowNearbyExit || arrived.Quiet || !WorldInput)return;
        // Only consider exits beside the spot actually reached. A wall must
        // not turn a tap into a long detour to a door on its other side.
        List<Point>? lastSteps=null;
        bool LocalEntrance(Target candidate)
        {
            var path=Plan(candidate);
            if(path==null||path.Count>3)return false;
            lastSteps=path;return true;
        }
        var entrance=NearbyEntrance(Game1.player.TilePoint,Center(arrived.Tile),LocalEntrance);
        if(entrance!=null && lastSteps!=null)
        {
            held=false;
            Trace($"approach.exit:{arrived.Tile}:{Game1.player.TilePoint}:{entrance.Tile}");
            StartRoute(entrance with{FromApproach=true},lastSteps);
        }
    }
    private List<Point>? Plan(Target value,bool detour=false)
    {
        using var search=Search(value,detour).GetEnumerator();
        return search.MoveNext()?search.Current:null;
    }
    private IEnumerable<List<Point>?> Search(Target value,bool detour=false,bool sliced=false)
    {
        var started=Stopwatch.GetTimestamp();var sliceStarted=started;var start=Game1.player.TilePoint;
        var goals=new HashSet<Point>();var pass=new Dictionary<Point,bool>();
        var feet=Game1.player.getStandingPosition();
        var body=Game1.player.GetBoundingBox();
        if(value.Action==Intent.Place && CanPlaceNow(value))
        {
            // Vanilla permits free placement for some furniture and wall coverings.
            yield return [];
            yield break;
        }
        bool Clear(Point p)
        {
            if(p==start)return true;
            if(pass.TryGetValue(p,out bool cached))return cached;
            var center=Center(p);
            bool valid=MapTile(p)&&(!detour||!CharactersBlock(center,center,feet,body))&&CanStandAt(center,feet,body);
            pass[p]=valid;return valid;
        }
        if(!detour&&value.GroundPoint is Vector2 direct&&MapTile(value.Tile)&&CanTravel(feet,direct,false))
        {
            yield return [value.Tile];
            yield break;
        }
        bool approachGround=value.Action is Intent.Walk or Intent.CollectDrop;
        if(detour && (approachGround||value.Action==Intent.Approach))
        {
            // A temporary obstruction must preserve even a nearest-reachable
            // ground destination chosen by the original tap.
            var destination=route[^1];
            if(!Clear(destination))yield break;
            goals.Add(destination);
        }
        else if(approachGround)
        {
            // If all four entrances are blocked, the tile cannot be reached
            // by a diagonal either. Search its surroundings immediately.
            bool Enterable(Point tile)=>Clear(tile)&&(tile==start||Directions.Any(d=>Clear(tile+d)));
            if(Enterable(value.Tile))goals.Add(value.Tile);
            else
                for(int radius=1;radius<=3&&goals.Count==0;radius++)
                    for(int x=value.Tile.X-radius;x<=value.Tile.X+radius;x++)
                        for(int y=value.Tile.Y-radius;y<=value.Tile.Y+radius;y++)
                        {var tile=new Point(x,y);if(Distance(tile,value.Tile)==radius&&Enterable(tile))goals.Add(tile);}
        }
        else
        {
            var solidFurniture=value.Action==Intent.Place && value.Input is Furniture furniture &&
                furniture.isGroundFurniture() && !furniture.isPassable()
                ?new Rectangle(value.Tile.X,value.Tile.Y,furniture.getTilesWide(),furniture.getTilesHigh()):Rectangle.Empty;
            foreach(var d in Directions){var tile=value.Tile+d;if(!solidFurniture.Contains(tile)&&Clear(tile))goals.Add(tile);}
            if(Distance(start,value.Tile)<=1 && !solidFurniture.Contains(start))goals.Add(start);
        }
        bool fallbackAllowed=!detour&&(approachGround||value.Action==Intent.Approach);
        if(goals.Count==0&&!fallbackAllowed)yield break;
        int Estimate(Point tile){
            if(goals.Count==0)return Distance(tile,value.Tile)*10;
            int best=int.MaxValue;
            foreach(var goal in goals){
                int dx=Math.Abs(goal.X-tile.X),dy=Math.Abs(goal.Y-tile.Y);
                best=Math.Min(best,10*Math.Max(dx,dy)+4*Math.Min(dx,dy));
            }
            return best;
        }
        var open=new PriorityQueue<Point,(int Total,int Remaining)>();
        var cost=new Dictionary<Point,int>{{start,0}};var closed=new HashSet<Point>();
        var parent=new Dictionary<Point,Point>();open.Enqueue(start,(0,0));
        Point? end=null,fallback=null;
        var aim=value.GroundPoint??Center(value.Tile);
        var bestFallback=(DistanceBand:int.MaxValue,WalkingCost:int.MaxValue,Exact:float.MaxValue);
        while(open.TryDequeue(out var tile,out _)&&closed.Count<5000)
        {
            if(!closed.Add(tile))continue;
            if(goals.Contains(tile)){end=tile;break;}
            // A clear tile can still be fenced off. Keep the closest spot on
            // the farmer's side in case none of the preferred goals are reachable.
            if(fallbackAllowed&&(tile!=value.Tile||value.Action!=Intent.Approach)){
                float distance=Vector2.Distance(Center(tile),aim);
                // Touch coordinate rounding should not send the farmer around
                // a whole enclosure for two otherwise equally close spots.
                var rank=((int)MathF.Round(distance/8),cost[tile],distance);
                if(rank.CompareTo(bestFallback)<0){fallback=tile;bestFallback=rank;}
            }
            foreach(var d in TravelDirections)
            {
                var near=tile+d;if(closed.Contains(near)||!Clear(near))continue;
                bool diagonal=d.X!=0&&d.Y!=0;
                if(diagonal&&(!Clear(new(tile.X+d.X,tile.Y))||!Clear(new(tile.X,tile.Y+d.Y))))continue;
                int nextCost=cost[tile]+(diagonal?14:10);
                if(cost.TryGetValue(near,out int known)&&known<=nextCost)continue;
                if(detour)
                {
                    var from=tile==start?feet:Center(tile);
                    if(CharactersBlock(from,Center(near),feet,body) ||
                        (tile==start&&!CanTravel(from,Center(near),false)))continue;
                }
                cost[near]=nextCost;parent[near]=tile;
                int heuristic=Estimate(near);open.Enqueue(near,(nextCost+heuristic,heuristic));
            }
            if(sliced&&(closed.Count&7)==0&&Stopwatch.GetElapsedTime(sliceStarted).TotalMilliseconds>=2)
            {
                yield return null;
                sliceStarted=Stopwatch.GetTimestamp();
            }
        }
        planMilliseconds=Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds,2);
        end??=fallback;
        if(end==null)yield break;
        var result=new List<Point>();var cursor=end.Value;
        while(cursor!=start){result.Add(cursor);cursor=parent[cursor];}
        result.Reverse();
        // Actions finish on an adjacent tile. Warps require one final step
        // onto the trigger, including when recovering a stalled route.
        if(value.Action==Intent.Exit&&end!=value.Tile)result.Add(value.Tile);
        yield return result;
    }
    private static readonly Point[] Directions=[new(0,-1),new(1,0),new(0,1),new(-1,0)];
    private static readonly Point[] TravelDirections=[..Directions,new(1,-1),new(1,1),new(-1,1),new(-1,-1)];
    private static bool CanStandAt(Vector2 point,Vector2 feet,Rectangle body)
    {
        body.Offset((int)Math.Round(point.X-feet.X),(int)Math.Round(point.Y-feet.Y));
        return !Game1.currentLocation.isCollidingPosition(body,Game1.viewport,true,0,false,Game1.player,true,false,false,true);
    }
    private void RefreshCharacterBounds()
    {
        characterBounds.Clear();
        var mount=Game1.player.mount;
        void Include(NPC npc)
        {
            if(npc.IsInvisible||npc.farmerPassesThrough||ReferenceEquals(npc,mount)||
                npc is Monster monster && (monster.Health<=0||monster.isGlider.Value))return;
            var bounds=npc.GetBoundingBox();
            if(npc.layingDown){bounds.Y-=64;bounds.Height+=64;}
            characterBounds.Add(bounds);
        }
        if(Game1.CurrentEvent is { isFestival:true } festival)
            foreach(var actor in festival.actors)Include(actor);
        else
            foreach(var npc in Game1.currentLocation.characters)Include(npc);
    }
    private bool CharactersBlock(Vector2 from,Vector2 to,Vector2 feet,Rectangle body)
    {
        if(characterBounds.Count==0)return false;
        var start=body;
        start.Offset((int)Math.Round(from.X-feet.X),(int)Math.Round(from.Y-feet.Y));
        var end=body;
        end.Offset((int)Math.Round(to.X-feet.X),(int)Math.Round(to.Y-feet.Y));
        var sweep=Rectangle.Union(start,end);
        int dx=end.X-start.X,dy=end.Y-start.Y;
        foreach(var bounds in characterBounds)
        {
            if(!sweep.Intersects(bounds))continue;
            // An NPC can walk into the farmer between updates. Allow escape
            // from that overlap, while still preventing movement deeper into it.
            int x=bounds.Center.X-start.Center.X,y=bounds.Center.Y-start.Center.Y;
            if((dx!=0||dy!=0)&&body.Intersects(bounds)&&start.Intersects(bounds)&&dx*x+dy*y<=0)continue;
            if(dx==0||dy==0)return true;
            // For a diagonal sweep, also test the axis perpendicular to travel.
            // Use doubled centres so odd-sized modded hitboxes retain half pixels.
            float cx=bounds.Left+bounds.Right-start.Left-start.Right;
            float cy=bounds.Top+bounds.Bottom-start.Top-start.Bottom;
            if(Math.Abs(dx*cy-dy*cx)<Math.Abs(dx)*(bounds.Height+start.Height)+Math.Abs(dy)*(bounds.Width+start.Width))return true;
        }
        return false;
    }
    private bool CanTravel(Vector2 from,Vector2 to,bool checkCharacters=true)
    {
        if(from==to)return true;
        var body=Game1.player.GetBoundingBox();var feet=Game1.player.getStandingPosition();
        if(checkCharacters&&CharactersBlock(from,to,feet,body))return false;
        int steps=(int)Math.Ceiling(Vector2.Distance(from,to)/12);
        for(int i=1;i<=steps;i++){
            if(!CanStandAt(Vector2.Lerp(from,to,(float)i/steps),feet,body))return false;
        }
        return true;
    }
    private bool SetSteeringCourse(Vector2 from,Vector2 to,bool checkCharacters=true)
    {
        var offset=to-from;
        float x=Math.Abs(offset.X),y=Math.Abs(offset.Y),minor=Math.Min(x,y),extra=Math.Abs(x-y);
        var major=x>=y?new Vector2(Math.Sign(offset.X),0):new Vector2(0,Math.Sign(offset.Y));
        var diagonal=new Vector2(Math.Sign(offset.X),Math.Sign(offset.Y))*minor;
        // A farmer runs in eight directions. Choose whole, collision-checked
        // legs once instead of crossing a joystick direction threshold every update.
        bool Fit(float lead)
        {
            var first=from+major*lead;var second=first+diagonal;
            if(!CanTravel(from,first,checkCharacters)||!CanTravel(first,second,checkCharacters)||!CanTravel(second,to,checkCharacters))return false;
            steering.Clear();
            if(Vector2.DistanceSquared(from,first)>1)steering.Add(first);
            if(Vector2.DistanceSquared(first,second)>1)steering.Add(second);
            if(steering.Count==0||Vector2.DistanceSquared(steering[^1],to)>1)steering.Add(to);
            return true;
        }
        if(extra<1||minor<1)return Fit(0);
        return (extra>=24&&Fit(extra/2))||Fit(0)||Fit(extra);
    }
    private void Follow(double dt)
    {
        if(target==null||clock<nextProbe)return;
        var position=Game1.player.getStandingPosition();
        Vector2 Waypoint(int index){
            var center=Center(route[index]);
            if(index==route.Count-1&&route[index]==target.Tile&&target.GroundPoint is Vector2 point&&
                (CanTravel(center,point,false)||CanTravel(position,point,false)))return point;
            return center;
        }
        float speed=Game1.player.getMovementSpeed();
        float tolerance=Math.Max(6,speed+1);
        float cornerTolerance=Math.Max(3,speed*.75f);
        float legTolerance=tolerance;
        var delta=Vector2.Zero;
        while(next<route.Count)
        {
            var aim=steeringNode==next&&route[next]==target.Tile&&target.GroundPoint is Vector2 exact
                &&Vector2.DistanceSquared(steeringGoal,exact)<1?steeringGoal:Waypoint(next);
            if(steeringNode!=next||Vector2.DistanceSquared(steeringGoal,aim)>4){
                int last=target.Action==Intent.Exit?route.Count-2:route.Count-1;
                // Follow the first turns around the blocker before smoothing
                // again, otherwise shortcuts can keep selecting its near edge.
                if(next<detourCorners)last=Math.Min(last,next);
                bool fitted=false;
                for(int i=Math.Min(next+5,last);i>=next;i--){
                    var candidate=Waypoint(i);
                    if(!SetSteeringCourse(position,candidate))continue;
                    next=i;aim=candidate;fitted=true;break;
                }
                if(!fitted)
                {
                    if(target.Action==Intent.Exit&&next==route.Count-1)
                    {
                        // Some warp triggers sit past the last walkable map tile.
                        steering.Clear();steering.Add(aim);
                    }
                    else if(!SetSteeringCourse(position,aim,false)){RouteAroundObstacle();return;}
                }
                steeringNode=next;steeringLeg=0;steeringOrigin=position;steeringGoal=aim;
            }
            while(steeringLeg<steering.Count)
            {
                // The running step can cross the end of a leg between updates.
                // Advance after crossing inside the narrow turn corridor.
                legTolerance=steeringLeg+1<steering.Count||next+1<route.Count?cornerTolerance:tolerance;
                var end=steering[steeringLeg];
                var error=end-position;
                if(error.LengthSquared()>legTolerance*legTolerance)
                {
                    var start=steeringLeg==0?steeringOrigin:steering[steeringLeg-1];
                    var leg=end-start;
                    float sideways=leg.X*error.Y-leg.Y*error.X;
                    if(leg==Vector2.Zero||Vector2.Dot(error,leg)>0||
                        sideways*sideways>legTolerance*legTolerance*leg.LengthSquared())break;
                }
                steeringLeg++;
            }
            if(steeringLeg<steering.Count){delta=steering[steeringLeg]-position;break;}
            steeringNode=-1;next++;
        }
        if(next>=route.Count)
        {
            GamePad.SetHostedAssistance(Vector2.Zero);Game1.player.Halt();
            if(target.Action is Intent.Walk or Intent.Approach){FinishGroundRoute(target);return;}
            if(target.Action==Intent.Exit){target=null;return;}
            return;
        }
        // The stock input path supplies run speed, collisions and the complete
        // walking animation. A one-shot route is never written into Position.
        // A sub-step sideways error is already inside the footfall. Do not
        // face left and right to correct it as the farmer runs straight.
        if(Math.Abs(delta.X)<=legTolerance*.65f)delta.X=0;
        if(Math.Abs(delta.Y)<=legTolerance*.65f)delta.Y=0;
        float remaining=delta.Length();
        if(remaining>0)
        {
            // Send the same one of the eight game directions that we probe.
            // Otherwise the game can round an analog vector into a hitbox.
            float x=Math.Abs(delta.X),y=Math.Abs(delta.Y);
            const float octantBoundary=.41421356f; // tan(22.5 degrees)
            delta=new Vector2(x<y*octantBoundary?0:Math.Sign(delta.X),y<x*octantBoundary?0:Math.Sign(delta.Y));
            delta.Normalize();
            float stride=Math.Max(remaining,speed);
            var ahead=position+delta*Math.Min(stride,64);
            bool warpStep=target.Action==Intent.Exit&&next==route.Count-1;
            if(CharactersBlock(position,ahead,position,Game1.player.GetBoundingBox()) ||
                (!warpStep&&!CanTravel(position,position+delta*Math.Min(stride,Math.Max(16,tolerance*2)),false)))
            {RouteAroundObstacle();return;}
        }
        GamePad.SetHostedAssistance(new Vector2(delta.X,-delta.Y));
        if(Vector2.DistanceSquared(Game1.player.Position,progressPosition)>4){progressPosition=Game1.player.Position;stalled=0;}
        else stalled+=dt;
        if(stalled>.8)
        {
            var retry=!replanned?Plan(target,detour:true):null;replanned=true;stalled=0;
            if(retry!=null){route.Clear();route.AddRange(retry);next=0;steeringNode=-1;}
            else if(target.Action!=Intent.Approach&&!target.FromApproach){Request(target.Approach());}
            else{var failed=target;Cancel();Mark(failed,false);}
        }
    }
    private void RouteAroundObstacle()
    {
        GamePad.SetHostedAssistance(Vector2.Zero);
        steeringNode=-1;stalled=0;
        if(target!=null&&clock>=nextDetour)
        {
            var alternate=Plan(target,detour:true);
            if(alternate!=null)
            {
                if(alternate.Count==0 && target.Action is Intent.Walk or Intent.Approach or Intent.CollectDrop)
                    alternate.Add(route[^1]);
                route.Clear();route.AddRange(alternate);next=0;
                detourCorners=Math.Min(2,alternate.Count);
                progressPosition=Game1.player.Position;nextDetour=clock+.3;
                return;
            }
            // A single-file passage may have no detour. Probe the existing
            // route frequently, but do not search the whole map every frame.
            nextDetour=clock+1.25;
        }
        nextProbe=clock+.15;
    }
    private bool Perform(Target value)
    {
        GamePad.SetHostedAssistance(Vector2.Zero);
        if(!Valid(value)){held=false;return true;}
        if(value.Action==Intent.CollectDrop){
            // The game's debris update owns magnetism, ownership, pickup delay,
            // collection audio and inventory capacity, including in multiplayer.
            held=false;return true;
        }
        if((value.Action==Intent.Seed&&!ReferenceEquals(value.Input,Game1.player.ActiveObject)) ||
            (value.Action==Intent.LoadMachine&&!CanLoadMachine(value))){held=false;Mark(value,false);return true;}
        var tile=value.Actor?.TilePoint??value.Tile;
        if(value.Action==Intent.Place)
        {
            held=false;
            var item=(SObject)value.Input!;
            int count=item.Stack;
            // tryToPlaceItem also returns true for a handled placement that the item declined.
            if(!HoldsPlacement(value) || !Utility.tryToPlaceItem(Game1.currentLocation,item,tile.X*64+32,tile.Y*64+32) ||
                (ReferenceEquals(Game1.player.ActiveObject,item) && item.Stack==count))Mark(value,false);
            return true;
        }
        if(Distance(Game1.player.TilePoint,tile)>1)
        {
            if(value.Actor!=null&&!replanned){Request(value with{Tile=tile});replanned=true;return false;}
            held=false;Mark(value,false);return true;
        }
        if(value.Subject is Tree {falling.Value:true})return false;
        var farmer=Game1.player;var from=farmer.TilePoint;
        if(tile!=from)farmer.faceDirection(tile.X>from.X?1:tile.X<from.X?3:tile.Y>from.Y?2:0);
        if(value.Subject is Event){
            held=false;
            if(!Game1.currentLocation.checkAction(new xTile.Dimensions.Location(tile.X,tile.Y),Game1.viewport,farmer))Mark(value,false);
            return true;
        }
        if(value.Action==Intent.Gather){
            held=false;
            bool collected=value.Subject is TerrainFeature terrain?terrain.performUseAction(Vector(tile)):
                Game1.currentLocation.checkAction(new xTile.Dimensions.Location(tile.X,tile.Y),Game1.viewport,farmer);
            if(!collected)Mark(value,false);
            return true;
        }
        if(NeedsTool(value.Action))
        {
            int slot=FindTool(value.Action);if(slot<0){held=false;Mark(value,false);return true;}
            StartTool(value,tile,slot);
            return true;
        }
        if(value.Action==Intent.Seed&&value.Input is SObject seed)
            return Utility.tryToPlaceItem(Game1.currentLocation,seed,tile.X*64+32,tile.Y*64+32);
        if(value.Actor!=null)return value.Actor.checkAction(farmer,Game1.currentLocation);
        if(value.Action is Intent.Chest or Intent.Check or Intent.LoadMachine)
        {
            held=false;
            // Dispatch one native action at the resolved tile. Some buildings
            // require a fresh action-button edge to open even when checkAction is called.
            bool previous=checkingTouchAction;
            checkingTouchAction=true;
            try
            {
                // Let the game's virtual entry choose gifts, mine rewards or storage.
                // Only storage requires the scoped right-click edge. Do not acquire
                // its mutex here: checkForAction owns the lock and open event.
                if(value.Action==Intent.Chest)
                {
                    if(value.Subject is not Chest box || !ReferenceEquals(ObjectAt(tile),box) ||
                       !box.checkForAction(farmer,false)) Mark(value,false);
                }
                else if(!Game1.tryToCheckAt(Vector(tile),farmer)) Mark(value,false);
            }
            finally { checkingTouchAction=previous; }
            return true;
        }
        return true;
    }
    public static bool TouchActionPressed(ref bool __result)
    {
        if(!checkingTouchAction)return true;
        __result=true;
        return false;
    }
    private void StartTool(Target value, Point tile, int slot)
    {
        var farmer=Game1.player;
        if(farmer.CurrentToolIndex!=slot){farmer.CurrentToolIndex=slot;selections++;}
        swing=value with{Tile=tile};swingLocation=Game1.currentLocation;swingTool=farmer.CurrentTool;
        farmer.lastClick=Center(tile);farmer.BeginUsingTool();
        if(farmer.canReleaseTool)farmer.EndUsingTool();
        swings++;
    }
    private void Fight()
    {
        if(!WorldInput || held && target?.Action!=Intent.Walk || Game1.player.UsingTool || !Game1.player.CanMove)return;
        var position=Game1.player.getStandingPosition();Monster? nearest=null;float distance=112*112;
        foreach(var npc in Game1.currentLocation.characters)
            if(npc is Monster {Health:>0} monster && Distance(Game1.player.TilePoint,monster.TilePoint)<=1)
            {float d=Vector2.DistanceSquared(position,monster.getStandingPosition());if(d<distance){nearest=monster;distance=d;}}
        if(nearest==null)return;
        int slot=FindTool(Intent.Weapon);
        if(slot<0)return;
        var tile=nearest.TilePoint;var from=Game1.player.TilePoint;
        if(tile!=from)Game1.player.faceDirection(tile.X>from.X?1:tile.X<from.X?3:tile.Y>from.Y?2:0);
        StartTool(new(tile,Intent.Weapon,nearest,nearest),tile,slot);
        combatTravelSeconds=0;
    }
    private void Mark(Target value,bool allowed)
    {
        markerState=value.Quiet?0:allowed&&value.Action!=Intent.Approach?1:-1;
        groundMarker=markerState>0 && value.Action==Intent.Walk;
        markerTile=value.Tile;markerLocation=Game1.currentLocation;
        markerUntil=clock+(groundMarker?.48:.85);
    }
    public static void DrawWorldMarker(Game1 __instance)
    {
        if(__instance!=Game1.game1)return;
#if !MACOS_PC_CORE
        MobileShader.Current?.WorldDrawn();
#endif
        current?.DrawMarker(Game1.spriteBatch);
    }
    private void DrawMarker(SpriteBatch batch)
    {
        if(!CanNavigate||dragging||Game1.fadeToBlackAlpha>0)return;
        bool preview=showPress&&PressMatches;
        bool planning=tapDestination!=null&&location==Game1.currentLocation;
        int state=markerState;
        var tile=preview?pressedTile:planning?tapDestination!.Tile:markerTile;
        bool move=false;
#if !MACOS_PC_CORE
        if (moveIt?.Active==true)
        {
            if (!moveIt.Marker(out tile,out state)) return;
            move=true;
            preview=state==0;
            planning=false;
        }
#endif
        if(!move&&!preview&&!planning&&(state==0||markerLocation!=Game1.currentLocation))return;
        var p=Game1.GlobalToLocal(Game1.viewport,Vector(tile)*64);
        int x=(int)MathF.Round(p.X),y=(int)MathF.Round(p.Y);
        bool tentative=preview||planning,compact=!move && (tentative||groundMarker);
        Color outline=tentative?new(104,72,43):state>0?new(51,78,42):new(106,55,44);
        Color accent=tentative?new(249,222,156):state>0?new(166,213,106):new(240,151,114);
        float fade=move||tentative?1:(float)Math.Clamp((markerUntil-clock)/.25,0,1);
        batch.Begin(samplerState:SamplerState.PointClamp,blendState:BlendState.AlphaBlend);
        var pixel=Game1.staminaRect;
#if !MACOS_PC_CORE
        pixel=MobileShader.Current?.MarkerPixel(pixel)??pixel;
#endif
        void Rect(int dx,int dy,int w,int h,Color color)=>batch.Draw(pixel,new Rectangle(x+dx,y+dy,w,h),color*fade);
#if !MACOS_PC_CORE
        if (move && moveIt?.Box is { } area && (area.Width>1 || area.Height>1))
        {
            int left=(area.X-tile.X)*64,top=(area.Y-tile.Y)*64;
            int w=area.Width*64,h=area.Height*64;
            Rect(left,top,w,h,accent*.12f);
            Rect(left,top,w,3,outline);Rect(left,top+h-3,w,3,outline);
            Rect(left,top,3,h,outline);Rect(left+w-3,top,3,h,outline);
            Rect(left+3,top+3,w-6,2,accent);Rect(left+3,top+h-5,w-6,2,accent);
            Rect(left+3,top+3,2,h-6,accent);Rect(left+w-5,top+3,2,h-6,accent);
        }
#endif
        // Mirror each pixel around the tile centre so all four tips meet the same grid.
        int inset=compact?13:4,arm=compact?9:12;
        void Corner(bool right,bool bottom)
        {
            void Pixel(int px,int py,int w,int h,Color color)=>
                Rect(right?64-inset-px-w:inset+px,bottom?64-inset-py-h:inset+py,w,h,color);
            Pixel(2,0,arm,4,outline);Pixel(0,2,4,arm,outline);
            Pixel(3,1,arm-2,2,accent);Pixel(1,3,2,arm-2,accent);Pixel(2,2,2,2,accent);
        }
        if(!compact)Rect(inset+2,inset+2,60-2*inset,60-2*inset,accent*(move?.29f:.12f));
        Corner(false,false);Corner(true,false);Corner(false,true);Corner(true,true);
        if(compact){Rect(30,29,4,6,outline);Rect(29,31,6,2,outline);Rect(31,30,2,3,accent);}
#if !MACOS_PC_CORE
        MobileShader.Current?.ProjectCompletedMarker(batch);
#endif
        batch.End();
    }
    public static bool ToolLocation(Character __instance,ref Vector2 __result)
    {
        var owner=current;
        if(owner?.swing!=null&&__instance==Game1.player&&Game1.currentLocation==owner.swingLocation&&Game1.player.CurrentTool==owner.swingTool)
        {__result=Center(owner.swing.Tile);return false;}
        return true;
    }
    public static void ControllerTool()
    {
#if !MACOS_PC_CORE
        if (HostedInputDevices.Active)
        {
            // Keep native tool selection, reach, charging and object removal.
            // Do not turn a world click into a touch action or a synthetic swing.
            if (HostedInputDevices.HardwarePointerActive && WorldInput && Game1.activeClickableMenu == null &&
                MobileCamera.AlignMousePress(Game1.input.GetMouseState(),primary:true))
                Game1.wasMouseVisibleThisFrame = true;
            return;
        }
#endif
        if(current==null||!WorldInput||Game1.player.UsingTool)return;
        current.Cancel();
        var request=Classify(Game1.player.GetToolLocation(true),false);
        current.Trace($"controller:{Game1.player.TilePoint}:{Game1.player.FacingDirection}:{request.Tile}:{request.Action}");
        if(!NeedsTool(request.Action))return;
        int slot=FindTool(request.Action);
        if(slot>=0&&Game1.player.CurrentToolIndex!=slot){Game1.player.CurrentToolIndex=slot;current.selections++;}
    }
    public static void NativeInputMode()
    {
        // PC auto-detection can miss a short native button press after mouse
        // input. Select its normal gamepad input path before consuming the edge.
        var state=GamePad.GetHostedManualState();
        if(Game1.options==null)return;
        var b=state.Buttons;var d=state.DPad;
        if(state.ThumbSticks.Left.LengthSquared()>.01f||state.ThumbSticks.Right.LengthSquared()>.01f||
            state.Triggers.Left>0||state.Triggers.Right>0||b.A==ButtonState.Pressed||b.B==ButtonState.Pressed||
            b.X==ButtonState.Pressed||b.Y==ButtonState.Pressed||b.Start==ButtonState.Pressed||b.Back==ButtonState.Pressed||
            b.LeftShoulder==ButtonState.Pressed||b.RightShoulder==ButtonState.Pressed||
            d.Up==ButtonState.Pressed||d.Down==ButtonState.Pressed||d.Left==ButtonState.Pressed||d.Right==ButtonState.Pressed)
        {
            // The hosted sample has already arbitrated held vs. fresh input.
            Game1.options.gamepadControls=true;
        }
#if !MACOS_PC_CORE
        else if (HostedInputDevices.Active) PcCompanion.MaintainKeyboardMode();
#endif
    }
#if !MACOS_PC_CORE
    // This is the mouse state actually accepted by the game, including any
    // SMAPI filtering or delay. A keyboard/action-button press must not aim.
    public static bool HardwareAction(MouseState __1, ref bool __result)
    {
        if (!HostedInputDevices.MouseOwnsWorld || !WorldInput || Game1.activeClickableMenu!=null ||
            Game1.dialogueUp || Game1.dialogueTyping || !MobileCamera.AlignMousePress(__1))
            return true;

        Game1.wasMouseVisibleThisFrame=true;
        var player=Game1.player;
        if (player.CurrentTool is not MeleeWeapon sword ||
            sword.type.Value is not (MeleeWeapon.defenseSword or MeleeWeapon.stabbingSword) || sword.isScythe())
            return true;

        // The desktop action handler tries nearby tiles before the sword.
        // Consume only an accepted right-click edge, even during cooldown.
        // The game's own special owns the cooldown, animation and net event.
        __result=false;
        if (player.CanMove && !player.canOnlyWalk && !player.onBridge.Value && !player.UsingTool &&
            !player.isEating && !Game1.freezeControls && Game1.locationRequest==null)
            sword.animateSpecialMove(player);
        return false;
    }
#endif
    private static T? ReadField<T>(object owner,string name) => LaunchSettings.Read<T>(owner,name,false);
}
#endif
