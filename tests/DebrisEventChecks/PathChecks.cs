#if CHECK_DEBRIS_PATHS
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StarDuo.ModRuntime;
using SObject = StardewValley.Object;

internal static class PathChecks
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Expect(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
    internal static void Run()
    {
        Game1.game1 = (Game1)RuntimeHelpers.GetUninitializedObject(typeof(Game1));
        Game1.otherFarmers ??= new();
        // Detached network objects need no content manager, renderer, saves or game loop.
        var farmer = (Farmer)RuntimeHelpers.GetUninitializedObject(typeof(Farmer));
        void Bind(Type t,string name,object? value=null)
        {
            var field = t.GetField(name,Any)!;
            field.SetValue(farmer,value ?? Activator.CreateInstance(field.FieldType));
        }
        Bind(typeof(Character),"currentLocationRef");
        Bind(typeof(Character),"position",new Chunk().position);
        Bind(typeof(Farmer),"netItems",new Netcode.NetRef<StardewValley.Inventories.Inventory>(new()));
        Bind(typeof(Farmer),"maxItems",new Netcode.NetInt(36));
        Bind(typeof(Farmer),"uniqueMultiplayerID",new Netcode.NetLong(42));
        var buffs = new StardewValley.Buffs.BuffManager();
        typeof(StardewValley.Buffs.BuffManager).GetField("Dirty",Any)!.SetValue(buffs,false);
        Bind(typeof(Farmer),"buffs",buffs);
        Bind(typeof(Farmer),"BaseMagneticRadius",96);
        Bind(typeof(Farmer),"netMount");
        typeof(Game1).GetField("_player",Any)!.SetValue(null,farmer);
        DebrisCapacity.Recording = true;
        DebrisCapacity.Reject = DebrisInventory.Reject;
        DebrisCapacity.SingleFarmer = DebrisInventory.SingleFarmer;
        DebrisCapacity.RestingTile = DebrisBounds.TryGetRestingTile;
        DebrisCapacity.ChunkBounds = DebrisBounds.Check;
        CompareLocation(new Desert(),farmer);
        // Populate the base location only. Floor generation requires a complete graphical game.
        var mine = (MineShaft)RuntimeHelpers.GetUninitializedObject(typeof(MineShaft));
        var detached = new Desert();
        foreach (string name in new[]{"debris","isStructure","name","uniqueName"})
        {
            var field = typeof(GameLocation).GetField(name,Any)!;
            field.SetValue(mine,field.GetValue(detached));
        }
        var farmers = typeof(GameLocation).GetField("farmers",Any)!;
        farmers.SetValue(mine,Activator.CreateInstance(farmers.FieldType,Any,null,new object[]{mine},null));
        CompareLocation(mine,farmer);
        CompareCapacity(farmer);
    }

    private static void CompareCapacity(Farmer farmer)
    {
        Game1.hudMessages ??= new();
        Game1.hudMessages.Add((HUDMessage)RuntimeHelpers.GetUninitializedObject(typeof(HUDMessage)));
        static SObject Item(string id,int stack)
        {
            var item = new SObject();
            item.itemId.Value = id;
            item.Stack = stack;
            return item;
        }
        var bag = farmer.Items;
        for (int i=0;i<36;i++) bag.Add(Item("390",999));
        var offered = Item("390",1);
        void Compare(SObject offer,bool expected)
        {
            // Null delegate follows the complete stock predicate, including its early exceptions.
            DebrisCapacity.Reject = null;
            bool reference;
            try { reference = farmer.couldInventoryAcceptThisItem(offer); }
            finally { DebrisCapacity.Reject = DebrisInventory.Reject; }
            bool actual = farmer.couldInventoryAcceptThisItem(offer);
            Expect(actual == reference && actual == expected,"native capacity and indexed result");
        }
        Expect(DebrisCapacity.KnownFull(farmer,"(O)390",offered,1) !=
            (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(',').Contains("capacity"),"capacity isolation");
        Compare(offered,false);
        Compare(Item("73",1),true);
        Compare(Item("930",1),true);
        Expect(DebrisInventory.Reject(farmer,"(O)390",offered,1),"full inventory");
        bag[0].Stack--;
        Compare(offered,true);
        offered.Quality = 2;
        Compare(offered,false);
        offered.Quality = 0;
        Expect(!DebrisInventory.Reject(farmer,"(O)390",offered,1),"live stack capacity");
        bag[0].Stack++;
        Expect(DebrisInventory.Reject(farmer,"(O)390",offered,1),"refilled");
        Compare(offered,false);
        bag[1]=null;
        Compare(offered,true);
        Expect(!DebrisInventory.Reject(farmer,"(O)390",offered,1),"empty slot");
        Console.WriteLine("PASS live capacity without advancing time");
    }

    private static void CompareLocation(GameLocation map,Farmer farmer)
    {
        map.map = new xTile.Map();
        map.map.AddLayer(new xTile.Layers.Layer("Back",map.map,new xTile.Dimensions.Size(12,9),new xTile.Dimensions.Size(64,64)));
        typeof(Game1).GetField("instanceGameLocation",Any)!.SetValue(Game1.game1,map);
        farmer.currentLocation = map;
        var drop = new Debris();
        var c = new Chunk();
        c.position.Field.Set(new Vector2(9,10));
        drop.debrisType.Value = Debris.DebrisType.OBJECT;
        drop.Chunks.Add(c);
        for (int i=0;i<64;i++) map.debris.Add(new Debris());
        if (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") is { Length: >0 } text)
        {
            var disabled = text.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase);
            c.bounces = 3;
            Expect((DebrisCapacity.GetSingleFarmer(drop,map) == null) == disabled.Contains("collector"),"collector isolation");
            Expect((DebrisCapacity.CheckChunkBounds(c,map) == -1) == disabled.Contains("bounds"),"bounds isolation");
            Expect(DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _) != disabled.Contains("resting"),"resting isolation");
            Expect(ManagedDetours.PositionReadUnmodified != disabled.Contains("position"),"coordinate isolation");
            Console.WriteLine("PASS "+map.GetType().Name+" diagnostic "+text);
            return;
        }
        var finder = typeof(Debris).GetMethod("findBestPlayer",Any)!;
        var range = typeof(Debris).GetMethod("playerInRange",Any)!;
        foreach (var p in new[]{new Vector2(32,32),new Vector2(800,240)})
        {
            c.position.Field.Set(p);
            object? native = finder.Invoke(drop,new object[]{map});
            object? single = DebrisCapacity.GetSingleFarmer(drop,map);
            Expect(ReferenceEquals(single,farmer),"single candidate");
            bool eligible = (bool)range.Invoke(drop,new object[]{p,farmer})!;
            object? chosen = eligible && (farmer.Position-p).LengthSquared()<float.MaxValue ? single : null;
            Expect(ReferenceEquals(native,chosen),"native range");
            Expect(eligible==(p.X==32),"both accepted and rejected radius");
            Expect(ReferenceEquals(farmer.currentLocation,map) && !drop.player.defined.Value,"unowned and local");
        }
        foreach (float x in new[]{-129f,-128f,-127.5f,0f,31.999f,32f,95.99f,96f,831f,832f,833f})
        foreach (float y in new[]{-65f,-64f,0f,31.999f,32f,639f,640f,641f})
        {
            c.position.Field.Set(new Vector2(x,y));
            int native = c.position.Get().X < -128 || c.position.Get().Y < -64 ||
                c.position.Get().X >= map.map.DisplayWidth+64 || c.position.Get().Y >= map.map.DisplayHeight+64 ? 1 : 0;
            Expect(DebrisCapacity.CheckChunkBounds(c,map)==native,"stock bounds");
            foreach(int bounce in new[]{2,3,4})
            {
                c.bounces = bounce;
                bool hit=DebrisCapacity.TryGetRestingTile(drop,c,map,out int tx,out int ty);
                Expect(hit==(bounce>2 && x>0 && y>0),"resting guard");
                if (hit) Expect(tx==(int)((c.position.Get().X+32f)/64f) && ty==(int)((c.position.Get().Y+32f)/64f),"collision tile");
            }
        }
        // A real interpolation target straddles both a collision tile and the right edge.
        var net = c.position.Field;
        var root = new Netcode.NetRoot<Chunk>(c);
        if (net.Root == null)
            typeof(Netcode.AbstractNetSerializable).GetProperty("Root")!.SetValue(net,root);
        net.InterpolationWait=true;
        net.Set(new Vector2(831,31));
        typeof(Netcode.NetVector2).BaseType!.GetMethod("setInterpolationTarget",Any)!
            .Invoke(net,new object[]{new Vector2(833,33)});
        var observed = c.position.Get();
        Expect(observed != net.TargetValue && net.TargetValue == new Vector2(833,33),"interpolation was actually started");
        Expect(DebrisCapacity.CheckChunkBounds(c,map)==0,"use visible position for bounds");
        Expect(DebrisCapacity.TryGetRestingTile(drop,c,map,out int ix,out int iy) && ix==13 && iy==0,"visible tile");
        var target = net.TargetValue;
        c.position.X += 0f;
        c.position.Y += 0f;
        Expect(c.position.Get()==observed && net.TargetValue==target,"stock zero stores must preserve interpolation");
        c.position.Paused = true;
        Expect(!DebrisBounds.CanReusePosition(c) && DebrisCapacity.CheckChunkBounds(c,map)==-1 &&
            !DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _) &&
            DebrisCapacity.GetSingleFarmer(drop,map)==null,"paused getter");
        c.position.Paused = false;
        c.xVelocity.Value=.01f;
        Expect(!DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _),"moving");
        c.xVelocity.Value=0;
        drop.Chunks.Add(new Chunk());
        Expect(DebrisCapacity.GetSingleFarmer(drop,map)==null,"multiple chunks");
        drop.floppingFish.Value=true;
        Expect(!DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _),"special fish");
        drop.floppingFish.Value=false;
        var guard = typeof(ManagedDetours).GetField("DebrisMotionPatched",Any)!;
        var old = guard.GetValue(null);
        try
        {
            guard.SetValue(null,true);
            Expect(!DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _),"Mod motion guard");
        }
        finally { guard.SetValue(null,old); }
        Console.WriteLine("PASS "+map.GetType().Name+" collector, 88 bounds and 264 bounce cases");
    }
}
#endif
