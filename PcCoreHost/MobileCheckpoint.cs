#if PRECOMPILED_PC_CORE
using System.Collections.Concurrent;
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
internal sealed class MobileCheckpoint(MobileWorld world, Func<bool>? coveredStartup = null)
{
    internal sealed record Actor(string Name,string Location,float X,float Y,int Facing);
    internal sealed record StoredFile(string Path,long Bytes,string Sha256);
    internal sealed record Record(int Format,ulong FarmId,int Year,string Season,int Day,int Time,int Interval,
        string Location,bool Structure,float X,float Y,int Facing,int Tool,int Health,float Energy,
        string SaveKey,Actor[] Actors,StoredFile[] Files,DateTime SavedUtc);
    private sealed record Pointer(string Generation,string? SaveKey);
    private sealed record Candidate(Record Record,string Folder);
    internal const int PreviousSelection=2;
    public static string? SaveRootOverride {get;private set;}
    private static string? ModCheckpointWriteFolder {get;set;}
    internal static string? CurrentModSaveFolder => ModCheckpointWriteFolder ??
        (instance?.restoring is { } record && SaveRootOverride is { } saves ? Path.Combine(saves, record.SaveKey) : null);
    internal static string? TestSaveRoot {get;set;}
    internal static bool StockFarmRestore {get;set;}
    internal static int ResumeSelection {get;set;}=-1;
    internal static Func<bool>? ModStartupReady {get;set;}
    internal static Action? NotifyModSaving {get;set;}
    internal static Action? NotifyModSaved {get;set;}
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
    private bool attempted,warpStarted,previousQueued,usingPrevious,directSpawn,blockSaving;
    private bool acceleratedWarp;
    private long gameLoadStarted, warpRequested;
    private readonly ConcurrentDictionary<string,double> loadTimings=new();
    private string? lastState;
    public int Status {get;private set;}
    internal bool IsRestoring => restoring != null;
    internal bool WaitingForStartupResume => IsRestoring || (!attempted && ResumeSelection > 0 && !MobileWorld.Ready);
    internal bool CanStartBeforeFirstDraw => ResumeSelection > 0 && coveredStartup?.Invoke() == true;
    public string? Error {get;private set;}
    public double LastMilliseconds {get;private set;}
    private readonly Dictionary<string,double> saveSteps=new();
    internal IReadOnlyDictionary<string,double> LoadTimings=>loadTimings;
    internal object? ResumeOutcome {get;private set;}
    internal Action<bool,bool>? OfferRecovery {get;set;}
    public object Diagnostic=>new {status=Status,error=Error,saveMilliseconds=LastMilliseconds,restoring=restoring!=null,
        root,lastSavedState=lastState,saveSteps};
    public void Register()=>instance=this;
    public void Update(bool presentationReady)
    {
        if(LaunchSettings.Recovery)return;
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
            // The original loader can leave IsProcessing set after an unreadable
            // save. Its exited enumerator and the absence of a world are decisive.
            if(Game1.currentLoader==null && !MobileWorld.Ready)
                FailResume(new InvalidDataException("The game could not load the checkpoint."),true);
            else Restore();
            if(restoring==null)FinishStockLoad();
            return;
        }
        if(presentationReady&&Game1.activeClickableMenu is TitleMenu&&!SaveGame.IsProcessing)
        {
            blockSaving=false;
            if((attempted&&!previousQueued)||ModStartupReady?.Invoke()==false)return;
            attempted=true;
            bool retry=previousQueued;previousQueued=false;
#if MACOS_PC_CORE
            bool resume = ResumeSelection != 0;
#else
            // The mobile launcher uses -1 until the player chooses an action.
            bool resume = ResumeSelection > 0;
#endif
            if (LaunchSettings.IntegrationTest)
                resume = ResumeSelection != 0 && LaunchSettings.MobileResumeTest;
            if (retry || resume) TryResume(retry || ResumeSelection == PreviousSelection);
        }
    }
    internal void QueuePrevious()=>previousQueued=true;
    public bool Save(string reason)
    {
        if(LaunchSettings.Recovery)return false;
        if(Saving||blockSaving||IsRestoring)return false;
        if(!MobileWorld.Ready||Game1.IsMultiplayer||Game1.eventUp||Game1.currentMinigame!=null||Game1.player.health<=0||SaveGame.IsProcessing)
        {Status=-1;return false;}
        string state=$"{Game1.uniqueIDForThisGame}:{Game1.year}:{Game1.dayOfMonth}:{Game1.timeOfDay}:{Game1.currentLocation.NameOrUniqueName}:{Game1.player.Position}";
        var elapsed=Stopwatch.StartNew();world.Cancel();
        saveSteps.Clear();
        long started=Stopwatch.GetTimestamp();
        void EndStep(string name)
        {
            long now=Stopwatch.GetTimestamp();
            saveSteps[name]=Math.Round(Stopwatch.GetElapsedTime(started,now).TotalMilliseconds,2);
            started=now;
        }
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
            string saveFolder=Path.Combine(saves,key);
            Directory.CreateDirectory(saveFolder);Status=1;Error=null;Saving=true;
            SaveRootOverride=saves+Path.DirectorySeparatorChar;
            ModCheckpointWriteFolder=saveFolder;
            EndStep("capture");
            // Let SMAPI mods write their current state before the game copies
            // the farmer and location data into the checkpoint.
            NotifyModSaving?.Invoke();
            EndStep("modSaving");
            // The normal PC save omits temporary mine instances. Keep the
            // current location with the game's own polymorphic XML serializer.
            using(var stream=File.Create(Path.Combine(pending,"location.xml")))
                SaveGame.locationSerializer.Serialize(stream,location);
            // XML omits xTile maps. A generated mine's opened ladders and
            // other tile edits must survive alongside its serialized objects.
            using(var stream=File.Create(Path.Combine(pending,"map.tbin")))
                xTile.Format.FormatManager.Instance.BinaryFormat.Store(location.Map,stream);
            if(location is MineShaft mine)AtomicJson(Path.Combine(pending,"mine.json"),CaptureMineFields(mine));
            EndStep("locationAndMap");
            using(var iterator=SaveGame.Save())
                while(iterator.MoveNext())
                    if(iterator.Current==1)Thread.Sleep(1);
            EndStep("gameSave");
            if(!File.Exists(Path.Combine(saves,key,key)))throw new IOException("The game did not finish its checkpoint file.");
            var files=Directory.EnumerateFiles(pending,"*",SearchOption.AllDirectories).Select(file=>new StoredFile(
                Path.GetRelativePath(pending,file),new FileInfo(file).Length,Hash(file))).ToArray();
            record=record with{Files=files};
            AtomicJson(Path.Combine(pending,"resume.json"),record);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);Directory.Move(pending,saved);
            AtomicJson(Path.Combine(root,"latest.json"),new Dictionary<string,string>{{"generation",generation},{"saveKey",key}});
            lastState=state;Status=2;
            EndStep("publish");
            Console.WriteLine($"[StarDuo checkpoint] committed reason={reason} farm={record.FarmId} location={record.Location} time={record.Time}");
        }
        catch(Exception error)
        {Status=-2;Error=error.ToString();Console.WriteLine("[StarDuo checkpoint] failed: "+error);return false;}
        finally
        {
            ModCheckpointWriteFolder=null;SaveRootOverride=null;Saving=false;LastMilliseconds=elapsed.Elapsed.TotalMilliseconds;
        }
        try { NotifyModSaved?.Invoke(); }
        finally
        {
            EndStep("modSaved");
            LastMilliseconds=elapsed.Elapsed.TotalMilliseconds;
            Console.WriteLine($"[StarDuo checkpoint] duration={LastMilliseconds:F1}ms status={Status}");
        }
        return true;
    }
    private static bool CheckpointError(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
    private static bool IsName(string? value)=>!string.IsNullOrEmpty(value)&&value is not ("." or "..")&&Path.GetFileName(value)==value;
    private static Pointer? ReadPointer(string root)
    {
        try
        {
            var data=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(root,"latest.json")));
            if(data==null||!data.TryGetValue("generation",out var id)||!IsName(id)||id.Length>80||id.Contains(".."))return null;
            data.TryGetValue("saveKey",out var key);
            return new(id,IsName(key)?key:null);
        }
        catch(Exception error)when(CheckpointError(error)){return null;}
    }
    private static Candidate? ReadCandidate(string folder)
    {
        try
        {
            var record=JsonSerializer.Deserialize<Record>(File.ReadAllText(Path.Combine(folder,"resume.json")));
            if(record==null||record.Format!=1||record.Health<=0||!float.IsFinite(record.X)||!float.IsFinite(record.Y)||!float.IsFinite(record.Energy)||
                record.Time<600||record.Time>2600||!IsName(record.SaveKey)||string.IsNullOrEmpty(record.Location)||
                record.Actors==null||record.Files==null||record.Files.Length>20000)return null;
            string save=Path.Combine("Saves",record.SaveKey,record.SaveKey);
            if(!record.Files.Any(file=>file?.Path==save)||!record.Files.Any(file=>file?.Path=="location.xml")||
                !File.Exists(Path.Combine(folder,save))||!File.Exists(Path.Combine(folder,"location.xml")))return null;
            return new(record,folder);
        }
        catch(Exception error)when(CheckpointError(error)){return null;}
    }
    private static Candidate? Latest(string root,Pointer? pointer)
        =>pointer==null?null:ReadCandidate(Path.Combine(root,"Complete",pointer.Generation));
    private static IEnumerable<Candidate> Earlier(string root,Pointer? pointer,Candidate? latest)
    {
        string[] folders;
        try { folders=Directory.GetDirectories(Path.Combine(root,"Complete")); }
        catch(Exception error)when(CheckpointError(error)){yield break;}
        string? key=latest?.Record.SaveKey??pointer?.SaveKey;
        var older=folders.OrderByDescending(folder=>folder,StringComparer.Ordinal)
            .Where(folder=>pointer==null||string.CompareOrdinal(Path.GetFileName(folder),pointer.Generation)<0)
            .Select(ReadCandidate).OfType<Candidate>();
        if(key==null)
        {
            // A damaged old pointer need not identify the farm. Only offer
            // recovery here when the surviving history is unambiguous.
            var candidates=older.ToArray();
            if(candidates.Select(value=>value.Record.SaveKey).Distinct(StringComparer.Ordinal).Take(2).Count()==1)
                foreach(var candidate in candidates)yield return candidate;
            yield break;
        }
        foreach(var candidate in older)
            if(candidate.Record.SaveKey==key)yield return candidate;
    }
    internal static (DateTime? LatestUtc, bool Earlier) LaunchOptions(string documents)
    {
        var root=Path.Combine(documents,"Checkpoints");
        var pointer=ReadPointer(root);
        var latest=Latest(root,pointer);
        // Only a missing candidate is null. A legacy record without a timestamp
        // still offers resume, with no date shown by the launcher.
        return (latest?.Record.SavedUtc, Earlier(root,pointer,latest).Any());
    }
    private static bool Verify(Candidate candidate)
    {
        try
        {
            foreach(var file in candidate.Record.Files)
            {
                if(file is null||string.IsNullOrEmpty(file.Path))return false;
                string path=Path.GetFullPath(Path.Combine(candidate.Folder,file.Path));
                if(!path.StartsWith(candidate.Folder+Path.DirectorySeparatorChar,StringComparison.Ordinal)||
                    new FileInfo(path).Length!=file.Bytes||Hash(path)!=file.Sha256)return false;
            }
            return true;
        }
        catch(Exception error)when(CheckpointError(error)||error is ArgumentException){return false;}
    }
    public bool TryResume(bool earlier=false)
    {
        if(LaunchSettings.Recovery)return false;
        usingPrevious=earlier;
        bool loadStarted=false;
        try
        {
            long checking=Stopwatch.GetTimestamp();
            var pointer=ReadPointer(root);var latest=Latest(root,pointer);
            if(!earlier&&pointer==null&&!File.Exists(Path.Combine(root,"latest.json")))return false;
            var candidate=earlier?Earlier(root,pointer,latest).FirstOrDefault(Verify):latest;
            if(candidate==null||!earlier&&!Verify(candidate))throw new InvalidDataException("The checkpoint is incomplete or has changed.");
            var (record,directory)=candidate;
            Error=null;ResumeOutcome=null;
            Timed("checkpointVerification",checking);
            restoring=record;restoringRoot=directory;warpStarted=directSpawn=acceleratedWarp=false;
            warpRequested=0;
            SaveRootOverride=Path.Combine(directory,"Saves")+Path.DirectorySeparatorChar;
            if(StockFarmRestore)PrepareStockLoad();
            gameLoadStarted=Stopwatch.GetTimestamp();
            Game1.exitActiveMenu();loadStarted=true;SaveGame.Load(record.SaveKey);
            Console.WriteLine("[StarDuo checkpoint] loading "+record.SaveKey);return true;
        }
        catch(Exception error)
        {FailResume(error,loadStarted);return false;}
    }
    private void FailResume(Exception error,bool loadStarted)
    {
        FinishStockLoad();SaveRootOverride=null;restoring=null;restoringLocation=null;blockSaving=loadStarted;
        Error=error.ToString();Status=-2;
        Console.WriteLine("[StarDuo checkpoint] resume failed: "+error);
        var pointer=ReadPointer(root);
        OfferRecovery?.Invoke(loadStarted,!loadStarted&&!usingPrevious&&Earlier(root,pointer,Latest(root,pointer)).Any());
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
#if !MACOS_PC_CORE
        StarDuo.ModRuntime.CheckpointSpawn.PlaceFarmer=PlaceFarmerAtCheckpoint;
#endif
    }
    private void FinishStockLoad()
    {
        if(originalHooks!=null && hooksField?.GetValue(null) is StockLoadHooks)
            hooksField.SetValue(null,originalHooks);
        advanceLoad=null;originalHooks=null;hooksField=null;
#if !MACOS_PC_CORE
        StarDuo.ModRuntime.CheckpointSpawn.PlaceFarmer=null;
#endif
    }
    private bool PlaceFarmerAtCheckpoint()
    {
        if(restoring is not {Location:"Farm" or "FarmHouse"} record || Game1.uniqueIDForThisGame!=record.FarmId)
            return false;
        var destination=Game1.getLocationFromName(record.Location,record.Structure);
        if(destination==null||destination.GetType()!=typeof(Farm)&&destination.GetType()!=typeof(FarmHouse)||
            !destination.isTileOnMap(new Vector2(MathF.Floor(record.X/64),MathF.Floor(record.Y/64))))return false;
        Game1.currentLocation=destination;Game1.player.currentLocation=destination;
        Game1.player.Position=new Vector2(record.X,record.Y);
        directSpawn=true;
        return true;
    }
    private sealed class StockLoadHooks:StardewValley.Mods.ModHooks
    {
        public override Task StartTask(Task task,string id)
        {
            if(instance is not { IsRestoring:true } checkpoint)return base.StartTask(task,id);
            long started=Stopwatch.GetTimestamp();
            // These ordered stages create graphics-backed game objects. On iOS
            // running them on the game thread avoids round trips for GPU uploads.
            if(id is "Load_LoadForNewGame" or "Load_Farmer" or "Load_Locations")
            {
                task.RunSynchronously(TaskScheduler.Default);
                checkpoint.Timed(id,started);
                return task;
            }
            var running=base.StartTask(task,id);
            _=running.ContinueWith(_=>checkpoint.Timed(id,started),CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return running;
        }
    }
    private void Timed(string key,long started)=>loadTimings[key]=Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds,2);
    private void Restore()
    {
        if(!MobileWorld.Ready||Game1.activeClickableMenu!=null||restoring is not Record record)return;
        if(Game1.uniqueIDForThisGame!=record.FarmId||Game1.year!=record.Year||Game1.dayOfMonth!=record.Day||Game1.currentSeason!=record.Season)
        {FailResume(new InvalidDataException("The checkpoint loaded a different farm or day."),true);return;}
        try
        {
            if(!warpStarted)
            {
                Timed("gameLoad",gameLoadStarted);
                long started=Stopwatch.GetTimestamp();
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
                Timed("locationSnapshot",started);
                warpStarted=true;
                if(Game1.currentLocation!=destination)
                {
                    var request = new LocationRequest(record.Location, record.Structure, destination);
                    warpRequested = Stopwatch.GetTimestamp();
                    Game1.warpFarmer(request, (int)record.X / 64, (int)record.Y / 64, record.Facing);
                    // Advance only the fade from this restore. The next game update still
                    // executes the original warp and its location-change callbacks.
                    acceleratedWarp = Game1.fadeToBlack && Game1.fadeIn
                        && ReferenceEquals(Game1.locationRequest, request) && CanShortenRestoreFade();
                    if (acceleratedWarp) Game1.fadeToBlackAlpha = 1.2f;
                    return;
                }
            }
            if (Game1.currentLocation.NameOrUniqueName != record.Location) return;
            if (Game1.fadeToBlack)
            {
                if (acceleratedWarp && !Game1.fadeIn && Game1.locationRequest is null && CanShortenRestoreFade())
                    Game1.fadeToBlackAlpha = -.2f;
                return;
            }
            if (warpRequested != 0) Timed("resumeWarp", warpRequested);
            long mapStarted=Stopwatch.GetTimestamp();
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
            if(directSpawn&&Game1.fadeIn&&Game1.fadeToBlackAlpha>.20f)Game1.fadeToBlackAlpha=.20f;
            MapRepairBackup.NoteCheckpoint(player,restoringRoot!);
            world.Cancel();restoring=null;restoringLocation=null;SaveRootOverride=null;Status=2;
            ResumeOutcome=new {location=record.Location,previous=usingPrevious,directSpawn,time=record.Time};
            Timed("mapAndPlayer",mapStarted);
            Console.WriteLine($"[StarDuo checkpoint] restored location={record.Location} position={record.X},{record.Y} time={record.Time} energy={record.Energy}");
        }
        catch(Exception error)
        {FailResume(error,true);}
    }
    private bool CanShortenRestoreFade() => coveredStartup?.Invoke() == true && !Game1.eventUp
        && Game1.farmEvent is null && !Game1.globalFade && !Game1.nonWarpFade
        && !Game1.messagePause && !Game1.dialogueUp && Game1.pauseTime == 0;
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
