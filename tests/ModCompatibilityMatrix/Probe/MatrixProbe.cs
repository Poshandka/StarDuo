using System.Reflection;
using System.Text.RegularExpressions;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace StarDuo.Tests.Matrix;

/// <summary>Test-only SMAPI Mod. Requires the isolated host plus a unique run token.
/// Both processes use a copy of one disposable farm. Never write to the source slot.</summary>
public sealed partial class MatrixProbe : Mod
{
    private const string Marker = "StarDuoQA.SceneCheck/roundtrip";
    private string root = "", slot = "", token = "", logfile = "", branch = "";
    private bool reloading, requested, stopped, loaded, sleeping, saving, saved;
    private int ticks, frames, startDay, newDays, morningFrame;
    private ulong farm;
    private bool ChildScenario => token is "littleverify" or "trialchildcheck" or "cpbasepast" or "cppastchecks";
    private void Log(string message) => File.AppendAllText(logfile, $"{ticks} {message}\n");
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }
    private static void Real(string path)
    {
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "symlink");
    }
    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private void CheckRoots()
    {
        Require(Full(Constants.SavesPath) == root && Full(StardewValley.Program.GetSavesFolder()) == root,
            "save root mismatch");
    }
    private void Prepare(string results)
    {
        var profile = Full(Path.Combine(results, "..", "Data", "StardewValley"));
        Require(Full(Constants.DataPath) == profile &&
            Full(StardewValley.Program.GetAppDataFolder(null, false)) == profile, "test profile mismatch");
        root = Full(Path.Combine(profile, "Saves"));
        CheckRoots();
        var candidates = Directory.GetDirectories(root).Where(p => File.Exists(Path.Combine(p,"SaveGameInfo"))
            && File.Exists(Path.Combine(p,Path.GetFileName(p)))).ToArray();
        Require(candidates.Length == 1, "expected exactly one disposable fixture");
        var fixture = candidates.Single();
        Real(fixture);
        slot = Path.GetFileName(fixture);
        Require(Regex.IsMatch(slot, @"^[\p{L}\p{N}_ -]+_\d+$"), "unsafe slot");
        Real(results);
        branch = Path.Combine(results, "matrix-" + token);
        root = Path.Combine(branch, "Saves");
        var dest = Path.Combine(root, slot);
        if (!reloading)
        {
            Require(!Directory.Exists(branch), "token already used");
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.EnumerateFiles(fixture))
            {
                Real(file);
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
            }
        }
        Real(branch); Real(root); Real(dest);
        Real(Path.Combine(dest, "SaveGameInfo")); Real(Path.Combine(dest,slot));
        // Bind the disposable root only. Let SMAPI resolve the current slot
        // itself, so a broken CurrentSavePath during SaveParsed is observable.
        var host = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "PcCoreHost");
        var testRoot = host.GetType("MobileCheckpoint", true)!.GetProperty("TestSaveRoot",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Require(Full((string)testRoot.GetValue(null)!) == Full(Path.GetDirectoryName(fixture)!), "unverified host");
        testRoot.SetValue(null, root + Path.DirectorySeparatorChar);
        CheckRoots();
        if (reloading)
        {
            var expected = File.ReadAllLines(Path.Combine(branch, "expected"));
            farm = ulong.Parse(expected[0]);
            startDay = int.Parse(expected[1]);
        }
        Log("fixture isolated");
    }

    public override void Entry(IModHelper helper)
    {
        var results = Environment.GetEnvironmentVariable("STARDUO_VALIDATION_DIRECTORY") ?? "";
        var name = Environment.GetEnvironmentVariable("STARDUO_QA_RUN") ?? "";
        if (Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") != "mods-missing"
            || !Path.IsPathFullyQualified(results)
            || !results.EndsWith("/StarDuoModDependencyValidation/TestResults",StringComparison.Ordinal)
            || !Regex.IsMatch(name, "^(write|reload)[a-z]{6,16}$")) return;
        reloading = name.StartsWith("reload",StringComparison.Ordinal);
        token = name[(reloading ? 6 : 5)..];
        logfile = Path.Combine(results, name+".txt");
        using (File.Open(logfile, FileMode.CreateNew, FileAccess.Write)) { }
        Log($"ready first pid={Environment.ProcessId}");
        if (token.StartsWith("cp", StringComparison.Ordinal))
        {
            RegisterPackIcon();
            RegisterPackBios();
        }
        if (SerializerCase)
            helper.Events.GameLoop.GameLaunched += (_, _) => RegisterTestType();
        helper.Events.GameLoop.SaveLoaded += (_,_) =>
        {
            loaded = true;
            LogEdge("SaveLoaded");
            if (MeasureOvernight) InspectMaps(false, loading: true);
        };
        if (ChildScenario && !reloading)
            helper.Events.GameLoop.SaveLoaded += (_,_) => PrepareChildFixture();
        helper.Events.GameLoop.Saving += (_,_) => { saving = sleeping; LogEdge("Saving"); };
        helper.Events.GameLoop.Saved += (_,_) => { saved = saving; LogEdge("Saved"); };
        helper.Events.GameLoop.DayStarted += (_,_) => { if (saved) { newDays++; morningFrame = frames; } LogEdge("DayStarted"); };
        helper.Events.Display.Rendered += (_,_) => frames++;
        if (Travel) helper.Events.Display.RenderingWorld += (_,_) => OpenLate();
        var gcSample = IsolatedPauseSample.Create(helper);
        helper.Events.GameLoop.UpdateTicked += (_,_) =>
        {
            if (stopped) return;
            try
            {
                if (!requested && Context.IsGameLaunched && Game1.activeClickableMenu is TitleMenu &&
                    !SaveGame.IsProcessing && Game1.currentLoader == null)
                {
                    Prepare(results);
                    requested = true;
                    Game1.exitActiveMenu();
                    if (MeasureOvernight) LogEdge("BeforeLoad");
                    SaveGame.Load(slot);
                    return;
                }
                if (!requested || !loaded || !Context.IsWorldReady || !Context.IsMainPlayer
                    || Context.IsMultiplayer || SaveGame.IsProcessing || Game1.currentLoader != null) return;
                if (++ticks % 240 == 0)
                    Log($"progress menu={Game1.activeClickableMenu?.GetType().Name} move={Context.CanPlayerMove} day={Game1.Date.TotalDays}");
                if (ticks == 60 && MeasureOvernight)
                {
                    LogEdge("FirstHouse");
                    InspectMaps(false);
                }
                if (Travel && MenuStep()) return;
                if (MeasureOvernight && sleeping && saved && Game1.activeClickableMenu is DialogueBox dialog && ticks % 60 == 0)
                {
                    dialog.finishTyping();
                    dialog.receiveLeftClick(dialog.xPositionOnScreen + 12, dialog.yPositionOnScreen + 12);
                    return;
                }
                if (ticks < 60 || frames < 2 || Game1.activeClickableMenu != null || !Context.CanPlayerMove) return;
                if (!sleeping && gcSample?.Waiting() == true) return;
                if (ChildScenario && ticks < 155) return;
                if (!sleeping && (token.StartsWith("cpbasering", StringComparison.Ordinal) ||
                    token.StartsWith("cpgrowring", StringComparison.Ordinal)) &&
                    (ticks < 155 || Game1.fadeToBlack || Game1.player.isEating)) return;
                // Some opt-in gameplay checks exercise real 30-tick callbacks.
                // Wait for the event rather than changing the game or SMAPI clock.
                if (!sleeping && (token.StartsWith("trialplay", StringComparison.Ordinal) || token == "controlfarm") &&
                    !new StardewModdingAPI.Events.UpdateTickedEventArgs().IsMultipleOf(30)) return;
                CheckRoots();
                Require(Constants.CurrentSavePath == Path.Combine(root,slot), "wrong save folder");
                if (sleeping && (!saved || newDays == 0 || (MeasureOvernight && frames - morningFrame < 115))) return;
                if (Travel)
                {
                    if (!sleeping && !reloading && !Visit()) return;
                    if (HasRings && (sleeping || reloading)) CheckEquipment(null);
                }
                if (token == "trialfashion" && !CheckFashionOutfit()) return;
                if (!sleeping)
                {
                    foreach (var mod in helper.ModRegistry.GetAll())
                        Log($"registry {mod.Manifest.UniqueID} {mod.Manifest.Version}");
                    Log($"world day={Game1.Date.TotalDays} map={Game1.currentLocation.Name} frame={frames}");
                    if (token != "trialfashion") CheckFeatures();
                    if (reloading && token == "loopverify") CheckTranspilers();
                    if (reloading && token == "menuverify") CheckConstructorEffects();
                    if (reloading && token == "gameverify") CheckGameEffects();
                    if (reloading && token == "watchverify") CheckLocationWatchers();
                    if (token is "caskverify" or "cartdry" or "cartwet" or "trialcaskcheck" or "trialtrackcheck") CheckContentEffects();
                    if (reloading && token is ("jojaoriginal" or "jojasame")) CheckJoja();
                    if (ChildScenario && !token.StartsWith("cp", StringComparison.Ordinal)) CheckChildDialogue();
                    if (token is "centerverify" or "trialcommunity") CheckCommunityPack();
                }
                if (token.StartsWith("bushverify", StringComparison.Ordinal) ||
                    (MeasureOvernight && Helper.ModRegistry.IsLoaded("StarDuoQA.BushPack") && (sleeping || reloading || newDays == 0)))
                    CheckBush();
                if (!reloading && !sleeping)
                {
                    Require(Game1.currentLocation.Name == "FarmHouse", "fixture must start in farmhouse");
                    if (newDays == 0)
                    {
                        farm = Game1.uniqueIDForThisGame;
                        startDay = Game1.Date.TotalDays;
                        File.WriteAllLines(Path.Combine(branch,"expected"), new[]{farm.ToString(),startDay.ToString()});
                        int index = Game1.player.Items.IndexOf(null);
                        Require(index >= 0, "fixture has no free slot");
                        var item = ItemRegistry.Create("(O)388", 17);
                        item.modData[Marker] = token;
                        Game1.player.Items[index] = item;
                        Game1.player.modData[Marker] = token;
                        if (SerializerCase) SeedModState();
                    }
                    else Require(Game1.Date.TotalDays == startDay + newDays, "days drifted");
                    if (MeasureOvernight) InspectMaps(true);
                    sleeping = true;
                    Game1.timeOfDay = 2200;
                    Game1.player.lastSleepLocation.Value = Game1.currentLocation.NameOrUniqueName;
                    Game1.player.lastSleepPoint.Value = Game1.player.TilePoint;
                    Game1.player.isInBed.Value = true;
                    LogEdge("NewDay");
                    Game1.NewDay(0);
                    return;
                }
                Require(farm == Game1.uniqueIDForThisGame && Game1.Date.TotalDays == startDay + (MultipleDays ? (reloading ? 3 : newDays) : 1), "farm/day mismatch");
                Require(Game1.player.modData.TryGetValue(Marker, out var mark) && mark == token, "farmer mismatch");
                var proof = Game1.player.Items.Single(x => x != null && x.modData.TryGetValue(Marker, out var v) && v == token);
                Require(proof.QualifiedItemId == "(O)388" && proof.Stack == 17 && proof.Quality == 0, "item mismatch");
                if (SerializerCase) CheckModState();
                if (MeasureOvernight)
                {
                    LogEdge(reloading ? "reload" : "steady");
                    InspectMaps(false);
                    Log($"verified day={Game1.Date.TotalDays} farmer=ok item=ok");
                    if (MultipleDays && !reloading && newDays < 3)
                    {
                        sleeping = saved = saving = false;
                        leg = arrived = completedLoops = maxFish = 0;
                        return;
                    }
                }
                Log($"ready finished stage={(reloading ? "reload" : "overnight")} day={Game1.Date.TotalDays} farmer=ok item=ok");
                stopped = true;
            }
            catch (Exception e)
            {
                stopped = true;
                Log("error " + e.GetType().Name + " " + e.Message + " " + e.StackTrace);
            }
        };
    }
}
