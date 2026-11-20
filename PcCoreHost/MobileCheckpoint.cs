#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using Microsoft.Xna.Framework;

/// <summary>Transactional midday saves using the original game serializer.</summary>
internal sealed class MobileCheckpoint(MobileWorld world)
{
    internal sealed record Actor(string Name,string Location,float X,float Y,int Facing);
    internal sealed record StoredFile(string Path,long Bytes,string Sha256);
    internal sealed record Record(int Format,ulong FarmId,int Year,string Season,int Day,int Time,int Interval,
        string Location,bool Structure,float X,float Y,int Facing,int Tool,int Health,float Energy,
        string SaveKey,Actor[] Actors,StoredFile[] Files,DateTime SavedUtc);
    public static string? SaveRootOverride {get;private set;}
    internal static string? TestSaveRoot {get;set;}
    internal static bool StockFarmRestore {get;set;}
    public static bool Saving {get;private set;}
    private static MobileCheckpoint? instance;
    private readonly string root=Path.Combine(
#if MACOS_PC_CORE
        Environment.GetEnvironmentVariable("STARDUO_MAC_PROFILE")!,"Data",
#else
        Environment.GetEnvironmentVariable("DM_ROOT") ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
#endif
        "Checkpoints");
    private Record? restoring;
    private string? restoringRoot;
    private GameLocation? restoringLocation;
    private Action? advanceLoad;
    private FieldInfo? hooksField;
    private StardewValley.Mods.ModHooks? originalHooks;
    private bool attempted,warpStarted;
    private string? lastState;
    public int Status {get;private set;}
    internal bool IsRestoring => restoring != null;
    public string? Error {get;private set;}
    public double LastMilliseconds {get;private set;}
    public object Diagnostic=>new {status=Status,error=Error,saveMilliseconds=LastMilliseconds,restoring=restoring!=null,
        root,lastSavedState=lastState};
    public void Register()=>instance=this;
    public void Update(bool presentationReady)
    {
        if(Environment.GetEnvironmentVariable("STARDUO_RECOVERY_MODE")=="1")return;
        if(restoring!=null){
            if(advanceLoad!=null && Game1.currentLoader!=null && Game1.gameMode==Game1.loadingMode){
                // Each completed stage normally waits a whole display frame. Keep
                // real task boundaries, and yield the next frame to UIKit.
                long start=Stopwatch.GetTimestamp();
                for(int count=0;count<16&&Game1.currentLoader!=null&&Game1.gameMode==Game1.loadingMode;count++){
                    int progress=Game1.currentLoader.Current;
                    advanceLoad();
                    if(Game1.currentLoader?.Current==progress||Stopwatch.GetElapsedTime(start).TotalMilliseconds>=9)break;
                }
            }
            Restore();
            if(restoring==null)FinishStockLoad();
            return;
        }
        if(!attempted&&presentationReady&&Game1.activeClickableMenu is TitleMenu&&!SaveGame.IsProcessing)
        {
            attempted=true;
            if(Environment.GetEnvironmentVariable("STARDUO_INTEGRATION_TEST")!="1"||Environment.GetEnvironmentVariable("STARDUO_MOBILE_RESUME_TEST")=="1")TryResume();
        }
    }
    public bool Save(string reason)
    {
        if(Environment.GetEnvironmentVariable("STARDUO_RECOVERY_MODE")=="1")return false;
        if(Saving)return false;
        if(!MobileWorld.Ready||Game1.IsMultiplayer||Game1.eventUp||Game1.currentMinigame!=null||Game1.player.health<=0||SaveGame.IsProcessing)
        {Status=-1;return false;}
        string state=$"{Game1.uniqueIDForThisGame}:{Game1.year}:{Game1.dayOfMonth}:{Game1.timeOfDay}:{Game1.currentLocation.NameOrUniqueName}:{Game1.player.Position}";
        var elapsed=Stopwatch.StartNew();world.Cancel();
        // Close through the original emergency handler so an item held by an
        // inventory or shop menu is returned before serializing the player.
        CompanionMenus.CloseForSave();
        if(!MobileWorld.Ready||Game1.eventUp||Game1.currentMinigame!=null)
        {Status=-1;return false;}
        var player=Game1.player;var location=Game1.currentLocation;
        string key=SaveGame.FilterFileName(Game1.GetSaveGameName())+"_"+Game1.uniqueIDForThisGame;
        string generation=DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff")+"-"+Guid.NewGuid().ToString("N")[..8];
        string pending=Path.Combine(root,"Pending",generation),saved=Path.Combine(root,"Complete",generation);
        string saves=Path.Combine(pending,"Saves");
        var actors=Game1.locations.SelectMany(place=>place.characters.Where(actor=>actor.IsVillager)
            .Select(actor=>new Actor(actor.Name,place.NameOrUniqueName,actor.Position.X,actor.Position.Y,actor.FacingDirection))).ToArray();
        var record=new Record(1,Game1.uniqueIDForThisGame,Game1.year,Game1.currentSeason,Game1.dayOfMonth,Game1.timeOfDay,
            Game1.gameTimeInterval,location.NameOrUniqueName,location.isStructure.Value,player.Position.X,player.Position.Y,
            player.FacingDirection,player.CurrentToolIndex,player.health,player.Stamina,key,actors,[],DateTime.UtcNow);
        try
        {
            Directory.CreateDirectory(saves);Status=1;Error=null;Saving=true;
            // The normal PC save omits temporary mine instances. Keep the
            // current location with the game's own polymorphic XML serializer.
            using(var stream=File.Create(Path.Combine(pending,"location.xml")))
                SaveGame.locationSerializer.Serialize(stream,location);
            // XML omits xTile maps. A generated mine's opened ladders and
            // other tile edits must survive alongside its serialized objects.
            using(var stream=File.Create(Path.Combine(pending,"map.tbin")))
                xTile.Format.FormatManager.Instance.BinaryFormat.Store(location.Map,stream);
            if(location is MineShaft mine)AtomicJson(Path.Combine(pending,"mine.json"),CaptureMineFields(mine));
            SaveRootOverride=saves+Path.DirectorySeparatorChar;
            using(var iterator=SaveGame.Save())
                while(iterator.MoveNext())Thread.Sleep(1);
            if(!File.Exists(Path.Combine(saves,key,key)))throw new IOException("The game did not finish its checkpoint file.");
            var files=Directory.EnumerateFiles(pending,"*",SearchOption.AllDirectories).Select(file=>new StoredFile(
                Path.GetRelativePath(pending,file),new FileInfo(file).Length,Hash(file))).ToArray();
            record=record with{Files=files};
            AtomicJson(Path.Combine(pending,"resume.json"),record);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);Directory.Move(pending,saved);
            AtomicJson(Path.Combine(root,"latest.json"),new Dictionary<string,string>{{"generation",generation}});
            lastState=state;Status=2;
            Console.WriteLine($"[StarDuo checkpoint] committed reason={reason} farm={record.FarmId} location={record.Location} time={record.Time}");
            return true;
        }
        catch(Exception error)
        {Status=-2;Error=error.ToString();Console.WriteLine("[StarDuo checkpoint] failed: "+error);return false;}
        finally
        {
            SaveRootOverride=null;Saving=false;LastMilliseconds=elapsed.Elapsed.TotalMilliseconds;
            Console.WriteLine($"[StarDuo checkpoint] duration={LastMilliseconds:F1}ms status={Status}");
        }
    }
    public bool TryResume()
    {
        if(Environment.GetEnvironmentVariable("STARDUO_RECOVERY_MODE")=="1")return false;
        try
        {
            string pointer=Path.Combine(root,"latest.json");if(!File.Exists(pointer))return false;
            var data=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(pointer))!;
            string generation=data["generation"];
            if(generation.Length>80||Path.GetFileName(generation)!=generation||generation.Contains(".."))throw new InvalidDataException("Invalid checkpoint generation.");
            string directory=Path.Combine(root,"Complete",generation);
            var record=JsonSerializer.Deserialize<Record>(File.ReadAllText(Path.Combine(directory,"resume.json")))!;
            if(record.Format!=1||record.Health<=0||!float.IsFinite(record.X)||!float.IsFinite(record.Y)||!float.IsFinite(record.Energy)||
                record.Time<600||record.Time>2600||Path.GetFileName(record.SaveKey)!=record.SaveKey||record.Files.Length>20000)
                throw new InvalidDataException("Invalid checkpoint metadata.");
            foreach(var file in record.Files)
            {
                string path=Path.GetFullPath(Path.Combine(directory,file.Path));
                if(!path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.Ordinal)||new FileInfo(path).Length!=file.Bytes||Hash(path)!=file.Sha256)
                    throw new InvalidDataException("The checkpoint is incomplete or has changed.");
            }
            restoring=record;restoringRoot=directory;warpStarted=false;
            SaveRootOverride=Path.Combine(directory,"Saves")+Path.DirectorySeparatorChar;
            if(StockFarmRestore)PrepareStockLoad();
            Game1.exitActiveMenu();SaveGame.Load(record.SaveKey);
            Console.WriteLine("[StarDuo checkpoint] loading "+record.SaveKey);return true;
        }
        catch(Exception error)
        {FinishStockLoad();SaveRootOverride=null;restoring=null;Error=error.ToString();Status=-2;Console.WriteLine("[StarDuo checkpoint] resume failed: "+error);return false;}
    }
    private void PrepareStockLoad()
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        hooksField=typeof(Game1).GetField("hooks",flags);
        if(hooksField?.GetValue(null) is not StardewValley.Mods.ModHooks hooks || hooks.GetType()!=typeof(StardewValley.Mods.ModHooks))return;
        var method=typeof(Game1).GetMethod("UpdateTitleScreenDuringLoadingMode",flags);
        if(method==null)return;
        advanceLoad=method.IsStatic?method.CreateDelegate<Action>():method.CreateDelegate<Action>(Game1.game1);
        originalHooks=hooks;
        hooksField.SetValue(null,new StockLoadHooks());
    }
    private void FinishStockLoad()
    {
        if(originalHooks!=null && hooksField?.GetValue(null) is StockLoadHooks)
            hooksField.SetValue(null,originalHooks);
        advanceLoad=null;originalHooks=null;hooksField=null;
    }
    private sealed class StockLoadHooks:StardewValley.Mods.ModHooks
    {
        public override Task StartTask(Task task,string id)
        {
            // These ordered stages create graphics-backed game objects. On iOS
            // running them on the game thread avoids round trips for GPU uploads.
            if(instance?.IsRestoring==true && id is ("Load_LoadForNewGame" or "Load_Farmer" or "Load_Locations")){
                task.RunSynchronously(TaskScheduler.Default);return task;
            }
            return base.StartTask(task,id);
        }
    }
    private void Restore()
    {
        if(!MobileWorld.Ready||Game1.activeClickableMenu!=null||restoring is not Record record)return;
        if(Game1.uniqueIDForThisGame!=record.FarmId||Game1.year!=record.Year||Game1.dayOfMonth!=record.Day||Game1.currentSeason!=record.Season)
        {restoring=null;SaveRootOverride=null;Status=-2;Error="The checkpoint loaded a different farm or day.";return;}
        try
        {
            if(!warpStarted)
            {
                var destination=Game1.getLocationFromName(record.Location,record.Structure);
                if(destination==null&&record.Location.StartsWith("UndergroundMine",StringComparison.Ordinal))destination=MineShaft.GetMine(record.Location);
                if(destination==null)throw new InvalidDataException("The saved location is unavailable: "+record.Location);
                var stored=ReadSnapshot(Path.Combine(restoringRoot!,"location.xml"),destination);
                destination.TransferDataFromSavedLocation(stored);
                restoringLocation=stored;
                Game1.timeOfDay=record.Time;
                foreach(var actor in record.Actors)
                    if(Game1.getCharacterFromName(actor.Name) is NPC npc)
                    {
                        Game1.warpCharacter(npc,actor.Location,new Vector2(actor.X/64,actor.Y/64));
                        npc.Position=new Vector2(actor.X,actor.Y);npc.faceDirection(actor.Facing);
                    }
                warpStarted=true;
                if(Game1.currentLocation!=destination)
                {Game1.warpFarmer(new LocationRequest(record.Location,record.Structure,destination),(int)record.X/64,(int)record.Y/64,record.Facing);return;}
            }
            if(Game1.currentLocation.NameOrUniqueName!=record.Location||Game1.fadeToBlack)return;
            string mapPath=Path.Combine(restoringRoot!,"map.tbin");
            if(File.Exists(mapPath))
            {
                using var stream=File.OpenRead(mapPath);
                var location=Game1.currentLocation;
                var live=location.Map;
                var tileSize=live.Layers[0].TileSize;
                var map=CheckpointMapCodec.Load(stream,live.Layers[0]);
                if(!CheckpointMapCodec.RestoreTiles(live,map,tileSize))
                {
                    if(location is MineShaft)
                    {
                        // A freshly generated floor can have a different layout.
                        location.Map=map;
                        map.LoadTileSheets(Game1.mapDisplayDevice);
                    }
                    else
                    {
                        live.Layers[0].TileSize=tileSize;
                        Console.WriteLine("[StarDuo checkpoint] using current content for changed map "+record.Location);
                    }
                }
            }
            if(Game1.currentLocation is MineShaft && restoringLocation is GameLocation storedMine)
            {
                RestoreMine(Game1.currentLocation,storedMine);
                string minePath=Path.Combine(restoringRoot!,"mine.json");
                if(File.Exists(minePath))RestoreMineFields((MineShaft)Game1.currentLocation,
                    JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(File.ReadAllText(minePath))!);
            }
            var player=Game1.player;
            player.Position=new Vector2(record.X,record.Y);player.faceDirection(record.Facing);player.UsingTool=false;
            player.health=Math.Min(record.Health,player.maxHealth);player.Stamina=Math.Min(record.Energy,player.MaxStamina);
            if(record.Tool>=0&&record.Tool<player.Items.Count)player.CurrentToolIndex=record.Tool;
            Game1.timeOfDay=record.Time;Game1.gameTimeInterval=record.Interval;Game1.forceSnapOnNextViewportUpdate=true;
            world.Cancel();restoring=null;restoringLocation=null;SaveRootOverride=null;Status=2;
            Console.WriteLine($"[StarDuo checkpoint] restored location={record.Location} position={record.X},{record.Y} time={record.Time} energy={record.Energy}");
        }
        catch(Exception error)
        {restoring=null;SaveRootOverride=null;Status=-2;Error=error.ToString();Console.WriteLine("[StarDuo checkpoint] restore failed: "+error);}
    }
    private static GameLocation ReadSnapshot(string path,GameLocation destination)
    {
        using var file=File.OpenRead(path);
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null};
        using var reader=XmlReader.Create(file,settings);
        reader.MoveToContent();
        // Vanilla's Load_Locations has already populated the live farm's entities.
        // Its second Farm.TransferDataFromSavedLocation reads farm metadata only.
        // Mods and other game builds can extend that method and get the full object.
        if(!StockFarmRestore||destination.GetType()!=typeof(Farm)||typeof(Farm).Assembly.GetName().Version!=new Version(1,6,15,24356)||
            reader.GetAttribute("type","http://www.w3.org/2001/XMLSchema-instance")!="Farm")
            return (GameLocation)SaveGame.locationSerializer.Deserialize(reader)!;
        using var compact=new MemoryStream();
        using(var writer=XmlWriter.Create(compact,new XmlWriterSettings{CloseOutput=false})){
            writer.WriteStartElement(reader.Prefix,reader.LocalName,reader.NamespaceURI);
            writer.WriteAttributes(reader,false);
            reader.ReadStartElement();
            while(reader.MoveToContent()==XmlNodeType.Element){
                if(reader.LocalName is "animals" or "buildings" or "characters" or "furniture" or "objects" or "terrainFeatures" or "largeTerrainFeatures" or "resourceClumps")
                    reader.Skip();
                else writer.WriteNode(reader,false);
            }
            writer.WriteEndElement();
        }
        compact.Position=0;
        using var metadata=XmlReader.Create(compact,settings);
        return (GameLocation)SaveGame.locationSerializer.Deserialize(metadata)!;
    }

    private static void RestoreMine(GameLocation destination,GameLocation stored)
    {
        // TransferDataFromSavedLocation only copies metadata. The normal loader
        // copies these collections separately, and temporary mines are absent
        // from its saved locations. Rebind them after the warp resets the mine.
        destination.Objects.Clear();
        foreach(var pair in stored.Objects.Pairs)
        {
            destination.Objects[pair.Key]=pair.Value;pair.Value.TileLocation=pair.Key;
            pair.Value.initializeLightSource(pair.Key,false);pair.Value.reloadSprite();
        }
        destination.terrainFeatures.Set(stored.terrainFeatures.Pairs);
        foreach(var feature in destination.terrainFeatures.Values)feature.loadSprite();
        destination.largeTerrainFeatures.Set(stored.largeTerrainFeatures.ToArray());
        foreach(var feature in destination.largeTerrainFeatures)feature.loadSprite();
        destination.resourceClumps.Set(stored.resourceClumps.ToArray());
        foreach(var clump in destination.resourceClumps)clump.loadSprite();
        destination.furniture.Set(stored.furniture.ToArray());
        foreach(var furniture in destination.furniture)furniture.reloadSprite();
        destination.characters.Clear();
        foreach(var character in stored.characters)
        {
            var position=character.Position;int health=character is Monster enemy?enemy.Health:0;
            SaveGame.initializeCharacter(character,destination);character.Position=position;
            if(character is Monster monster)monster.Health=health;
            destination.characters.Add(character);
        }
    }
    private static readonly string[] MineFields=["loadedMapNumber","loadedDarkArea","ladderHasSpawned","ghostAdded",
        "fogTime","fogPos","fogAlpha","isFogUp","netMineLevel","netStonesLeftOnThisLevel","netTileBeneathLadder",
        "netTileBeneathElevator","netElevatorLightSpot","netIsSlimeArea","netIsMonsterArea","netIsTreasureRoom",
        "netIsDinoArea","netIsQuarryArea","netAmbientFog","netLighting","netFogColor","rainbowLights","isLightingDark","forceLayout"];
    private static readonly JsonSerializerOptions FieldJson=new(){IncludeFields=true};
    private static Dictionary<string,JsonElement> CaptureMineFields(MineShaft mine)
    {
        var fields=new Dictionary<string,JsonElement>();
        foreach(string name in MineFields)
        {
            var field=typeof(MineShaft).GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)
                ??throw new MissingFieldException(typeof(MineShaft).FullName,name);
            var value=field.GetValue(mine);var property=value?.GetType().GetProperty("Value");
            var type=property?.PropertyType??field.FieldType;
            fields[name]=JsonSerializer.SerializeToElement(property==null?value:property.GetValue(value),type,FieldJson);
        }
        return fields;
    }
    private static void RestoreMineFields(MineShaft mine,Dictionary<string,JsonElement> values)
    {
        foreach(string name in MineFields)
        {
            if(!values.TryGetValue(name,out var data))continue;
            var field=typeof(MineShaft).GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
            var value=field.GetValue(mine);var property=value?.GetType().GetProperty("Value");
            var restored=data.Deserialize(property?.PropertyType??field.FieldType,FieldJson);
            if(property==null)field.SetValue(mine,restored);else property.SetValue(value,restored);
        }
    }
    public static bool SavesFolder(ref string __result)
    {var root=SaveRootOverride??TestSaveRoot;if(root==null)return true;__result=root;return false;}
    // This overnight cleanup removes temporary monsters and terrain. A midday
    // checkpoint keeps them; normal game saves retain the original behavior.
    public static bool CleanupLocation()=>!Saving;
    public static void BeforeExit(){if(!Saving)instance?.Save("exit-to-title");}
    private static string Hash(string path)
    {using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
    private static void AtomicJson<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);string temp=path+".pending";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(stream,value,new JsonSerializerOptions{WriteIndented=true});stream.Flush(true);}
        File.Move(temp,path,true);
    }
}
#endif
