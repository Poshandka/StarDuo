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
        PreviewChecks.Run();
        DebrisCapacity.Recording = true;
        DebrisCapacity.BindInventory(DebrisInventory.Reject, DebrisInventory.RejectFrom);
        DebrisCapacity.SingleFarmer = DebrisInventory.SingleFarmer;
        DebrisCapacity.SingleFarmerAt = DebrisInventory.SingleFarmerAt;
        DebrisCapacity.ReadCentre = DebrisBounds.TryCentre;
        DebrisCapacity.RestingTile = DebrisBounds.TryGetRestingTile;
        DebrisCapacity.ChunkBounds = DebrisBounds.Check;
        CheckGetterDispatch();
        CheckCentres();
        CheckDrawChunks();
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
        CheckBounce(mine,detached);
        CompareCapacity(farmer);
    }

    private static void CheckBounce(GameLocation map, GameLocation other)
    {
        var gate = new DebrisAudio();
        long start = System.Diagnostics.Stopwatch.Frequency;
        Expect(gate.Begin(map, 1, start), "first bounce");
        for (int i = 1; i <= 100; i++)
            Expect(!gate.Begin(map, 1, start + i), "same-step bounce cluster");
        Expect(gate.Begin(map, 2, start + 101), "next catch-up step");
        Expect(gate.Begin(other, 2, start + 102), "location switch");
        Expect(gate.Begin(other, 2, start + 102 + start / 80), "long step");
        Expect(gate.Begin(other, 2, start), "clock discontinuity");
        Expect(DebrisCapacity.PlayBounce(map), "no audio host");
        var originalMode = Game1.multiplayerMode;
        var sounds = Game1.sounds;
        var bank = Game1.soundBank;
        try
        {
            Game1.sounds = (StardewValley.Audio.SoundsHelper)RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.Audio.SoundsHelper));
            Game1.soundBank = (SoundBankWrapper)RuntimeHelpers.GetUninitializedObject(typeof(SoundBankWrapper));
            var unknown = (ISoundBank)RuntimeHelpers.GetUninitializedObject(typeof(DummySoundBank));
            Expect(!gate.KnownBank(null) && !gate.KnownBank(unknown) && gate.KnownBank(Game1.soundBank)
                && !gate.KnownBank(unknown), "unverified wrapper cannot inherit stock eligibility");
            if (Environment.GetEnvironmentVariable("STARDUO_TEST_SAAT_DLL") is { Length: > 0 } path)
            {
                var type = Assembly.LoadFrom(Path.GetFullPath(path)).GetType("SAAT.API.SAATSoundBankWrapper", true)!;
                var inner = type.GetField("sdvSoundBankWrapper", Any)!;
                ISoundBank Wrap(ISoundBank child)
                {
                    var wrapper = (ISoundBank)RuntimeHelpers.GetUninitializedObject(type);
                    inner.SetValue(wrapper, child);
                    return wrapper;
                }
                var wrapper = Wrap(Game1.soundBank);
                Expect(gate.KnownBank(wrapper) && gate.KnownBank(wrapper) && !gate.KnownBank(Wrap(wrapper))
                    && !gate.KnownBank(Wrap(unknown)) && gate.KnownBank(wrapper), "audited and nested SAAT banks");
                Game1.soundBank = wrapper;
                Console.WriteLine("PASS local SAAT wrapper " + type.Module.ModuleVersionId);
            }
            DebrisCapacity.BounceAllowed = new DebrisAudio().Allow;
            bool bypass = (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(',').Contains("bounce");
            Expect(DebrisCapacity.PlayBounce(map) && DebrisCapacity.PlayBounce(map) == bypass, "host bounce bypass");
            Expect(DebrisCapacity.PlayBounce(other), "not current location");
            Game1.multiplayerMode = 2;
            Expect(DebrisCapacity.PlayBounce(map), "local multiplayer host");
            Game1.multiplayerMode = 0;
            Game1.sounds = null!;
            Expect(DebrisCapacity.PlayBounce(map), "missing game sound path");
        }
        finally
        {
            DebrisCapacity.BounceAllowed = null;
            Game1.sounds = sounds;
            Game1.soundBank = bank;
            Game1.multiplayerMode = originalMode;
        }
        Console.WriteLine("PASS same-step bounce isolation, time, world, multiplayer and missing audio");
    }

    private static void CheckGetterDispatch()
    {
        // Cover all three folded shapes. Swap only the prepared slot so this test
        // does not permanently trip the session-wide unknown-Mod safety guards.
        var c = new Chunk();
        var drop = new Debris();
        var other = new Debris();
        c.position.Field.Set(new Vector2(19, 23));
        var item = new SObject();
        drop.item = item;
        void Check<T, R>(T instance, string name, R expected, R replacement, R next)
        {
            var getter = typeof(T).GetProperty(name, Any)!.GetMethod!;
            var info = getter.GetCustomAttribute<OriginalBodyAttribute>()!;
            var slot = typeof(T).GetField(info.SlotName, Any)!;
            var read = getter.CreateDelegate<Func<T,R>>();
            var original = ((MethodInfo)ManagedDetours.OriginalSource(getter)).CreateDelegate<Func<T,R>>();
            bool Is(R value, R want) => EqualityComparer<R>.Default.Equals(value, want);
            Expect(slot.GetValue(null)==null && Is(read(instance),expected),name+" initial dispatch");
            R result = replacement;
            Func<T,R> hook = _ => result;
            Func<T,R> second = _ => next;
            try
            {
                slot.SetValue(null,hook.Method.CreateDelegate(slot.FieldType,hook.Target));
                Expect(Is(read(instance),replacement) && Is(original(instance),expected),name+" replacement");
                slot.SetValue(null,second.Method.CreateDelegate(slot.FieldType,second.Target));
                Expect(Is(read(instance),next) && Is(original(instance),expected),name+" repatch");
            }
            finally { slot.SetValue(null,null); }
            Expect(Is(read(instance),expected),name+" unpatch");
        }
        Check(c.position,"X",19f,-17f,81f);
        Check(c.position,"Y",23f,42f,-4f);
        Check(drop,"Chunks",drop.Chunks,other.Chunks,new Debris().Chunks);
        Check<Debris,Item?>(drop,"item",item,null,new SObject());
        c.position.Field.Set(new Vector2(67, 71));
        drop.item = null;
        Expect(c.position.X==67 && c.position.Y==71 && drop.item==null,"live getter after removal");
        Console.WriteLine("PASS drop getters: original, replacement, repatch, removal, live mutation");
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
            var previous = DebrisCapacity.Reject;
            DebrisCapacity.Reject = null;
            bool reference;
            try { reference = farmer.couldInventoryAcceptThisItem(offer); }
            finally { DebrisCapacity.Reject = previous; }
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
        CompareRestrictedCapacity(farmer,Item);
    }

    private sealed class CustomObject : SObject { }

    private static void CompareRestrictedCapacity(Farmer farmer, Func<string,int,SObject> make)
    {
        if ((Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(',').Contains("capacity")) return;
        // Exercise the same prepared game slots without installing any Mods. Only
        // the offline fixture may supply a synthetic audited policy / stack limit.
        var max = typeof(SObject).GetMethod(nameof(Item.maximumStackSize),Any)!;
        var slot = typeof(SObject).GetField(max.GetCustomAttribute<OriginalBodyAttribute>()!.SlotName,Any)!;
        FieldInfo Flag(string name) => typeof(ManagedDetours).GetField(name,Any)!;
        FieldInfo[] fields = [slot,Flag("InventoryCapacityPatched"),Flag("capacityPolicy"),Flag("CapacityPatch"),Flag("CapacityBlocker")];
        var saved = fields.Select(field=>field.GetValue(null)).ToArray();
        var bag = farmer.Items;
        var items = bag.ToArray();
        var previous = DebrisCapacity.SingleFarmer;
        int limit=999, reads=0;
        Action? onRead=null;
        var inspected=new List<SObject>();
        int Max(SObject item) { reads++; inspected.Add(item); onRead?.Invoke(); return limit; }
        Func<SObject,int> maxFn=Max;
        var offer=make("390",1);
        bool Full() => DebrisCapacity.KnownFull(farmer,"(O)390",offer,0);
        void Compare(bool expected)
        {
            bool native;
            var reject=DebrisCapacity.Reject;
            try { DebrisCapacity.Reject=null; native=farmer.couldInventoryAcceptThisItem(offer); }
            finally { DebrisCapacity.Reject=reject; }
            bool actual=farmer.couldInventoryAcceptThisItem(offer);
            Expect(native==expected && actual==native,"restricted proof and native acceptance disagree");
        }
        try
        {
            Flag("InventoryCapacityPatched").SetValue(null,true);
            Flag("capacityPolicy").SetValue(null,1);
            slot.SetValue(null,maxFn.Method.CreateDelegate(slot.FieldType,maxFn.Target));
            DebrisCapacity.SingleFarmer=(_,_)=>farmer;
            Expect(DebrisCapacity.GetSingleFarmer(bag,bag)==null,"collector still blocked");
            for(int i=0;i<36;i++) bag[i]=make("386",999);
            reads=0;
            Expect(Full() && reads==0,"absent ID skips unrelated limits");
            Expect(DebrisCapacity.KnownFull(farmer,"(O)390",null,1),"absent canonical ID");
            Compare(false);
            bag[3]=make("390",999);
            reads=0;
            Expect(Full() && reads==1,"one matching stack reads its live limit once");
            Compare(false);
            bag[3].Stack--; Compare(true);
            bool scan=!(Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(',').Contains("scan");
            bool Probe(out int start) => DebrisCapacity.KnownFullFrom(farmer,"(O)390",offer,0,out start);
            Expect(!Probe(out int first) && first==(scan ? 3 : 0),"live candidate position");
            Expect(!DebrisCapacity.KnownFullFrom(farmer,"(O)390",null,1,out first) && first==(scan ? 3 : 0),"ID candidate position");
            inspected.Clear();
            bool accepted=farmer.couldInventoryAcceptThisItem(offer);
            int[] positions=inspected.Select(item=>bag.IndexOf(item)).ToArray();
            // canStackWith may itself query the limit. Verify exactly which
            // unrelated slots were read, without assuming the candidate's count.
            var earlier=positions.Where(index=>index>=0 && index<3).ToArray();
            Expect(accepted && positions.Count(index=>index==3)>=2 &&
                earlier.SequenceEqual(scan ? Array.Empty<int>() : new[]{0,1,2}),
                "check candidate without rewalking proven slots: "+string.Join(",",positions));
            var registered=DebrisCapacity.Reject;
            try
            {
                DebrisCapacity.Reject=null;
                Expect(!Probe(out first) && first==0,"no host falls back to first slot");
                DebrisCapacity.Reject=(_,_,_,_)=>false;
                Expect(!Probe(out first) && first==0,"alternate delegate cannot inherit start");
            }
            finally { DebrisCapacity.Reject=registered; }

            bag[2]=null;
            Expect(!Probe(out first) && first==0,"earlier empty slot wins");
            Compare(true); bag[2]=make("386",999);
            bag[1]=make("390",998);
            Expect(!Probe(out first) && first==0,"two target stacks use native order");
            Compare(true); bag[1]=make("386",999);
            bag[3].Stack=999;
            Expect(Probe(out first) && first==0,"no cursor after refilling");
            bag[3].Stack=998;
            onRead=()=>{onRead=null;Expect(!Probe(out int nested) && nested==0,"nested no cursor");bag[1]=null;};
            Expect(!Probe(out first) && first==0,"earlier slot freed during limit callback");
            bag[1]=make("386",999);
            onRead=()=>{onRead=null;bag[3].Stack=999;};
            Expect(!Probe(out first) && first==0,"live stack changed during limit callback");
            bag[3].Stack=998;
            onRead=()=>{onRead=null;Flag("capacityPolicy").SetValue(null,2);};
            Expect(!Probe(out first) && first==0,"late patch cancels scan");
            Flag("capacityPolicy").SetValue(null,1);
            onRead=()=>{onRead=null;throw new InvalidOperationException("test-stack-limit");};
            try { Probe(out first); throw new Exception("expected limit failure"); }
            catch(InvalidOperationException e) when(e.Message=="test-stack-limit") { }
            Expect(!Probe(out first) && first==(scan ? 3 : 0),"recovered after throwing callback");
            Compare(true);
            offer.Quality=2; Compare(false); offer.Quality=0;
            bag[3].Stack++; Compare(false);
            limit=1200; Compare(true); limit=999; Compare(false);
            bag[4]=make("390",999); Expect(!Full(),"duplicate candidates defer to game");
            bag[4].itemId.Value="380"; Expect(Full(),"same slot changed ID");
            bag[5]=null; Compare(true);
            bag[5]=new CustomObject(); Expect(!Full(),"custom inventory item");
            bag[5]=make("382",1);
            for (int i=0;i<48;i++)
            {
                string id = i%2==0 ? "390" : "380";
                int index = i%2==0 ? 3 : 4;
                bag[index].Stack=999;
                Expect(DebrisCapacity.KnownFull(farmer,"(O)"+id,null,1),"colliding slot full");
                bag[index].Stack=998;
                Expect(!DebrisCapacity.KnownFull(farmer,"(O)"+id,null,1),"colliding slot freed");
                bag[index].Stack=999;
            }
            Expect(!DebrisCapacity.KnownFull(farmer,"(O)386",offer,0),"mismatched offer");
            Expect(!DebrisCapacity.KnownFull(farmer,"(O)Unknown",null,1),"unverified ID");
            offer.IsRecipe=true; Compare(true); offer.IsRecipe=false;
            var hud=Game1.hudMessages[0];
            Game1.hudMessages.Clear();
            try { Expect(!Full(),"stock full-bag notice must still run"); }
            finally { Game1.hudMessages.Add(hud); }
            onRead=()=>{onRead=null;Expect(!Full(),"nested proof");bag[0]=null;};
            Expect(!Full(),"slot freed during a limit callback"); bag[0]=make("382",1);
            Expect(Full(),"recovered after reentry");
            // A replacement with opaque postfix metadata must disable the proof.
            var unknown=typeof(PathChecks).GetMethod(nameof(UnknownStackLimit),Any)!;
            ManagedDetours.InstallPatched(max,unknown,new {postfixes=new[]{unknown}});
            Expect(!Full(),"unknown chain restores stock checks");
            Expect(!Probe(out first) && first==0,"unknown chain cannot skip slots");
            Compare(true);
        }
        finally
        {
            for(int i=0;i<fields.Length;i++) fields[i].SetValue(null,saved[i]);
            DebrisCapacity.SingleFarmer=previous;
            for(int i=0;i<items.Length;i++) bag[i]=items[i];
        }
        Console.WriteLine("PASS restricted capacity, live limits, invalidation, HUD, unknown chain, native scan starts");
    }

    private static int UnknownStackLimit(SObject item) => 1200;

    private static bool Resting(Debris drop,Chunk c,GameLocation map,out int x,out int y) =>
        DebrisCapacity.TryGetRestingTile(drop,c,map,out x,out y,false,out _);

    private static void CheckClearTile(GameLocation map, bool disabled = false)
    {
        var layers = map.map;
        var size = new xTile.Dimensions.Size(64,64);
        var back = layers.GetLayer("Back");
        var buildings = new xTile.Layers.Layer("Buildings",layers,new xTile.Dimensions.Size(12,9),size);
        layers.AddLayer(buildings);
        var sheet = new xTile.Tiles.TileSheet("floor",layers,"floor",new xTile.Dimensions.Size(1,1),size);
        layers.AddTileSheet(sheet);
        var tile = new xTile.Tiles.StaticTile(back,sheet,xTile.Tiles.BlendMode.Alpha,0);
        var wall = new xTile.Tiles.StaticTile(buildings,sheet,xTile.Tiles.BlendMode.Alpha,0);
        back.Tiles[7,5]=tile;
        var guard=typeof(ManagedDetours).GetField("DebrisTilePatched",Any)!;
        var delta = new GameTime(TimeSpan.Zero, TimeSpan.Zero);
        var drop = new Debris();
        drop.debrisType.Value=Debris.DebrisType.OBJECT;
        drop.itemId.Value="(O)390";
        var c = new Chunk();
        c.position.Field.Set(new Vector2(448,320));
        c.bounces=3;
        c.hasPassedRestingLineOnce.Value = true;
        drop.Chunks.Add(c);
        var dirty=typeof(GameLocation).GetField("_mapPathDirty",Any)!;
        dirty.SetValue(map,false);
        var hits=typeof(DebrisCapacity).GetField("clearHits",Any)!;
        int Hits()=>(int)hits.GetValue(null)!;
        void Compare(string name, bool expected)
        {
            object Trial(bool enabled)
            {
                c.hitWall=false;
                c.rotationVelocity=1;
                c.rotation=2;
                guard.SetValue(null,!enabled);
                var before=Hits();
                var result=drop.updateChunks(delta,map);
                Expect(Hits()-before==(enabled && !disabled && expected?1:0),name+" gate");
                return (result,c.hitWall,c.rotation,c.rotationVelocity,c.hasPassedRestingLineOnce.Value,c.position.Get(),
                    BitConverter.SingleToInt32Bits(c.xVelocity.Value),BitConverter.SingleToInt32Bits(c.yVelocity.Value),drop.Chunks.Count);
            }
            Expect(Trial(false).Equals(Trial(true)),name+" stock result");
        }
        Compare("open floor",true);
        Expect(DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _,true,out bool dirtyOpen) && !dirtyOpen,"pending map reload");
        back.Tiles[7,5]=null;
        Compare("removed floor",false);
        back.Tiles[7,5]=tile;
        Compare("restored floor",true);
        buildings.Tiles[7,5]=wall;
        Expect(DebrisCapacity.TryGetRestingTile(drop,c,map,out _,out _,false,out bool open) && !open,"new wall");
        buildings.Tiles[7,5]=null;
        c.hasPassedRestingLineOnce.Value=false;
        Compare("resting line unchecked",false);
        c.hasPassedRestingLineOnce.Value=true;

        Console.WriteLine("PASS "+map.GetType().Name+" stepped static collision");
    }

    private static int presenceHookHits;
    private static bool NoLocalFarmer(object _) { presenceHookHits++; return false; }
    private static void NoFarmerChunks(GameLocation map, int hits)
    {
        if (map is not Desert) return;
        var drop = new Debris();
        var c = new Chunk();
        c.position.Field.Set(new(32, 32));
        drop.Chunks.Add(c);
        int before = presenceHookHits;
        Expect(!drop.updateChunks(new GameTime(TimeSpan.Zero, TimeSpan.FromMilliseconds(16)), map), "changed result");
        Expect(drop.Chunks.Count == 1 && ReferenceEquals(c, drop.Chunks[0]), "lost debris");
        Expect(presenceHookHits - before == hits, "unexpected Any hits");
        Console.WriteLine("PASS updateChunks absent, expected hook hits " + hits);
    }

    private static void CheckFarmerPresence(GameLocation map, Farmer farmer)
    {
        var type = map.farmers.GetType();
        var native = type.GetMethod("Any", Any)!;
        var prepared = type.GetMethod("__StarDuo_AnyForDebris", Any);
        if (prepared is null)
        {
            Console.WriteLine("SKIP local presence helper unavailable for this prepared image");
            return;
        }
        var local = prepared.CreateDelegate<Func<bool>>(map.farmers);
        var disabled = (Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "")
            .Split(',').Contains("collector", StringComparer.OrdinalIgnoreCase);
        Expect(DebrisCapacity.LocalPresenceEnabled != disabled, "presence isolation");
        Expect(local() && map.farmers.Any(), "farmer present");
        var originalMode = Game1.multiplayerMode;
        var flag = typeof(ManagedDetours).GetField("PresencePatched", Any)!;
        var slot = type.GetField(native.GetCustomAttribute<OriginalBodyAttribute>()!.SlotName, Any)!;
        var previous = slot.GetValue(null);
        var priorFlag = flag.GetValue(null);
        try
        {
            farmer.currentLocation = null;
            Expect(!local() && !map.farmers.Any(), "farmer absent");
            NoFarmerChunks(map, 0);
            var other = new Desert();
            other.name.Value = "Elsewhere";
            farmer.currentLocation = other;
            Expect(!local() && !map.farmers.Any(), "location filter");
            other.name.Value = map.NameOrUniqueName;
            Expect(local() == map.farmers.Any(), "equal location names");
            farmer.currentLocation = map;
            Expect(local(), "local farmer immediately visible again");
            ManagedDetours.Install(native, typeof(PathChecks).GetMethod(nameof(NoLocalFarmer), Any)!);
            Expect(!DebrisCapacity.LocalPresenceEnabled && !map.farmers.Any(), "patched Any retained");
            NoFarmerChunks(map, 1);
            Game1.multiplayerMode = 2;
            Expect(!local(), "network uses the original Any");
        }
        finally
        {
            Game1.multiplayerMode = originalMode;
            farmer.currentLocation = map;
            slot.SetValue(null, previous);
            flag.SetValue(null, priorFlag);
        }
        Console.WriteLine("PASS local filter, location change, multiplayer and presence hook");
    }

    private static void CheckDrawChunks()
    {
        var list = new Debris().Chunks;
        var count = list.GetType().GetMethod("__StarDuo_DropCount", Any)?.CreateDelegate<Func<int>>(list);
        Expect(count != null, "single count missing");
        var at = list.GetType().GetMethod("__StarDuo_DropAt", Any)!.CreateDelegate<Func<int,Chunk>>(list);
        static (Chunk?,string?) Read(Func<int,Chunk> get, int index)
        {
            try { return (get(index), null); }
            catch (ArgumentOutOfRangeException error) { return (null,error.ParamName); }
        }
        var reader = typeof(Debris).GetMethod("__StarDuo_ReadSingleChunk", Any);
        var originalSlot = list.GetType().GetMethod("__StarDuo_OnlyPhysicalSlot", Any)!.CreateDelegate<Func<Chunk?>>(list);
        Expect(reader?.IsStatic == true && !reader.ContainsGenericParameters, "single slot entry must be closed");
        void Check()
        {
            Expect(count!() == list.Count, "live draw list count");
            for (int i = -1; i <= list.Count; i++)
            {
                var actual = Read(at, i);
                var expected = Read(index => list[index], i);
                Expect(ReferenceEquals(actual.Item1, expected.Item1) && actual.Item2 == expected.Item2,
                    "live update index " + i);
            }
            Expect(ReferenceEquals(reader!.Invoke(null, new object[] {list}), originalSlot()), "live physical slot");
        }
        Check();
        var one = new Chunk();
        list.Add(one);
        Check();
        // The same physical slot may change without the list size changing.
        var fields = ((Netcode.NetArray<Chunk, Netcode.NetRef<Chunk>>)list.GetType()
            .GetField("array", Any)!.GetValue(list)!).Fields;
        fields[0].Value = new Chunk();
        Check();
        fields[0].Value = one;
        Check();
        var visual = typeof(Chunk).GetMethod("GetVisualPosition", Any)!;
        var read = visual.CreateDelegate<Func<Vector2>>(one);
        var original = ((MethodInfo)ManagedDetours.OriginalSource(visual)).CreateDelegate<Func<Vector2>>(one);
        foreach (var bob in new[] {0f, 0.0625f, -0.75f, 4f, -0f})
        {
            one.position.Field.Set(new Vector2(21f+bob,1.5f));
            one.bob=bob;
            Expect(original()==read(),"moving and bobbing draw position");
        }
        list.RemoveAt(0);
        Check();
        for (int i=0;i<8;i++) { list.Add(new Chunk()); Check(); }
        for (int i=0;i<8;i++) { list.RemoveAt((7-i)/2); Check(); }
        list.Clear(); Check();
        Console.WriteLine("PASS live count with sparse removals, single, empty and multi-chunk, bob and movement");
    }

    private static void CheckCentres()
    {
        var method = typeof(Debris).GetMethod("approximatePosition",Any)!;
        var original = (MethodInfo)ManagedDetours.OriginalSource(method);
        Expect(original.GetMethodBody()!.ExceptionHandlingClauses.Count == 0,"empty chunk cleanup folded");
        var centre = method.CreateDelegate<Func<Debris,Vector2>>();
        var drop = new Debris();
        bool enabled = !(Environment.GetEnvironmentVariable("STARDUO_DEBRIS_DISABLE") ?? "").Split(',')
            .Any(v => v is "centre" or "position");
        void Compare()
        {
            Vector2 sum = default;
            int count = 0;
            foreach (var c in drop.Chunks) { sum += c.position.Value; ++count; }
            var expected = sum / count;
            var got = centre(drop);
            bool hit = DebrisCapacity.TryCentre(drop, out float x, out float y);
            Expect(hit == (enabled && count == 1 && float.IsFinite(expected.X) && float.IsFinite(expected.Y)),
                "unexpected centre eligibility");
            if (hit) Expect(x.Equals(expected.X) && y.Equals(expected.Y), "fast centre differs from stock");
            Expect(got.X.Equals(expected.X) && got.Y.Equals(expected.Y),"live chunks and centre order");
        }
        Compare();
        foreach (var point in new[] {new Vector2(-21,14),new Vector2(32.75f,65.1f),new Vector2(-0f,5)})
        {
            var c = new Chunk();
            c.position.Field.Set(point);
            drop.Chunks.Add(c);
            Compare();
        }
        drop.Chunks.RemoveAt(1);
        Compare();
        drop.Chunks[0].position.Field.Set(new Vector2(177.5f,-9));
        Compare();
        drop.Chunks.Clear();
        Compare();
        var special = new Debris();
        var c1 = new Chunk();
        special.Chunks.Add(c1);
        c1.position.Field.Set(new Vector2(float.PositiveInfinity, 9));
        Expect(!DebrisCapacity.TryCentre(special,out _,out _),"non-finite centre");
        c1.position.Field.Set(new Vector2(42.25f, 15));
        special.Chunks.Add(new Chunk());
        special.Chunks.RemoveAt(1);
        Expect(centre(special) == c1.position.Value,"sparse centre");
        Console.WriteLine("PASS empty, single, multiple, removed and moved chunk centres");
    }

    private static void CompareLocation(GameLocation map,Farmer farmer)
    {
        map.map = new xTile.Map();
        map.map.AddLayer(new xTile.Layers.Layer("Back",map.map,new xTile.Dimensions.Size(12,9),new xTile.Dimensions.Size(64,64)));
        typeof(Game1).GetField("instanceGameLocation",Any)!.SetValue(Game1.game1,map);
        farmer.currentLocation = map;
        CheckFarmerPresence(map,farmer);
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
            Expect((DebrisCapacity.GetSingleFarmerAt(drop,map,9,10) == null) ==
                (disabled.Contains("collector") || disabled.Contains("position")),"live selector isolation");
            Expect((DebrisCapacity.CheckChunkBounds(c,map) == -1) == disabled.Contains("bounds"),"bounds isolation");
            Expect(Resting(drop,c,map,out _,out _) != disabled.Contains("resting"),"resting isolation");
            Expect(ManagedDetours.PositionReadUnmodified != disabled.Contains("position"),"coordinate isolation");
            if (!disabled.Contains("resting")) CheckClearTile(map, disabled.Contains("tile"));
            Console.WriteLine("PASS "+map.GetType().Name+" diagnostic "+text);
            return;
        }
        CheckClearTile(map);
        var finder = typeof(Debris).GetMethod("findBestPlayer",Any)!;
        var range = typeof(Debris).GetMethod("playerInRange",Any)!;
        foreach (var p in new[]{new Vector2(32,32),new Vector2(800,240)})
        {
            c.position.Field.Set(p);
            object? native = finder.Invoke(drop,new object[]{map});
            object? single = DebrisCapacity.GetSingleFarmer(drop,map);
            Expect(ReferenceEquals(single,farmer),"single candidate");
            Expect(ReferenceEquals(DebrisCapacity.GetSingleFarmerAt(drop,map,p.X,p.Y),farmer),"live selector");
            Expect(DebrisCapacity.GetSingleFarmerAt(drop,map,p.X+1,p.Y)==null,"moved since centre");
            var mode = Game1.multiplayerMode;
            try
            {
                Game1.multiplayerMode = 2;
                Expect(DebrisCapacity.GetSingleFarmerAt(drop,map,p.X,p.Y)==null,"host with no remote player");
            }
            finally { Game1.multiplayerMode=mode; }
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
                bool hit=Resting(drop,c,map,out int tx,out int ty);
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
        Expect(DebrisCapacity.TryCentre(drop,out var px,out var py) && observed == new Vector2(px,py) &&
            DebrisCapacity.GetSingleFarmerAt(drop,map,px,py)==farmer &&
            DebrisCapacity.GetSingleFarmerAt(drop,map,net.TargetValue.X,net.TargetValue.Y)==null,"visible not target");
        Expect(Resting(drop,c,map,out int ix,out int iy) && ix==13 && iy==0,"visible tile");
        var target = net.TargetValue;
        c.position.X += 0f;
        c.position.Y += 0f;
        Expect(c.position.Get()==observed && net.TargetValue==target,"stock zero stores must preserve interpolation");
        c.position.Paused = true;
        Expect(!DebrisBounds.CanReusePosition(c) && DebrisCapacity.CheckChunkBounds(c,map)==-1 &&
            !Resting(drop,c,map,out _,out _) &&
            !DebrisCapacity.TryCentre(drop,out _,out _) && DebrisCapacity.GetSingleFarmerAt(drop,map,px,py)==null &&
            DebrisCapacity.GetSingleFarmer(drop,map)==null,"paused getter");
        c.position.Paused = false;
        c.xVelocity.Value=.01f;
        Expect(!Resting(drop,c,map,out _,out _),"moving");
        c.xVelocity.Value=0;
        drop.Chunks.Add(new Chunk());
        Expect(DebrisCapacity.GetSingleFarmer(drop,map)==null && DebrisCapacity.GetSingleFarmerAt(drop,map,px,py)==null,
            "multiple chunks");
        drop.floppingFish.Value=true;
        Expect(!Resting(drop,c,map,out _,out _),"special fish");
        drop.floppingFish.Value=false;
        var guard = typeof(ManagedDetours).GetField("DebrisMotionPatched",Any)!;
        var old = guard.GetValue(null);
        try
        {
            guard.SetValue(null,true);
            Expect(!Resting(drop,c,map,out _,out _),"Mod motion guard");
        }
        finally { guard.SetValue(null,old); }
        Console.WriteLine("PASS "+map.GetType().Name+" collector, 88 bounds and 264 bounce cases");
    }
}
#endif
