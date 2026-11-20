#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using Foundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using SObject=StardewValley.Object;

/// <summary>Mobile intents driven through the PC game's collision, input and tool APIs.</summary>
internal sealed class MobileWorld
{
    internal enum Intent { Walk, Check, Talk, Chest, Exit, Approach, Seed, Gather, CollectDrop, Axe, Pick, Hoe, Water, Weed, Grass, Weapon }
    private sealed record Target(Point Tile,Intent Action=Intent.Walk,NPC? Actor=null,object? Subject=null,Item? Seed=null,bool Quiet=false,Vector2? GroundPoint=null,bool FromApproach=false);
    private static MobileWorld? current;
    private readonly List<Point> route=[];
    private readonly List<Vector2> steering=[];
    private int steeringNode=-1,steeringLeg;
    private Vector2 steeringGoal;
    private Target? target,swing;
    private GameLocation? location,swingLocation,markerLocation;
    private Tool? swingTool;
    private int next,ticks,lastPlan,markerState;
    private bool held,dragging,replanned,pending;
    private ulong pendingPoint;
    private bool pendingQuiet,pendingHeld;
    private Vector2 progressPosition;
    private double stalled,markerUntil,clock;
    private Point markerTile;
    private bool groundMarker;
    private float zoomStart,zoomVisual,zoomTarget;
    private bool zooming,zoomSettling,settingsApplied;
    private static readonly bool PinchTest=Environment.GetEnvironmentVariable("STARDUO_PINCH_UI_TEST")=="1";
    private bool testGesture,testWalkingAtStart,testGoalRetained;
    private Point? testGoal;
    private Vector2 testPrevious;
    private int testFrames,testMovingFrames,testStoppedFrames,testStoppedRun,testMaxStoppedRun,testBeginTick,testEndTick,testLastSampleTick;
    private float testDistance,testStartZoom,testEndZoom;
    private int swings,selections;
    private double planMilliseconds;
    private readonly Queue<string> recentInputs=new();
    private void Trace(string value){recentInputs.Enqueue(ticks+":"+value);while(recentInputs.Count>8)recentInputs.Dequeue();}
    public bool AutoCombat {get;private set;}=NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.PcAutoCombat");
    public bool Walking=>target!=null&&next<route.Count;
    public static bool Ready=>Game1.gameMode==3&&Game1.player!=null&&Game1.currentLocation?.Map!=null;
    public static bool WorldInput=>Ready&&CompanionMenus.AllowsWorld&&!Game1.eventUp&&Game1.currentMinigame==null&&!Game1.fadeToBlack;
    public MobileWorld(){current=this;}
    public int PointerMode=>Ready&&Game1.activeClickableMenu is DialogueBox dialogue &&
        !(ReadField<Response[]>(dialogue,"responses") is {Length:>0})?2:WorldInput?1:0;
    public object Diagnostic=>new {walking=Walking,action=target?.Action.ToString(),tile=target?.Tile.ToString(),
        routeNodes=route.Count,routeIndex=next,marker=markerState,quiet=target?.Quiet??false,
        tool=Ready?Game1.player.CurrentTool?.GetType().Name:null,swings,selections,planMilliseconds,
        position=Ready?Game1.player.Position.ToString():null,usingTool=Ready&&Game1.player.UsingTool,
        canMove=Ready&&Game1.player.CanMove,recentInputs=recentInputs.ToArray(),
        autoCombat=AutoCombat,zoom=Ready?Game1.options.zoomLevel:0,zoomTarget,
        pinch=PinchTest?PinchDiagnostic:null};
    private object PinchDiagnostic=>new {active=testGesture,walkingAtStart=testWalkingAtStart,
        goalRetained=testGoalRetained,goal=testGoal?.ToString(),frames=testFrames,movingFrames=testMovingFrames,
        stoppedFrames=testStoppedFrames,maxStoppedRun=testMaxStoppedRun,distance=testDistance,
        beginTick=testBeginTick,endTick=testEndTick,startZoom=testStartZoom,endZoom=testEndZoom};
    public void Publish(Action<string,object?> put)
    {
        put("touch.mode",PointerMode);put("combat.enabled",AutoCombat?1:0);
        put("walk.active",Walking?1:0);put("walk.action",target?.Action.ToString()??"");
        put("walk.marker",markerState);put("camera.zoom",Ready?Game1.options.zoomLevel:1);
        if(PinchTest&&Ready)
        {
            put("touch.test.fixtureReady",Environment.GetEnvironmentVariable("STARDUO_PINCH_FIXTURE_READY")=="1");
            put("touch.test.tick",ticks);put("touch.test.x",Game1.player.Position.X);put("touch.test.y",Game1.player.Position.Y);
            put("touch.test.zoom",Game1.options.zoomLevel);put("touch.test.width",Game1.viewport.Width);
            put("touch.test.height",Game1.viewport.Height);put("touch.test.viewportX",Game1.viewport.X);put("touch.test.viewportY",Game1.viewport.Y);
            put("touch.test.walking",Walking);put("touch.test.goal",target?.Tile.ToString()??"");
            put("touch.test.pinch",PinchDiagnostic);
        }
    }
    public bool Handle(string name,long argument)
    {
        if(name.StartsWith("world.")||name.StartsWith("camera."))Trace(name+":"+argument);
        if(name=="stardew_auto_combat")
        {AutoCombat=argument!=0;NSUserDefaults.StandardUserDefaults.SetBool(AutoCombat,"StarDuo.PcAutoCombat");return true;}
        if(name.StartsWith("camera."))
        {
            if(name=="camera.cancel")
            {
                zooming=zoomSettling=false;
                if(Ready){zoomTarget=zoomVisual=Game1.options.desiredBaseZoomLevel;NSUserDefaults.StandardUserDefaults.SetDouble(zoomVisual,"StarDuo.PcZoom");}
                FinishPinchTest();return true;
            }
            if(name=="camera.begin")
            {
                if(!WorldInput)return true;
                // Discard only the unfinished one-finger gesture. The route and
                // hosted movement remain live throughout the camera gesture.
                pending=held=dragging=false;zooming=true;zoomSettling=true;
                zoomStart=zoomVisual=zoomTarget=Game1.options.desiredBaseZoomLevel;
                if(PinchTest)
                {
                    testGesture=true;testWalkingAtStart=Walking;testGoal=target?.Tile;testGoalRetained=true;
                    testPrevious=Game1.player.Position;testFrames=testMovingFrames=testStoppedFrames=testStoppedRun=testMaxStoppedRun=0;
                    testDistance=0;testBeginTick=testLastSampleTick=ticks;testEndTick=0;testStartZoom=testEndZoom=Game1.options.zoomLevel;
                }
            }
            else if(name is "camera.change" or "camera.end")
            {if(zooming&&Ready)zoomTarget=Math.Clamp(zoomStart*argument/1000000f,.75f,1.65f);if(name=="camera.end"){zooming=false;FinishPinchTest();}}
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
            if(!WorldInput)return true;
            var manual=GamePad.GetHostedManualState();
            if(manual.ThumbSticks.Left.LengthSquared()>.01f)return true;
            pending=true;pendingPoint=(ulong)argument;pendingQuiet=name=="world.drag";pendingHeld=name=="world.hold";
            dragging=pendingQuiet;held=pendingHeld;
            if(pendingQuiet)markerState=0;
            return true;
        }
        return false;
    }
    public void Cancel()
    {pending=held=dragging=false;target=null;route.Clear();steeringNode=-1;next=0;stalled=0;GamePad.SetHostedAssistance(Vector2.Zero);}
    private void FinishPinchTest()
    {
        if(!PinchTest||!testGesture)return;
        SamplePinchTest();testGesture=false;testEndTick=ticks;testEndZoom=Ready?Game1.options.zoomLevel:0;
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
    public void Update(GameTime time)
    {
        ticks++;double dt=Math.Clamp(time.ElapsedGameTime.TotalSeconds,0,.1);clock+=dt;
        SamplePinchTest();
        if(!Ready){Cancel();markerState=0;settingsApplied=false;return;}
        if(markerState!=0)
        {
            if(Game1.currentLocation!=markerLocation||Game1.fadeToBlack||Game1.eventUp)markerState=0;
            else if(target is {Quiet:false} && target.Tile==markerTile)
                markerUntil=Math.Max(markerUntil,clock+.35);
            else if(clock>=markerUntil)markerState=0;
        }
        if(!settingsApplied)
        {
            float saved=(float)NSUserDefaults.StandardUserDefaults.DoubleForKey("StarDuo.PcZoom");
            if(saved>=.75f&&saved<=1.65f)Game1.options.desiredBaseZoomLevel=saved;
            settingsApplied=true;
        }
        if(zoomSettling)
        {
            zoomVisual+=(zoomTarget-zoomVisual)*(float)(1-Math.Exp(-dt/.028));
            if(!zooming&&Math.Abs(zoomTarget-zoomVisual)<.001f){zoomVisual=zoomTarget;zoomSettling=false;}
            Game1.options.desiredBaseZoomLevel=zoomVisual;
            if(!zoomSettling)NSUserDefaults.StandardUserDefaults.SetDouble(zoomVisual,"StarDuo.PcZoom");
        }
        if(swing!=null&&(!Game1.player.UsingTool||Game1.currentLocation!=swingLocation||Game1.player.CurrentTool!=swingTool))
        {swing=null;swingTool=null;}
        if(location!=null&&location!=Game1.currentLocation){Cancel();markerState=0;location=null;}
        var input=GamePad.GetHostedManualState();
        bool manual=input.ThumbSticks.Left.LengthSquared()>.01f||input.DPad.Up==ButtonState.Pressed||
            input.DPad.Down==ButtonState.Pressed||input.DPad.Left==ButtonState.Pressed||input.DPad.Right==ButtonState.Pressed;
        if(manual)Cancel();
        if(!WorldInput){GamePad.SetHostedAssistance(Vector2.Zero);return;}
        if(pending&&(!pendingQuiet||!dragging||ticks-lastPlan>=2))
        {
            var point=new Vector2(Game1.viewport.X+(pendingPoint>>32)/65535f*Game1.viewport.Width,
                Game1.viewport.Y+(pendingPoint&0xffff)/65535f*Game1.viewport.Height);
            var request=Classify(point,pendingQuiet);
            if(pendingHeld&&request.Action==Intent.Walk)request=request with{Quiet=true};
            pending=false;lastPlan=ticks;
            if(target==null||request.Tile!=target.Tile||request.Action!=target.Action||request.Subject!=target.Subject||request.Seed!=target.Seed||request.Quiet!=target.Quiet)
                Request(request);
            else if(request.GroundPoint is Vector2 aim){
                if(target.GroundPoint is not Vector2 old||Vector2.DistanceSquared(old,aim)>16)
                    target=target with{GroundPoint=aim};
                if(!request.Quiet)Mark(target,true);
            }else Mark(target,true);
        }
        if(target?.Action==Intent.CollectDrop&&target.Subject is Chunk moving){
            if(!Valid(target)){Cancel();return;}
            var landing=DropTile(moving);
            if(landing!=target.Tile)Request(target with{Tile=landing});
        }
        if(Game1.player.CanMove&&!Game1.player.UsingTool)
        {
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
            if(AutoCombat && (target==null||target.Action==Intent.Walk) &&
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
    private static Target Classify(Vector2 point,bool quiet)
    {
        var tile=new Point((int)Math.Floor(point.X/64),(int)Math.Floor(point.Y/64));
        if(quiet)return new(tile,Quiet:true,GroundPoint:point);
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
            var body=npc.GetBoundingBox();body.Y-=64;body.Height+=64;
            if(body.Contains(point))return new(npc.TilePoint,npc is Monster?Intent.Weapon:Intent.Talk,npc,npc);
        }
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
        }
        var action=TileAction(tile);
        if(action!=null)return new(tile,Intent.Check);
        var dirt=Game1.currentLocation.GetHoeDirtAtTile(Vector(tile));
        if(dirt?.readyForHarvest()==true&&dirt.crop?.GetHarvestMethod()==StardewValley.GameData.Crops.HarvestMethod.Grab)
            return new(tile,Intent.Gather,Subject:dirt);
        if(Game1.player.ActiveObject is SObject seed&&seed.Category==-74&&dirt!=null)
            return new(tile,Intent.Seed,Subject:dirt,Seed:seed);
        if(dirt?.state.Value==0)return new(tile,Intent.Water,Subject:dirt);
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
    private void Request(Target value)
    {
        bool unavailable=(value.Action==Intent.Seed&&(!(value.Seed is SObject seed)||
            Game1.currentLocation.GetHoeDirtAtTile(Vector(value.Tile))?.canPlantThisSeedHere(seed.ItemId)!=true))||
            (NeedsTool(value.Action)&&FindTool(value.Action)<0)||(value.Action!=Intent.Walk&&!Valid(value));
        if(unavailable)value=new(value.Tile,Intent.Approach,Quiet:value.Quiet);
        var plan=Plan(value);
        if(plan==null&&value.Action!=Intent.Approach)
        {
            value=new(value.Tile,Intent.Approach,Quiet:value.Quiet);
            plan=Plan(value);
        }
        if(plan==null){Cancel();Mark(value,false);return;}
        if(value.Action==Intent.Walk&&(plan.Count==0?Game1.player.TilePoint:plan[^1])!=value.Tile)
            value=new(value.Tile,Intent.Approach,Quiet:value.Quiet);
        Mark(value,true);
        if(plan.Count==0&&value.Action is Intent.Walk or Intent.Approach){Cancel();FinishGroundRoute(value);return;}
        StartRoute(value,plan);
    }
    private void StartRoute(Target value,List<Point> plan)
    {
        target=value;location=Game1.currentLocation;route.Clear();route.AddRange(plan);next=0;steeringNode=-1;replanned=false;
        progressPosition=Game1.player.Position;stalled=0;
    }
    private void FinishGroundRoute(Target arrived)
    {
        target=null;
        if(arrived.Action!=Intent.Approach || arrived.Quiet || !WorldInput)return;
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
    private List<Point>? Plan(Target value)
    {
        var started=Stopwatch.GetTimestamp();var start=Game1.player.TilePoint;
        var goals=new HashSet<Point>();var pass=new Dictionary<Point,bool>();
        var feet=Game1.player.getStandingPosition();
        var body=Game1.player.GetBoundingBox();
        bool Clear(Point p)
        {
            if(p==start)return true;
            if(pass.TryGetValue(p,out bool cached))return cached;
            bool valid=MapTile(p)&&CanStandAt(Center(p),feet,body);
            pass[p]=valid;return valid;
        }
        if(value.GroundPoint is Vector2 direct&&MapTile(value.Tile)&&CanTravel(feet,direct))
            return [value.Tile];
        bool approachGround=value.Action is Intent.Walk or Intent.CollectDrop;
        if(approachGround)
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
            foreach(var d in Directions){var tile=value.Tile+d;if(Clear(tile))goals.Add(tile);}
            if(Distance(start,value.Tile)<=1)goals.Add(start);
        }
        bool fallbackAllowed=approachGround||value.Action==Intent.Approach;
        if(goals.Count==0&&!fallbackAllowed)return null;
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
                cost[near]=nextCost;parent[near]=tile;
                int heuristic=Estimate(near);open.Enqueue(near,(nextCost+heuristic,heuristic));
            }
        }
        planMilliseconds=Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds,2);
        end??=fallback;
        if(end==null)return null;
        var result=new List<Point>();var cursor=end.Value;
        while(cursor!=start){result.Add(cursor);cursor=parent[cursor];}
        result.Reverse();
        // Actions finish on an adjacent tile. Warps require one final step
        // onto the trigger, including when recovering a stalled route.
        if(value.Action==Intent.Exit&&end!=value.Tile)result.Add(value.Tile);
        return result;
    }
    private static readonly Point[] Directions=[new(0,-1),new(1,0),new(0,1),new(-1,0)];
    private static readonly Point[] TravelDirections=[..Directions,new(1,-1),new(1,1),new(-1,1),new(-1,-1)];
    private static bool CanStandAt(Vector2 point,Vector2 feet,Rectangle body)
    {
        body.Offset((int)Math.Round(point.X-feet.X),(int)Math.Round(point.Y-feet.Y));
        return !Game1.currentLocation.isCollidingPosition(body,Game1.viewport,true,0,false,Game1.player,true,false,false,true);
    }
    private static bool CanTravel(Vector2 from,Vector2 to)
    {
        var body=Game1.player.GetBoundingBox();var feet=Game1.player.getStandingPosition();
        int steps=(int)Math.Ceiling(Vector2.Distance(from,to)/12);
        for(int i=1;i<=steps;i++){
            if(!CanStandAt(Vector2.Lerp(from,to,(float)i/steps),feet,body))return false;
        }
        return true;
    }
    private bool SetSteeringCourse(Vector2 from,Vector2 to)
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
            if(!CanTravel(from,first)||!CanTravel(first,second)||!CanTravel(second,to))return false;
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
        if(target==null)return;
        var position=Game1.player.getStandingPosition();
        Vector2 Waypoint(int index){
            var center=Center(route[index]);
            if(index==route.Count-1&&route[index]==target.Tile&&target.GroundPoint is Vector2 point&&
                (CanTravel(center,point)||CanTravel(position,point)))return point;
            return center;
        }
        float tolerance=Math.Max(6,Game1.player.getMovementSpeed()+1);
        var delta=Vector2.Zero;
        while(next<route.Count)
        {
            var aim=steeringNode==next&&route[next]==target.Tile&&target.GroundPoint is Vector2 exact
                &&Vector2.DistanceSquared(steeringGoal,exact)<1?steeringGoal:Waypoint(next);
            if(steeringNode!=next||Vector2.DistanceSquared(steeringGoal,aim)>4){
                int last=target.Action==Intent.Exit?route.Count-2:route.Count-1;
                bool fitted=false;
                for(int i=Math.Min(next+5,last);i>=next;i--){
                    var candidate=Waypoint(i);
                    if(!SetSteeringCourse(position,candidate))continue;
                    next=i;aim=candidate;fitted=true;break;
                }
                if(!fitted){steering.Clear();steering.Add(aim);}
                steeringNode=next;steeringLeg=0;steeringGoal=aim;
            }
            while(steeringLeg<steering.Count&&Vector2.Distance(position,steering[steeringLeg])<=tolerance)steeringLeg++;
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
        if(Math.Abs(delta.X)<=tolerance*.65f)delta.X=0;
        if(Math.Abs(delta.Y)<=tolerance*.65f)delta.Y=0;
        if(delta.LengthSquared()>0)delta.Normalize();
        GamePad.SetHostedAssistance(new Vector2(delta.X,-delta.Y));
        if(Vector2.DistanceSquared(Game1.player.Position,progressPosition)>4){progressPosition=Game1.player.Position;stalled=0;}
        else stalled+=dt;
        if(stalled>.8)
        {
            var retry=!replanned?Plan(target):null;replanned=true;stalled=0;
            if(retry!=null){route.Clear();route.AddRange(retry);next=0;steeringNode=-1;}
            else if(target.Action!=Intent.Approach&&!target.FromApproach){Request(new(target.Tile,Intent.Approach,Quiet:target.Quiet));}
            else{var failed=target;Cancel();Mark(failed,false);}
        }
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
        if(value.Action==Intent.Seed&&!ReferenceEquals(value.Seed,Game1.player.ActiveObject)){held=false;Mark(value,false);return true;}
        var tile=value.Actor?.TilePoint??value.Tile;
        if(Distance(Game1.player.TilePoint,tile)>1)
        {
            if(value.Actor!=null&&!replanned){Request(value with{Tile=tile});replanned=true;return false;}
            held=false;Mark(value,false);return true;
        }
        if(value.Subject is Tree {falling.Value:true})return false;
        var farmer=Game1.player;var from=farmer.TilePoint;
        if(tile!=from)farmer.faceDirection(tile.X>from.X?1:tile.X<from.X?3:tile.Y>from.Y?2:0);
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
            if(farmer.CurrentToolIndex!=slot){farmer.CurrentToolIndex=slot;selections++;}
            swing=value with{Tile=tile};swingLocation=Game1.currentLocation;swingTool=farmer.CurrentTool;
            farmer.lastClick=Center(tile);farmer.BeginUsingTool();
            if(farmer.canReleaseTool)farmer.EndUsingTool();swings++;
            return true;
        }
        if(value.Action==Intent.Seed&&value.Seed is SObject seed)
            return Utility.tryToPlaceItem(Game1.currentLocation,seed,tile.X*64+32,tile.Y*64+32);
        if(value.Actor!=null)return value.Actor.checkAction(farmer,Game1.currentLocation);
        if(value.Subject is Chest chest)
        {
            var mutex=chest.GetMutex();if(mutex.IsLocked()){Mark(value,false);return true;}
            var open=typeof(Chest).GetMethod("<checkForAction>b__60_0",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            var callback=(Action)open.CreateDelegate(typeof(Action),chest);
            mutex.RequestLock(callback);return true;
        }
        if(value.Action==Intent.Check)return Game1.currentLocation.checkAction(new xTile.Dimensions.Location(tile.X,tile.Y),Game1.viewport,farmer);
        return true;
    }
    private void Fight()
    {
        if(!WorldInput||held||Game1.player.UsingTool||!Game1.player.CanMove)return;
        var position=Game1.player.getStandingPosition();Monster? nearest=null;float distance=112*112;
        foreach(var npc in Game1.currentLocation.characters)
            if(npc is Monster {Health:>0} monster)
            {float d=Vector2.DistanceSquared(position,monster.getStandingPosition());if(d<distance){nearest=monster;distance=d;}}
        if(nearest==null||FindTool(Intent.Weapon)<0)return;
        var walk=target;Perform(new(nearest.TilePoint,Intent.Weapon,nearest,nearest));target=walk;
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
        if(__instance==Game1.game1)current?.DrawMarker(Game1.spriteBatch);
    }
    private void DrawMarker(SpriteBatch batch)
    {
        if(!WorldInput||markerState==0||dragging||Game1.fadeToBlackAlpha>0||markerLocation!=Game1.currentLocation)return;
        var p=Game1.GlobalToLocal(Game1.viewport,Vector(markerTile)*64);
        int x=(int)MathF.Round(p.X),y=(int)MathF.Round(p.Y);
        Color outline=markerState>0?new(51,78,42):new(106,55,44);
        Color accent=markerState>0?new(166,213,106):new(240,151,114);
        float fade=(float)Math.Clamp((markerUntil-clock)/.25,0,1);
        batch.Begin(samplerState:SamplerState.PointClamp,blendState:BlendState.AlphaBlend);
        void Rect(int dx,int dy,int w,int h,Color color)=>batch.Draw(Game1.staminaRect,new Rectangle(x+dx,y+dy,w,h),color*fade);
        // Mirror each pixel around the tile centre so all four tips meet the same grid.
        int inset=groundMarker?13:4,arm=groundMarker?9:12;
        void Corner(bool right,bool bottom)
        {
            void Pixel(int px,int py,int w,int h,Color color)=>
                Rect(right?64-inset-px-w:inset+px,bottom?64-inset-py-h:inset+py,w,h,color);
            Pixel(2,0,arm,4,outline);Pixel(0,2,4,arm,outline);
            Pixel(3,1,arm-2,2,accent);Pixel(1,3,2,arm-2,accent);Pixel(2,2,2,2,accent);
        }
        if(!groundMarker)Rect(inset+2,inset+2,60-2*inset,60-2*inset,accent*.12f);
        Corner(false,false);Corner(true,false);Corner(false,true);Corner(true,true);
        if(groundMarker){Rect(30,29,4,6,outline);Rect(29,31,6,2,outline);Rect(31,30,2,3,accent);}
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
            Game1.options.gamepadControls=true;
    }
    private static T? ReadField<T>(object owner,string name)=>owner.GetType().GetField(name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic)?.GetValue(owner) is T value?value:default;
}
#endif
