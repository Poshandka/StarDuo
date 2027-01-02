using System.Globalization;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Foundation;
using StartSlices = Microsoft.Xna.Framework.Graphics.HostedTextureSlices;
using Microsoft.Xna.Framework;
using UIKit;
using StarDuo.ModManagement;
using StarDuo.ModLibrary;
using ModLibrary = StarDuo.ModLibrary.ModLibrary;

// The interpreter supports visibility-skipping DynamicMethods. Cecil-generated
// assemblies cannot access private game fields on Mono, even with access-check
// attributes, so use the managed DynamicMethod generator for real Harmony IL.
AppContext.SetData("MonoMod.DMDType","dynamicmethod");
if(Environment.GetEnvironmentVariable("LAB_TRACE_BINDING")=="1")
    AssemblyLoadContext.Default.Resolving += (_,n) =>
    {
        if(n.Name=="Stardew Valley") Console.WriteLine("Early game binding " + Environment.StackTrace);
        return null;
    };
UIApplication.Main(args, null, typeof(CoreAppDelegate));

[Register("StarDuoPcCoreAppDelegate")]
public sealed class CoreAppDelegate : UIApplicationDelegate
{
#if STARDUO_NATIVE_UI
    [DllImport("__Internal", EntryPoint="starduo_orientation_mask")]
    private static extern nuint OrientationMask();
    internal static bool LandscapeOnly => (UIInterfaceOrientationMask)(ulong)OrientationMask() == UIInterfaceOrientationMask.Landscape;
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations(UIApplication application,UIWindow? window)
        =>(UIInterfaceOrientationMask)(ulong)OrientationMask();
#endif
#if ON_DEVICE_GAME
    [DllImport("__Internal",EntryPoint="sd_lab_register_bg")]
    private static extern void RegisterTransfer();
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        RegisterTransfer();
        return true;
    }
#else
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;
#endif
    internal static bool RunningGame;
    internal static Action? OnQuit;
#if PRECOMPILED_PC_CORE
    public override void ReceiveMemoryWarning(UIApplication application)
    {
        Microsoft.Xna.Framework.Graphics.HostedWorldBudget.MemoryWarning();
        // UIApplication delivers this on the same main thread as iOS draws.
        Microsoft.Xna.Framework.Graphics.HostedDynamicShader.ReleaseLightingSheets();
        foreach (var scene in application.ConnectedScenes)
            if (scene.Delegate is CoreSceneDelegate host) host.NoteStartupMemoryWarning();
        if (RunningGame && CoreSceneDelegate.RelievePressure(warning: true))
            foreach (var scene in application.ConnectedScenes)
                if (scene.Delegate is CoreSceneDelegate host) host.NoteTravel("gc");
    }
    public override void WillTerminate(UIApplication application){ if (RunningGame) OnQuit?.Invoke(); }
#endif
}

[Register("StarDuoPcCoreSceneDelegate")]
public sealed partial class CoreSceneDelegate : UIWindowSceneDelegate
{
    private enum LauncherState { Other, Settings, Loading, Returning }

    public override UIWindow? Window { get; set; }
    private UIWindow? launcherWindow, gameWindow;
    private LauncherState launcherState;
    private int launchGeneration;
    private bool queuedPlay;
    private Game? game;
    private Assembly? gameAssembly;
    private object? smapiCore;
    private readonly Dictionary<string, object?> report = new();
    private string documentRoot = "";
    private readonly object statusCommit = new();
    private static readonly JsonSerializerOptions StatusJson = new() { WriteIndented = true };
    private sealed record StatusWrite(bool Compact, long Version, string Path, Dictionary<string,object?> Values);
    private LatestBackgroundWrite<StatusWrite>? drawingStatus;
    private long statusVersion, committedVersion;
    private string? embeddedGame;
    private UITextView? statusView;
    private ModLibrary? modLibrary;
    private SharedModFolder? sharedMods;
    private readonly object modLibraryGate = new();
    private ModDiagnostics? diagnostics;
    internal void NoteStartupMemoryWarning()
    {
        diagnostics?.NoteStartupMemoryWarning();
        if (diagnostics?.CreatingFarm == true) ObserveFarm("warning");
#if PRECOMPILED_PC_CORE
        if (CoreAppDelegate.RunningGame) NoteTravel("warning");
#endif
    }
    private StartupLoadingController? loading;
    private StartupWatch? launchWatch;

    private void EndLaunchWatch()
    {
        launchWatch?.Dispose();
        launchWatch = null;
    }
    private bool startupAttempted, startupFailed, failedHomeVisible, preparing;
    private readonly Stopwatch startupClock = Stopwatch.StartNew();
    private long gameStarted;
    private long playRequested;
    private readonly List<object> startupPhases = [];
    private static bool LoadMods=>Environment.GetEnvironmentVariable("STARDUO_CORE_MODE") switch {
        "smapi"=>true,"vanilla"=>false,_=>Maintenance||NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.LoadMods")
    };
    private static readonly bool Maintenance = Environment.GetEnvironmentVariable("STARDUO_TEST_RESTORE_PREFERENCES") == "1"
        || LaunchSettings.IntegrationTest;
    public override void DidEnterBackground(UIScene scene)
    {
#if ON_DEVICE_GAME
        if (downloadPage != null) { downloadPage.Background(); return; }
#endif
        HostBackground?.Invoke(scene);
    }
    private Action<UIScene>? HostBackground, HostInactive, HostActive;
    private void GameBackground(UIScene scene)
    {
        UIApplication.SharedApplication.IgnoreSnapshotOnNextApplicationLaunch();
        if (launcherState == LauncherState.Loading ||
            (launcherState == LauncherState.Settings && NativeLauncher.ResumeSelection() >= 0))
            InterruptLaunch();
#if PRECOMPILED_PC_CORE
        if (!failedHomeVisible && CoreAppDelegate.RunningGame)
        {
            var app=UIApplication.SharedApplication;
            nint task=app.BeginBackgroundTask("Stardew checkpoint", () => {});
            try { PcCompanion.Suspend(); }
            finally { if(task!=UIApplication.BackgroundTaskInvalid)app.EndBackgroundTask(task); }
        }
#endif
    }

#if PRECOMPILED_PC_CORE
    public override void WillResignActive(UIScene scene)
    {
#if ON_DEVICE_GAME
        if (downloadPage != null) { downloadPage.Inactive(); return; }
#endif
        HostInactive?.Invoke(scene);
    }
    private void GameInactive(UIScene scene)
    {
        if (!failedHomeVisible && CoreAppDelegate.RunningGame) PcCompanion.InterruptInput();
    }
#endif
#if STARDUO_NATIVE_UI
    [DllImport("__Internal", EntryPoint="starduo_apply_orientation")]
    private static extern void ApplyOrientation(IntPtr window);
    [DllImport("__Internal", EntryPoint="starduo_set_playing_orientation")]
    private static extern void SetPlayingOrientation(int active,IntPtr window);
#endif
    public override void DidBecomeActive(UIScene scene)
    {
#if ON_DEVICE_GAME
        if (downloadPage != null) { downloadPage.Activate(); return; }
#endif
        HostActive?.Invoke(scene);
    }
    private void GameActive(UIScene scene)
    {
        if (sharedMods is { } folder)
        {
            string bundleRoot = NSBundle.MainBundle.BundlePath;
            _ = Task.Run(() => folder.Scan(() => GetModLibrary(bundleRoot)));
        }
        if (launcherState == LauncherState.Returning && scene is UIWindowScene windowScene)
        {
            var previousWindow = Window;
            Window = launcherWindow!;
            loading = new StartupLoadingController();
            Window.RootViewController = loading;
            Window.WindowLevel = UIWindowLevel.Normal;
            Window.MakeKeyAndVisible();
            if (previousWindow != null && previousWindow != Window) previousWindow.Hidden = true;
            failedHomeVisible = false;
            UIApplication.SharedApplication.IdleTimerDisabled = false;
#if STARDUO_NATIVE_UI
            SetPlayingOrientation(0, Window.Handle);
#endif
            try { ShowLauncher(windowScene); }
            catch (InvalidDataException error) { ShowFailedHome(windowScene, error: error.Message); }
            return;
        }
#if STARDUO_NATIVE_UI
        ApplyOrientation(Window?.Handle??IntPtr.Zero);
#endif
#if PRECOMPILED_PC_CORE
        if (CoreAppDelegate.RunningGame && !failedHomeVisible && launcherState != LauncherState.Settings) PcCompanion.Resume();
#endif
    }

    private string? testProfile;
#if ON_DEVICE_GAME
    private LocalDestination localDestination;
    [DllImport("__Internal",EntryPoint="starduo_lab_play_once")]
    private static extern void ArmDirectStart(int latest);
#endif
    public override void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is not UIWindowScene windowScene) return;
        documentRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        // Device tests can run in the installed app while keeping the player's
        // saves, Mod choices, recovery history and resume checkpoint isolated.
        // Diagnostic checks need the ordinary SMAPI startup callbacks as well as
        // a disposable farm. Keep their profiles separate from maintenance runs.
        testProfile = Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") switch
        {
            "1" when LaunchSettings.IntegrationTest => "StarDuoDeviceValidation",
            "mods" => "StarDuoModValidation",
            "mods-missing" => "StarDuoModDependencyValidation",
            "mods-expansions" => "StarDuoExpansionValidation",
            _ => null
        };
        if (testProfile is not null)
        {
            documentRoot = Path.Combine(NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.CachesDirectory,
                NSSearchPathDomain.User).First().Path!, testProfile);
        }
#if ON_DEVICE_GAME
        OpenDownloadHome(scene, windowScene);
#else
        ActivateRuntime();
        EnterGameHost(scene);
#endif
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void ActivateRuntime()
    {
        _ = CheckpointLaunchOptions();
        HostBackground=GameBackground;
        HostInactive=GameInactive;
        HostActive=GameActive;
        CoreAppDelegate.OnQuit=()=>PcCompanion.Suspend();
        if (Environment.GetEnvironmentVariable("STARDUO_AT_GPU_READS") != "1")
        {
            AppContext.SetData("StarDuo.AtUpload", (Action<Microsoft.Xna.Framework.Graphics.Texture2D, Color[]>)StartSlices.Uploaded);
            AppContext.SetData("StarDuo.AtSlice", (Func<Microsoft.Xna.Framework.Graphics.Texture2D, Rectangle, Color[], bool>)StartSlices.TryCopy);
        }
        if (Environment.GetEnvironmentVariable("STARDUO_MAP_EDITS") != "313")
            AppContext.SetData("StarDuo.MapTexture",
                (Func<Microsoft.Xna.Framework.Graphics.Texture2D, IDisposable?>)Microsoft.Xna.Framework.Graphics.HostedFarmUploads.Begin);
        AppContext.SetData("StarDuo.ToolkitSidecars", (Func<DirectoryInfo, bool>)ToolkitImageScan.HasSidecars);
        AppContext.SetData("StarDuo.ImageOverlay", (Func<Microsoft.Xna.Framework.Graphics.Texture2D, Color[], int, Rectangle, byte, bool>)HostedImageOverlay.Apply);
        #if PRECOMPILED_PC_CORE
        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_WATERFISH") != "1")
            AppContext.SetData("StarDuo.WaterFishCandidates", (Func<object, bool, string?, int, object>)WaterFishCandidates.Select);
        #endif
        AppContext.SetData("StarDuo.LightingMapScan", (Func<object, int, int, ulong, ulong>)LightingMapScan.MixRange);
        AppContext.SetData("StarDuo.FillLightingLayer", (Action<object, int, int, int, object, object, int[], int[]>)LightingMapScan.Populate);
        AppContext.SetData("StarDuo.LightingMemoryHold", (Func<bool>)(() => Microsoft.Xna.Framework.Graphics.HostedWorldBudget.MemoryHold));
        if (Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") == "mods-expansions")
        {
            HostedImageOverlay.Measure = true;
            if (Environment.GetEnvironmentVariable("STARDUO_QA_ORIGINAL_OVERLAY") == "1")
                AppContext.SetData("StarDuo.ImageOverlay", null);
            var visits = new int[5];
            AppContext.SetData("StarDuo.LightingVisits", visits);
            // The isolated expansion route needs evidence of actual hits. Emit one
            // cumulative sample only when a map lookup or eviction took place.
            var corners = new int[3];
            Microsoft.Xna.Framework.Graphics.HostedLightingKernels.TerrainCounters = corners;
            int solves = 0;
            var catalog = new int[3];
            Microsoft.Xna.Framework.Graphics.HostedDynamicShader.CatalogCounters = catalog;
            int previous = -1, cleared = -1, requests = 0;
            HostedFrameMetrics.Completed += () =>
            {
                if (!HostedTimeline.Enabled) return;
                if (solves != corners[0])
                {
                    solves = corners[0];
                    HostedTimeline.Add(HostedTimeline.Kind.LightingCorners, solves, corners[1], corners[2]);
                }
                if (requests != catalog[0])
                {
                    requests = catalog[0];
                    HostedTimeline.Add(HostedTimeline.Kind.LightingCatalog, requests, catalog[1], catalog[2]);
                }
                if (previous == visits[1] && cleared == visits[4]) return;
                previous = visits[1];
                cleared = visits[4];
                HostedTimeline.Add(HostedTimeline.Kind.LightingGround, previous, visits[2], cleared);
            };
        }
    }

    private void EnterGameHost(UIScene scene)
    {
        if (scene is not UIWindowScene windowScene) return;
        var deviceProfile = testProfile;
        if (deviceProfile is not null)
        {
            documentRoot = Path.Combine(NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.CachesDirectory,
                NSSearchPathDomain.User).First().Path!, deviceProfile);
            var reports = Path.Combine(documentRoot, "TestResults");
            Directory.CreateDirectory(reports);
            AppContext.SetData("StarDuo.IsolatedReports", reports);
            // On iOS SpecialFolder.ApplicationData may already be cached before
            // XDG_CONFIG_HOME is set. Keep the game and SMAPI on the same test root.
            string profileData = Path.Combine(documentRoot, "Data");
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", profileData);
            AppContext.SetData("StarDuo.IsolatedAppData", profileData);
#if PRECOMPILED_PC_CORE
            var saves=Path.Combine(documentRoot,"Data","StardewValley","Saves");
            Directory.CreateDirectory(saves);
            MobileCheckpoint.TestSaveRoot=saves+Path.DirectorySeparatorChar;
#if STARDUO_NATIVE_UI
            IsolatedGcTrace.Prepare(reports);
#endif
#endif
            Environment.SetEnvironmentVariable("STARDUO_VALIDATION_DIRECTORY", reports);
            if (Environment.GetEnvironmentVariable("STARDUO_REMOTE_TEST_REPORT") == "documents")
                Environment.SetEnvironmentVariable("STARDUO_REMOTE_TEST_REPORT", Path.Combine(reports, "remote-status.json"));
        }
        diagnostics ??= new ModDiagnostics(Path.Combine(documentRoot, "ModDiagnostics"));
        ExitSubscriber.Listen(diagnostics);
        StarDuo.ModRuntime.FarmCreation.Observe = ObserveFarm;
        report["mode"] = LoadMods ? "smapi-pc-core" : "vanilla-pc-core";
        report["gameplayVerified"] = false;
        report["smapiVerified"] = false;
#if ON_DEVICE_GAME
        report["origin"] = localGame!.Origin;
#else
        report["origin"] = "computer";
#endif
        report["gamePayloadInBundle"] = File.Exists(Path.Combine(NSBundle.MainBundle.BundlePath,"Stardew Valley.dll"));
        report["hostSource"] = NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString") + "-"
            + NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion");
        report["overlayAssembly"]=typeof(HostedImageOverlay).Assembly.GetName().Name;
        report["runtimeStrategy"] = RuntimeProfile.Strategy;
        report["aotProfile"] = RuntimeProfile.Name;
        report["interpreterPolicy"] = Environment.GetEnvironmentVariable("MONO_INTERPRETER_OPTIONS") switch
        {
            "-tiering" => "first-use",
            null or "" => "default",
            _ => "custom"
        };
        report["corlibProbeMs"] = null;
        statusView = new UITextView { Editable = false, Hidden = true };
        loading = new StartupLoadingController();
        loading.Show("正在准备游戏资源…");
        Environment.SetEnvironmentVariable("DM_ROOT", documentRoot);
        string config = deviceProfile is null ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : Path.Combine(documentRoot, "Data");
        string savePath = Path.Combine(config, "StardewValley", "Saves");
        try { savePath = SharedSaveFolder.Prepare(documentRoot, savePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("Stardew Saves: " + error.Message);
        }
        Environment.SetEnvironmentVariable("DM_SAVE", savePath);
        sharedMods ??= new SharedModFolder(documentRoot);
        AppContext.SetSwitch("StarDuo.VirtualKeyboard.Tablet", UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Pad);
        StarDuo.ModRuntime.TabletUiScale.PixelsPerPoint = UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Pad
            ? (float)windowScene.Screen.Scale : 0f;
        NativeLauncher.ConfigurePaths(documentRoot, Environment.GetEnvironmentVariable("DM_SAVE")!);
        Window = new UIWindow(windowScene) { RootViewController = loading };
        ModWebLinks.Configure(() => Window, documentRoot, deviceProfile != null);
        Window.MakeKeyAndVisible();
#if STARDUO_NATIVE_UI
        SetPlayingOrientation(0,Window.Handle);
#endif
        AppDomain.CurrentDomain.UnhandledException += (_, arguments) =>
        {
            if (diagnostics.CreatingFarm) ObserveFarm(arguments.ExceptionObject is OutOfMemoryException ? "oom" : "failed");
            if (!Maintenance) diagnostics.Fail(arguments.ExceptionObject as Exception ?? new Exception(arguments.ExceptionObject.ToString()));
        };
        Save("starting");
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() => Prepare(windowScene));
    }

    private void ShowLauncher(UIWindowScene scene)
    {
        launcherWindow = Window!;
        bool hasRunningGame = !startupFailed && gameWindow is not null;
        var checkpoints = hasRunningGame ? default : CheckpointLaunchOptions(includeFarm: true);
#if ON_DEVICE_GAME
        // Consume the selection once, after validation. If the checkpoint disappeared
        // during local preparation, leave the launcher open for a fresh choice.
        var destination = localDestination;
        localDestination = LocalDestination.Settings;
        if (destination == LocalDestination.Title || (destination == LocalDestination.Latest && checkpoints.LatestUtc.HasValue))
            ArmDirectStart(destination == LocalDestination.Latest ? 1 : 0);
#endif
        if (!NativeLauncher.Show(Window!.RootViewController!, () => RequestGame(scene),
            LauncherModManager, checkpoints, hasRunningGame,
            gameWindow == null && !startupFailed && testProfile == null &&
            Environment.GetEnvironmentVariable("DM_SAVE") == Path.Combine(documentRoot, "Saves")))
            throw new InvalidDataException("安装包内的 Stardew 启动界面缺失或损坏。");
        launcherState = LauncherState.Settings;
        Save("launcher-ready");
    }

    private void InterruptLaunch()
    {
        EndLaunchWatch();
        loading?.Stop();
        launcherState = LauncherState.Returning;
        launchGeneration++;
        queuedPlay = false;
        if (gameWindow is not null)
        {
            HideLoadingWindow();
            gameWindow.Hidden = true;
        }
        if (startupAttempted) diagnostics?.SetLaunchSuspended(true);
    }

    private void RequestGame(UIWindowScene scene)
    {
        if (launcherState != LauncherState.Settings) return;
        if (scene.ActivationState == UISceneActivationState.Background)
        {
            InterruptLaunch();
            return;
        }

        launcherState = LauncherState.Loading;
        playRequested = Stopwatch.GetTimestamp();
        if (!startupFailed && gameWindow is null && testProfile is null)
        {
            ulong farm = ActiveSteamFarm();
            if (farm != 0) ObserveCloudSaves(farm);
        }
        if (startupFailed)
        {
            ShowFailedHome(scene);
            return;
        }
        if (gameWindow is not null)
        {
            loading?.BeginLaunch();
            // MonoGame and SMAPI already own this game instance.
            diagnostics?.SetLaunchSuspended(false);
            if (!Maintenance && diagnostics?.Current is { Healthy: false, Phase: not "failed" })
                launchWatch = new StartupWatch(diagnostics);
#if PRECOMPILED_PC_CORE
            PcCompanion.Resume();
#endif
            KeepLoadingVisible();
            game!.ResetElapsedTime();
            Window = gameWindow;
#if STARDUO_NATIVE_UI
            SetPlayingOrientation(1, gameWindow.Handle);
#endif
            gameWindow.MakeKeyAndVisible();
            return;
        }

        Window!.RootViewController = loading;
        loading?.BeginLaunch();
        loading?.Show("正在准备游戏资源…");
        // Let the earlier resource copy finish before starting a new preparation.
        if (preparing) queuedPlay = true;
        else Prepare(scene, startGame: true);
    }

    private void KeepLoadingVisible()
    {
        if (launcherState != LauncherState.Loading || launcherWindow is null) return;
        // MonoGame's window becomes key while the native progress page stays above it.
        launcherWindow.WindowLevel = UIWindowLevel.Normal + 1;
#if PRECOMPILED_PC_CORE
        if (PcCompanion.IsRestoringCheckpoint)
        {
            loading?.Show("正在恢复上次进度…");
            return;
        }
#endif
        loading?.Show("正在启动游戏…");
    }

    private void HideLoadingWindow()
    {
        loading?.Stop();
        if (launcherWindow is null) return;
        launcherWindow.Hidden = true;
        launcherWindow.WindowLevel = UIWindowLevel.Normal;
    }

    private async void Prepare(UIWindowScene scene,bool startGame=false)
    {
        if (preparing) return;
        preparing = true;
        int generation = launchGeneration;
        try
        {
            string bundleRoot = NSBundle.MainBundle.BundlePath;
            if (!startGame && Directory.Exists(Path.Combine(bundleRoot, BundledSaves.Folder)))
            {
                // Finish before the launcher can enumerate farms. Never follow a failed migration.
                var saves = Path.Combine(documentRoot, "Saves");
                if (Environment.GetEnvironmentVariable("DM_SAVE") == saves)
                    await Task.Run(() => BundledSaves.Install(bundleRoot, saves, documentRoot));
                if (generation != launchGeneration) return;
            }
            var mode = Environment.GetEnvironmentVariable("STARDUO_LIBRARY_MODE")??"launcher";
            if (mode == "launcher" && !startGame)
            {
#if ON_DEVICE_GAME
                if (localDestination == LocalDestination.Configured)
                {
                    // The settings modal already completed the launch transaction.
                    // RequestGame queues the regular preparation until this pass returns.
                    localDestination = LocalDestination.Settings;
                    launcherWindow = Window;
                    launcherState = LauncherState.Settings;
                    RequestGame(scene);
                    return;
                }
#endif
                // A fresh session opens the launcher even when a checkpoint or
                // a recovery request is present. Resolve those after a tap.
                ShowLauncher(scene);
                return;
            }
            if (!startGame) playRequested = Stopwatch.GetTimestamp();
            if (mode != "manager" && loading != null)
            {
                loading.BeginLaunch();
                report["loadingScene"] = loading.Theme;
            }
            var gameRoot=Path.Combine(documentRoot,"Game");
            var bundledRuntime=Path.Combine(NSBundle.MainBundle.BundlePath,"GameRuntime");
            bool needsLibrary = mode=="manager" || (LoadMods && mode is ("1" or "launcher"));
            // Game resources and the writable Mod library have separate roots.
            // A companion-only launch has already returned above.
            Task<(ModLibrary Library, double Milliseconds)>? prepareMods = needsLibrary && (Maintenance || !diagnostics!.RecoveryRequested)
                ? Task.Run(() => {
                    var clock = Stopwatch.StartNew();
                    return (ReadSharedMods(bundleRoot), clock.Elapsed.TotalMilliseconds);
                }) : null;
            // A complete IPA can run vanilla directly from its signed resources.
            // An existing imported Content directory keeps its own installation.
            embeddedGame=!LoadMods && mode!="manager" && !GameResourceInstaller.IsInstalled(gameRoot) &&
                File.Exists(Path.Combine(bundleRoot,"StarDuoFullPackage.json")) && GameResourceInstaller.IsInstalled(bundledRuntime)
                ? bundledRuntime:null;
            if(embeddedGame!=null){report["resourcesInBundle"]=true;Save("resources-ready");}
            else if(Directory.Exists(bundledRuntime))
            {
                string index = Path.Combine(NSBundle.MainBundle.BundlePath, "GameRuntimeManifest.json");
                var updates = new ResourceProgress(value => UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
                {
                    if (generation == launchGeneration && preparing)
                        loading?.Show("正在准备游戏资源…", (double)value.CompletedFiles / Math.Max(1, value.TotalFiles));
                }));
                var install = Task.Run(() => BundledRuntimeInstaller.Install(bundledRuntime,
                    index, gameRoot, Path.Combine(documentRoot, "RuntimeCache", "installed.json"), updates));
                if (prepareMods is not null)
                {
                    if (await Task.WhenAny(install, prepareMods) == install && generation == launchGeneration
                        && install.IsCompletedSuccessfully && !prepareMods.IsCompleted)
                        loading?.Show("正在准备模组…");
                    await Task.WhenAll(install, prepareMods);
                }
                var resources = await install;
                if (generation != launchGeneration) return;
                report["resourcePreparation"] = resources;
                Save("resources-ready");
                if(!GameResourceInstaller.IsInstalled(gameRoot))
                {
                    Window!.RootViewController = new GameSetupController(gameRoot, () =>
                    {
                        if (generation == launchGeneration) Prepare(scene);
                    });
                    Save("resource-import-required");return;
                }
            }
            if (LoadMods && !Maintenance && diagnostics!.RecoveryRequested) { Start(scene, safeMode: true); return; }
            if (needsLibrary)
            {
                if (prepareMods is not null)
                {
                    if (!prepareMods.IsCompleted) loading?.Show("正在准备模组…");
                    var prepared = await prepareMods;
                    if (generation != launchGeneration) return;
                    modLibrary = prepared.Library;
                    report["modPreparationMilliseconds"] = Math.Round(prepared.Milliseconds, 2);
                }
                modLibrary ??= await Task.Run(() => GetModLibrary(bundleRoot));
                if (generation != launchGeneration) return;
                Save("mod-library-ready");
                // A pending report is not a launch request. Begin archives it for
                // Logs & Feedback. An explicit one-shot safe start is handled above.
                if (mode == "manager")
                {
                    Window!.RootViewController = new UINavigationController(new ModLibraryController(modLibrary, () => Start(scene),
                        diagnostics: diagnostics));
                    Save("mod-manager-ready");
                    return;
                }
            }
            Start(scene);
        }
        catch (Exception error)
        {
            if (generation != launchGeneration) return;
            if (!Maintenance)
            {
                if (diagnostics!.Current is null) diagnostics.Begin([], false, LaunchInfo());
                diagnostics.Fail(error);
            }
            Save("failed", error.ToString()); HandleStartupFailure(scene, error: error.Message);
        }
        finally
        {
            preparing = false;
            if (queuedPlay)
            {
                queuedPlay = false;
                Prepare(scene, startGame: true);
            }
        }
    }

    private (DateTime? LatestUtc, string? Location, string? Farm) CheckpointLaunchOptions(bool includeFarm = false)
    {
#if PRECOMPILED_PC_CORE
        return CheckpointIndex.LaunchOptions(documentRoot, includeFarm);
#else
        return default;
#endif
    }
    private UIViewController LauncherModManager(bool feedback)
    {
        // The standalone settings screen is also available before EnterGameHost.
        diagnostics ??= new ModDiagnostics(Path.Combine(documentRoot, "ModDiagnostics"));
        // Available even if the library has not been scanned or a Mod failed.
        if (feedback) return StartupReportController.Feedback(diagnostics!, NativeLauncher.CloseMods);
        string bundleRoot = NSBundle.MainBundle.BundlePath;
        return new UINavigationController(new ModLibraryController(() => ReadSharedMods(bundleRoot),
            NativeLauncher.CloseMods, gameRunning: true, diagnostics: diagnostics,
            allowUpdates: gameWindow is null));
    }

    private ModLibrary ReadSharedMods(string bundleRoot)
    {
        sharedMods?.Scan(() => GetModLibrary(bundleRoot));
        return GetModLibrary(bundleRoot);
    }

    private ModLibrary GetModLibrary(string bundleRoot)
    {
        // An opening sheet and game startup can request the same first-time ZIP imports.
        lock (modLibraryGate)
            return modLibrary ??= PrepareModLibrary(bundleRoot);
    }

    private ModLibrary PrepareModLibrary(string bundleRoot)
    {
        var library = new ModLibrary(Path.Combine(documentRoot, "ModLibrary"), Path.Combine(documentRoot, "Game", "Mods"), filesFolder: Path.Combine(documentRoot, "Mods"));
        string seed = Path.Combine(bundleRoot, "ModSeed.zip");
        if (!File.Exists(seed)) seed = Path.Combine(documentRoot, "ModImports", "OriginalModBundle.zip");
        string seeded = Path.Combine(documentRoot, "ModLibrary", ".seed-imported");
        if (!File.Exists(seeded) && File.Exists(seed))
        {
            if (library.GetStates().Count == 0) { using var archive = File.OpenRead(seed); library.ImportZip(archive); }
            File.WriteAllText(seeded, "1");
        }
        library.InstallBundledFrameworks(bundleRoot);
        string gmcmSeed = Path.Combine(bundleRoot, "ModSeed-GMCM.zip");
        string gmcmMarker = Path.Combine(documentRoot, "ModLibrary", ".gmcm-seeded-1");
        if (!File.Exists(gmcmMarker) && File.Exists(gmcmSeed))
        {
            // A non-capturing lambda here shares the scene's generated delegate
            // cache with GameLocation callbacks. On first open Mono would resolve
            // those game types before the standalone host loaded its assemblies.
            bool installed = false;
            foreach (var state in library.GetStates())
            {
                if (state.Package.UniqueID != "spacechase0.GenericModConfigMenu") continue;
                installed = true;
                break;
            }
            if (!installed)
            { using var archive = File.OpenRead(gmcmSeed); library.ImportZip(archive); }
            File.WriteAllText(gmcmMarker, "1");
        }
        library.InstallBundledCosmetics(bundleRoot);
        return library;
    }

    private void Start(UIWindowScene scene, bool safeMode = false, int? resumeSelection = null, StartupTrial? trial = null)
    {
        if (launcherState == LauncherState.Loading && scene.ActivationState == UISceneActivationState.Background)
        {
            InterruptLaunch();
            return;
        }
        if (startupAttempted) { ShowFailedHome(scene); return; }
        if (safeMode) launcherState = LauncherState.Other;
        bool rotating = false;
#if STARDUO_NATIVE_UI
        var before = Window?.Bounds ?? default;
        SetPlayingOrientation(1,Window?.Handle??IntPtr.Zero);
        rotating = before.Height > before.Width && CoreAppDelegate.LandscapeOnly;
#endif
        gameStarted = Stopwatch.GetTimestamp();
        if (launcherState == LauncherState.Loading) KeepLoadingVisible();
        else
        {
            // Recovery and direct launches bypass RequestGame. Keep their native
            // progress window above the empty game window until its first draw.
            // Do not opt them into the launcher's checkpoint/resume lifecycle.
            if (launcherState == LauncherState.Other && Window?.RootViewController is StartupLoadingController)
            {
                launcherWindow = Window;
                launcherWindow.WindowLevel = UIWindowLevel.Normal + 1;
            }
            loading?.Show("正在启动游戏…");
        }
        StartGameCore(scene, safeMode, trial is null ? resumeSelection : 0, rotating, trial);
    }

    private async void StartGameCore(UIWindowScene scene, bool safeMode, int? resumeSelection, bool rotating, StartupTrial? trial)
    {
        try
        {
            // Let UIKit submit the landscape loading page before synchronous SMAPI
            // work. A denied or delayed rotation must never stall startup.
            if (rotating && LoadMods && Window?.RootViewController is StartupLoadingController page)
            {
                int generation = launchGeneration;
                var start = Stopwatch.GetTimestamp();
                do
                {
                    await Task.Delay(16);
                    if (generation != launchGeneration || Window?.RootViewController != page ||
                        Window.WindowScene != scene || scene.ActivationState == UISceneActivationState.Unattached)
                        return;
                    if (scene.ActivationState == UISceneActivationState.Background)
                    {
                        InterruptLaunch();
                        return;
                    }
                    if (Window.Bounds.Width > Window.Bounds.Height && page.GetTransitionCoordinator() is null)
                        break;
                } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 750);
                report["loadingRotationMs"] = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
            }
            startupAttempted = true;
            Save("game-starting");
            var gameRoot = embeddedGame??Path.Combine(documentRoot, "Game");
            var loadSteps = new Dictionary<string, double>();
            var loadClock = Stopwatch.StartNew();
            void Step(string name) { loadSteps[name] = Math.Round(loadClock.Elapsed.TotalMilliseconds, 2); loadClock.Restart(); }
            report["gameLoadSteps"] = loadSteps;
            bool usesSmapi=LoadMods;
#if PRECOMPILED_PC_CORE
            MobileCheckpoint.StockFarmRestore=!usesSmapi;
            MobileCheckpoint.ResumeSelection=resumeSelection??NativeLauncher.ResumeSelection();
            MobileCheckpoint.HistoryIdToLoad = MobileCheckpoint.ResumeSelection == MobileCheckpoint.HistorySelection
                ? NativeLauncher.SelectedCheckpointId : null;
#endif
            report["mode"]=usesSmapi?"smapi-pc-core":"vanilla-pc-core";
            if(!usesSmapi)report["modPreparationMilliseconds"]=0;
            try { if(usesSmapi)modLibrary ??= new ModLibrary(Path.Combine(documentRoot,"ModLibrary"),Path.Combine(gameRoot,"Mods"),filesFolder: Path.Combine(documentRoot,"Mods")); }
            catch (Exception catalogError) when (safeMode) { report["modCatalogError"] = catalogError.Message; }
            var selected = usesSmapi ? modLibrary?.GetStates().Where(state => state.Package.Enabled && !state.Package.PendingDelete)
                .Select(state => state.Package.UniqueID).ToArray() ?? [] : [];
            if (!Maintenance)
            {
                diagnostics!.Begin(selected, safeMode, LaunchInfo());
                launchWatch = new StartupWatch(diagnostics);
                SampleLaunch("before-activation");
            }
            LaunchSettings.SelectRecovery(safeMode);
            report["recoveryMode"] = safeMode;
            if (usesSmapi && !safeMode && modLibrary is not null)
            {
                var skipped = modLibrary.ApplyBeforeGameStart(trial);
                if (skipped.Length > 0)
                {
                    if (!Maintenance) diagnostics!.RecordStartupSkips(skipped);
                    selected = selected.Except(skipped.Select(m => m.UniqueID), StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
            Step("modActivation");
            loading?.Activated();
            report["selectedModIds"] = selected;
            var gameDll = Path.Combine(gameRoot, "Stardew Valley.dll");
            if (!File.Exists(gameDll)) throw new FileNotFoundException("Game inputs have not been staged into this test container.", gameDll);
#if ON_DEVICE_GAME
            var fingerprint = localGame!.Core;
#else
            var fingerprint = Path.Combine(NSBundle.MainBundle.BundlePath, "CompiledCore.json");
#endif
            if (File.Exists(fingerprint))
            {
                using var expected = JsonDocument.Parse(File.ReadAllText(fingerprint));
                using var input = File.OpenRead(gameDll);
                var actual = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                if (actual != expected.RootElement.GetProperty("preparedSHA256").GetString())
                    throw new InvalidDataException("游戏核心与此版本不匹配，请检查安装包。");
                report["precompiledGameSHA256"] = actual;
            }
            Step("coreVerification");
            loading?.Verified();
            Directory.SetCurrentDirectory(gameRoot);
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                if (name.Name == "MonoGame.Framework") return typeof(Game).Assembly;
                if (name.Name == "SkiaSharp") return typeof(SkiaSharp.SKBitmap).Assembly;
                if (name.Name == "TextCopy") return typeof(TextCopy.ClipboardService).Assembly;
                foreach (var relative in new[] { name.Name + ".dll", Path.Combine("smapi-internal", name.Name + ".dll") })
                {
                    var path = Path.Combine(gameRoot, relative);
                    if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
                }
                return null;
            };
            typeof(TitleContainer).GetProperty("Location", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, gameRoot);
#if ON_DEVICE_GAME
            gameAssembly = VerifiedAssembly(gameDll);
            report["onDeviceAssemblyLoaded"]=true;
#else
            gameAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(gameDll);
#endif
            CoreAppDelegate.RunningGame=true;
            Step("assemblyLoad");
#if PRECOMPILED_CHECKPOINT_XML
            StarDuo.ModRuntime.PreparedXmlSerializers.RegisterCompiledContract(
                static () => new Microsoft.Xml.Serialization.GeneratedAssembly.XmlSerializerContract());
#endif
#if PRECOMPILED_PC_CORE
            if (LaunchSettings.NativeUi)
            {
                var lz4 = NativeLz4Library();
                if (lz4 == IntPtr.Zero) throw new DllNotFoundException("局域网连接所需的压缩接口不可用。");
                NativeLibrary.SetDllImportResolver(gameAssembly, (name, assembly, path) => name == "liblwjgl_lz4" ? lz4 : IntPtr.Zero);
                report["lanCompressionLinked"] = true;
                var codecType = gameAssembly.GetType("StardewValley.Network.Compress.LZ4NetCompression", true)!;
                var codec = Activator.CreateInstance(codecType)!;
                var input = Enumerable.Range(0, 65536).Select(index => (byte)(index / 7 % 251)).ToArray();
                var packed = (byte[])codecType.GetMethod("CompressAbove")!.Invoke(codec, [input, 256])!;
                var unpacked = (byte[])codecType.GetMethod("DecompressBytes")!.Invoke(codec, [packed])!;
                if (!input.SequenceEqual(unpacked)) throw new InvalidDataException("局域网数据的压缩与解压校验失败。");
                report["lanCompressionSelfTest"] = new { inputBytes = input.Length, packedBytes = packed.Length, passed = true };
            }
            Step("lanCodecInitialization");
            // LauncherSettings.apply writes libc after .NET captured its environment.
            // Use the same choice for the game, SMAPI and managed Mod code.
            var selectedLanguage = NativeLauncher.Language;
            Environment.SetEnvironmentVariable("DM_LANG", selectedLanguage);
            var kitchen = NSUserDefaults.StandardUserDefaults.StringForKey("launcher.DM_KITCHEN_STYLE")
                ?? Environment.GetEnvironmentVariable("DM_KITCHEN_STYLE") ?? "auto";
            Environment.SetEnvironmentVariable("DM_KITCHEN_STYLE", kitchen);
            StarDuo.ModRuntime.ProfilePaths.LauncherSelectedLanguage = true;
            report["requestedGameLanguage"] = selectedLanguage;
            StardewValley.LocalizedContentManager.CurrentLanguageCode = selectedLanguage.Split('-')[0] switch
            {
                "ja" => StardewValley.LocalizedContentManager.LanguageCode.ja,
                "fr" => StardewValley.LocalizedContentManager.LanguageCode.fr,
                "de" => StardewValley.LocalizedContentManager.LanguageCode.de,
                "es" => StardewValley.LocalizedContentManager.LanguageCode.es,
                "pt" => StardewValley.LocalizedContentManager.LanguageCode.pt,
                "ru" => StardewValley.LocalizedContentManager.LanguageCode.ru,
                "ko" => StardewValley.LocalizedContentManager.LanguageCode.ko,
                "it" => StardewValley.LocalizedContentManager.LanguageCode.it,
                "zh" => StardewValley.LocalizedContentManager.LanguageCode.zh,
                _ => StardewValley.LocalizedContentManager.LanguageCode.en,
            };
            Step("languageInitialization");
            loading?.CoreLoaded(usesSmapi && !safeMode && selected.Length > 0);
#endif
            report["gameAssembly"] = gameAssembly.FullName;
            report["frameworkAssembly"] = typeof(Game).Assembly.FullName;
            SampleLaunch("game-assembly-loaded", gameAssembly);
            Save("game-assembly-loaded");

            var program = gameAssembly.GetType("StardewValley.Program", throwOnError: true)!;
            program.GetField("releaseBuild", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, true);
            var nullSdkType = gameAssembly.GetType("StardewValley.SDKs.NullSDKHelper");
            if (nullSdkType is not null)
            {
                var sdk = Activator.CreateInstance(nullSdkType);
                var field = program.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .SingleOrDefault(candidate => candidate.FieldType.IsAssignableFrom(nullSdkType));
                if (field is null) throw new MissingFieldException("无法初始化游戏的离线服务。");
                field.SetValue(null, sdk);
                report["sdkImplementation"] = nullSdkType.FullName;
            }
            var runner = gameAssembly.GetType("StardewValley.GameRunner", throwOnError: true)!;
            if (usesSmapi)
            {
                var modsPath = safeMode ? Path.Combine(documentRoot, "ModDiagnostics", "SafeMods", Guid.NewGuid().ToString("N"))
                    : Path.Combine(gameRoot, "Mods");
                Directory.CreateDirectory(modsPath);
                var smapi = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot, "StardewModdingAPI.dll"));
                var core = smapi.GetType("StardewModdingAPI.Framework.SCore", throwOnError: true)!;
                smapiCore = Activator.CreateInstance(core, [modsPath, false, (bool?)false])!;
                core.GetProperty("HostOwnsLifetime")!.SetValue(smapiCore, true);
                if (!safeMode && selected.Length > 0)
                    core.GetProperty("HostStartupScope")?.SetValue(smapiCore,
                        new Func<string, string, IDisposable?>(BeginStartupWork));
#if PRECOMPILED_PC_CORE
#if !MACOS_PC_CORE
                ModConfigNavigation.Diagnostics = diagnostics;
                var renderMenu = smapi.GetType("StardewModdingAPI.Framework.SModHooks")?.GetProperty("HostMenuContent");
                if (renderMenu != null)
                {
                    renderMenu.SetValue(null, new Func<StardewValley.Menus.IClickableMenu,Action,bool>(ModConfigNavigation.RenderMenu));
                    ModConfigNavigation.CanEmbed = true;
                    AppContext.SetData("StarDuo.ModTabLabel", (Func<string,string>)ModMenuTab.SharedLabel);
                }
#endif
                var constants = smapi.GetType("StardewModdingAPI.Constants", throwOnError: true)!;
                constants.GetProperty("HostSaveRoot")?.SetValue(null,
                    (Func<string?>)(() => MobileCheckpoint.SaveRootOverride ?? MobileCheckpoint.TestSaveRoot));
                constants.GetProperty("HostCurrentSaveFolder")?.SetValue(null,
                    (Func<string?>)(() => MobileCheckpoint.CurrentModSaveFolder));
                core.GetProperty("HostCheckpointLoading")?.SetValue(smapiCore,
                    new Func<bool>(() => launcherState == LauncherState.Loading && PcCompanion.IsRestoringCheckpoint));
                MobileCheckpoint.ModStartupReady = core.GetMethod("CanStartHostCheckpoint")?.CreateDelegate<Func<bool>>(smapiCore);
                MobileCheckpoint.NotifyModSaving = core.GetMethod("OnHostCheckpointSaving")?.CreateDelegate<Action>(smapiCore);
                MobileCheckpoint.NotifyModSaved = core.GetMethod("OnHostCheckpointSaved")?.CreateDelegate<Action>(smapiCore);
#endif
                core.GetProperty("HostExitRequested")!.SetValue(smapiCore, new Action<int>(code =>
                {
                    if (code != 0 && !Maintenance)
                    {
                        startupFailed = true;
                        if (diagnostics!.Current?.Phase != "failed") diagnostics.Fail(new Exception("SMAPI exited with code " + code));
                        UIApplication.SharedApplication.BeginInvokeOnMainThread(() => HandleStartupFailure(scene));
                    }
                }));
                if (!Maintenance)
                {
                    core.GetProperty("HostModDiagnostic")!.SetValue(smapiCore, new Action<string,string,string,string>((id, state, reason, details) =>
                    {
                        if (state == "found" && NSThread.IsMain) loading?.Remember(id, details);
                        diagnostics!.Notify(id, state, reason, details);
                        if (state == "ready" && NSThread.IsMain) loading?.Initialized();
                    }));
                    core.GetProperty("HostModLog")!.SetValue(smapiCore, new Action<string,string,string>((id, level, message) =>
                    {
                        diagnostics!.LogError(id, level, message);
                        if (id == "SMAPI" && level == "Critical")
                        { startupFailed = true; diagnostics.Fail(new Exception(message)); }
                    }));
                }
                report["smapiAssembly"] = smapi.FullName;
                SampleLaunch("smapi-constructed", smapi);
                Save("smapi-constructed");
                loading?.Show(safeMode ? "正在恢复启动，本次不加载用户模组…" :
                    selected.Length > 0 ? $"正在加载勾选的 {selected.Length} 个模组和内容包…\n请保持游戏在前台" : "正在启动游戏…");
                launchWatch?.Advance(null);
                loadClock.Restart();
                core.GetMethod("RunInteractively")!.Invoke(smapiCore, null);
                Step("smapiRunAndFirstAssets");
                // HostExitRequested can be raised before RunInteractively unwinds.
                // Do not attach an incomplete game window or replace the original error.
                if (startupFailed)
                {
                    Save("failed", diagnostics?.Current?.Error);
                    HandleStartupFailure(scene);
                    return;
                }
                if (diagnostics?.Current?.ModsReady == true)
                {
                    launchWatch?.Advance(null);
                    SampleLaunch("mods-ready");
                    loading?.Show("正在准备游戏画面…");
                }
                game = core.GetField("Game", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(smapiCore) as Game
                    ?? throw new InvalidOperationException("SMAPI 未能启动游戏，具体原因请查看 SMAPI 日志。");
            }
            else
            {
                game = (Game)Activator.CreateInstance(runner)!;
                runner.GetField("instance", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, game);
                game.Content.RootDirectory = "Content";
                if (!Maintenance) diagnostics!.Notify("", "ready", "", "");
                loading?.Initialized();
            }
            gameWindow = game.Services.GetService(typeof(UIWindow)) as UIWindow
                ?? throw new InvalidOperationException("无法获取 iOS 游戏窗口。");
            gameWindow.WindowScene = scene;
            Window = gameWindow;
#if STARDUO_NATIVE_UI
            ApplyOrientation(gameWindow.Handle);
#endif
            game.Components.Add(new FrameMonitor(game, this));
#if PRECOMPILED_PC_CORE
            GeodePreviewDraw.Install();
            CollectionPageImages.Install(static () =>
            {
                // Leave margin for input, presentation and the current draw.
                int hz = HostedFrameMetrics.RequestedHz;
                if (hz is not (30 or 40 or 60) || HostedFrameMetrics.Thermal != 0 ||
                    Microsoft.Xna.Framework.Graphics.HostedWorldBudget.MemoryHold) return -1;
                double work = HostedFrameMetrics.UpdateMs + HostedFrameMetrics.DrawMs + HostedFrameMetrics.DispatchMs;
                return work < 1000d / hz - 10 ? HostedFrameMetrics.Sequence : -1;
            }, Microsoft.Xna.Framework.Graphics.HostedFarmUploads.BeginIcons);
            StarDuo.ModRuntime.DebrisCapacity.IsPlainMineStone = DebrisInventory.IsPlainMineStone;
            StarDuo.ModRuntime.DebrisCapacity.BindInventory(DebrisInventory.Reject, DebrisInventory.RejectFrom);
            StarDuo.ModRuntime.DebrisCapacity.SingleFarmer = DebrisInventory.SingleFarmer;
            StarDuo.ModRuntime.DebrisCapacity.SingleFarmerAt = DebrisInventory.SingleFarmerAt;
            StarDuo.ModRuntime.DebrisCapacity.BounceAllowed = new DebrisAudio().Allow;
            StarDuo.ModRuntime.DebrisCapacity.ReadCentre = DebrisBounds.TryCentre;
            StarDuo.ModRuntime.DebrisCapacity.ChunkBounds = DebrisBounds.Check;
            StarDuo.ModRuntime.DebrisCapacity.RestingTile = DebrisBounds.TryGetRestingTile;
            if (LaunchSettings.NativeUi)
            {
                ModLibrary OpenLibrary()=>modLibrary??=safeMode
                    ? new ModLibrary(Path.Combine(documentRoot,"ModDiagnostics","SafeLibrary"),Path.Combine(documentRoot,"ModDiagnostics","SafeLibraryMods"))
                    : GetModLibrary(NSBundle.MainBundle.BundlePath);
                game.Components.Add(new PcCompanion(game, new CompanionModLibrary(OpenLibrary, () => Window?.RootViewController, diagnostics!,usesSmapi),
                    () => launcherState == LauncherState.Loading,
                    worldDialogueBubbles: !safeMode && selected.Contains("ACharles.DialogueUnboxed",StringComparer.OrdinalIgnoreCase)));
            }
            var worldReady = smapiCore?.GetType().Assembly.GetType("StardewModdingAPI.Context")?
                .GetProperty("IsWorldReady", BindingFlags.Public | BindingFlags.Static)?.GetMethod?.CreateDelegate<Func<bool>>();
            game.Components.Add(new MapCompatibility(game,
                () => !PcCompanion.IsRestoringCheckpoint && (worldReady?.Invoke() ?? true)));
            if (launcherState == LauncherState.Loading && MobileCheckpoint.ResumeSelection > 0)
                loading?.Show("正在恢复上次进度…");
#endif
            Step("hostPresentation");
            Save("game-constructed");
            if (!usesSmapi) game.Run();
            Save("async-game-started");
        }
        catch (Exception ex)
        {
            startupFailed = true;
            if (!Maintenance) diagnostics!.Fail(ex);
            Save("failed", ex.ToString());
            HandleStartupFailure(scene, error: ex.GetBaseException().Message);
        }
    }

    private void HandleStartupFailure(UIWindowScene scene, string? error = null)
    {
        if (failedHomeVisible || launcherState is LauncherState.Returning or LauncherState.Settings) return;
        if (launcherState == LauncherState.Loading && scene.ActivationState == UISceneActivationState.Background)
        {
            InterruptLaunch();
            return;
        }
        ShowFailedHome(scene, error);
    }

    // Present the regular home only for a failure of THIS launch. The host
    // and SMAPI may already exist, so a retry needs a new process.
    private void ShowFailedHome(UIWindowScene scene, string? error = null)
    {
        EndLaunchWatch();
        if (diagnostics?.CreatingFarm == true) ObserveFarm("failed");
        HideFarmOverlay();
        startupFailed = true;
        if (error != null && diagnostics?.Current?.Phase != "failed")
            Save("failed", error);
        failedHomeVisible = true;
        queuedPlay = false;
#if ON_DEVICE_GAME
        localDestination = LocalDestination.Settings;
#endif
        launcherState = LauncherState.Other;
        HideLoadingWindow();
        var old = Window;
#if ON_DEVICE_GAME
        ShowDownloadFailure(scene);
#else
        Window = new UIWindow(scene) { RootViewController = new UIViewController() };
        ShowLauncher(scene);
#endif
        Window.MakeKeyAndVisible();
        if (old != null) old.Hidden = true;
        UIApplication.SharedApplication.IdleTimerDisabled = false;
#if STARDUO_NATIVE_UI
        SetPlayingOrientation(0,Window.Handle);
#endif
    }

#if PRECOMPILED_PC_CORE
    [DllImport("__Internal", EntryPoint="starduo_lz4_library")]
    private static extern IntPtr NativeLz4Library();
    // The iOS linker exports __Internal imports discovered in host metadata.
    // Keep the original game's three dynamically resolved names in that set.
    [DllImport("__Internal", EntryPoint="Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound")]
    private static extern int NativeLz4Bound(IntPtr environment, IntPtr type, int size);
    [DllImport("__Internal", EntryPoint="Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default")]
    private static extern int NativeLz4Compress(IntPtr environment, IntPtr type, byte[] source, IntPtr destination, int size, int capacity);
    [DllImport("__Internal", EntryPoint="Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe")]
    private static extern int NativeLz4Decompress(IntPtr environment, IntPtr type, IntPtr source, [Out] byte[] destination, int size, int capacity);
#endif

    // Only the shared product model (e.g. iPhone14,8), never the user-assigned
    // name, serial number or vendor identifier.
    [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "sysctlbyname")]
    private static extern unsafe int ReadModel(string name, byte* result, ref nuint length, IntPtr value, nuint size);

    private static unsafe string DeviceClass()
    {
        if (Environment.GetEnvironmentVariable("SIMULATOR_MODEL_IDENTIFIER") is { Length: > 0 } simulated)
            return "Simulator " + simulated;
        try
        {
            byte* bytes = stackalloc byte[64];
            nuint length = 64;
            if (ReadModel("hw.machine", bytes, ref length, IntPtr.Zero, 0) == 0 && length > 1 && length <= 64)
                return System.Text.Encoding.ASCII.GetString(bytes, (int)length - 1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return "";
    }

    private LaunchEnvironment? LaunchInfo()
    {
        try
        {
            string Value(string key) => NSBundle.MainBundle.ObjectForInfoDictionary(key)?.ToString() ?? "";
            return new(Value("CFBundleShortVersionString"), Value("CFBundleVersion"),
                UIDevice.CurrentDevice.SystemVersion, RuntimeProfile.Strategy, RuntimeProfile.Name, LoadMods)
            {
                Hardware = DeviceClass(),
                InvalidBundles = modLibrary?.InvalidBundleIds
            };
        }
        catch { return null; } // Diagnostics must never prevent launch.
    }

#if PRECOMPILED_PC_CORE
    private static readonly bool OriginalLoadMemory =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_LOAD_MEMORY") == "1";

    private void FinishMapPreload()
    {
        if (OriginalLoadMemory || Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_PRELOAD") == "1" ||
            diagnostics?.CreatingFarm != false ||
            diagnostics.Current is not { ModsReady: true, SafeMode: false, Mods.Length: > 0 })
            return;

        long left;
        try { left = (long)FarmAvailableBytes(); }
        catch (EntryPointNotFoundException) { return; }
        if (pressure.PreloadCollection(Environment.TickCount64, GC.GetTotalMemory(false), left))
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
    }

    private void FinishFirstExit(bool beforeDraw)
    {
        if (!pressure.ExitPending) return;
        if (StardewValley.Game1.gameMode != 3 || StardewValley.Game1.IsMultiplayer ||
            StardewValley.Game1.currentLocation?.Name != "Farm" || StardewValley.Game1.currentLoader != null ||
            StardewValley.SaveGame.IsProcessing || PcCompanion.IsRestoringCheckpoint)
        {
            pressure.CancelRefresh();
            return;
        }
        long left;
        try { left = (long)FarmAvailableBytes(); }
        catch (EntryPointNotFoundException) { left = 0; }
        if (beforeDraw && MapMemoryPressure.CanDelayExit(left) &&
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_EXIT_TIMING") != "1") return;
        if (!pressure.FirstExitCollection(Environment.TickCount64, GC.GetTotalMemory(false),
            GC.CollectionCount(GC.MaxGeneration), GC.GetTotalAllocatedBytes(false), left)) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
        NoteTravel("gc");
    }

    private bool TrackRefresh(bool ordinaryLoad = false, bool afterSave = false)
    {
        if (OriginalLoadMemory || StardewValley.Game1.IsMultiplayer ||
            diagnostics?.Current is not { ModsReady: true, SafeMode: false, Mods.Length: > 0 })
            return false;
        pressure.Refreshing(GC.GetTotalMemory(false), GC.CollectionCount(GC.MaxGeneration),
            GC.GetTotalAllocatedBytes(false), ordinaryLoad, afterSave);
        return true;
    }
#endif

    // SMAPI loads many assemblies in one UIKit callback and raises GameLaunched
    // in a second one. Drain native temporaries between mods, on the same thread.
    // Never pump a nested event loop or change the dispatch order.
    private IDisposable? BeginStartupWork(string stage, string id)
    {
        if (!NSThread.IsMain || startupFailed) return null;
#if PRECOMPILED_PC_CORE
        if (stage == "farm-preloaded")
        {
            FinishMapPreload();
            return null;
        }
        if (stage is "farm-arrival" or "farm-before-draw")
        {
            FinishFirstExit(stage == "farm-before-draw");
            return null;
        }
#endif
        if (stage == "farm-refresh")
        {
            ObserveFarm("refresh");
            return diagnostics?.CreatingFarm == true && Volatile.Read(ref farmPhase) == 4
                ? FarmRefresh.Open(diagnostics) : null;
        }
        if (stage == "farm-ready")
        {
#if PRECOMPILED_PC_CORE
            // Ordinary solo loads can also run a large batch of synchronous
            // edits. Keep the creation diagnostics and its windows separate.
            if (diagnostics?.CreatingFarm == false && TrackRefresh(ordinaryLoad: !PcCompanion.IsRestoringCheckpoint &&
                Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_FIRST_EXIT") != "1"))
            {
                RememberOvernightMaps(loading: true);
                if (nightMaps != null) nightDraws = 8;
                return FarmRefresh.Open(null);
            }
#endif
            return diagnostics?.AwaitingFarmReady == true && Volatile.Read(ref farmPhase) == 4
                ? FarmRefresh.Open(diagnostics) : null;
        }
#if PRECOMPILED_PC_CORE
        if (stage == "night-save")
        {
            ReleaseMapCaches();
            RememberOvernightMaps();
            SaveBuffer.Begin(nightMaps != null && !OriginalLoadMemory && !PcCompanion.IsRestoringCheckpoint &&
                !StardewValley.SaveGame.IsProcessing && StardewValley.Game1.currentLoader == null &&
                diagnostics?.Current is { ModsReady: true, SafeMode: false, Mods.Length: > 0 });
            pressure.Saving(GC.GetTotalMemory(false), GC.CollectionCount(GC.MaxGeneration));
            return null;
        }
        if (stage == "night-refresh")
        {
            Action<NightEdits>? checkEdits = null;
#if STARDUO_NATIVE_UI && !MACOS_PC_CORE && !WINDOWS_DESKTOP
            if (nightMaps != null && !OriginalLoadMemory && !PcCompanion.IsRestoringCheckpoint &&
                diagnostics?.Current is { ModsReady: true, SafeMode: false, Mods.Length: > 0 })
            {
                OfflineChanges.AfterSave();
                if (!OriginalNightEdits) checkEdits = CheckNightEdits;
            }
#endif
            TrackRefresh(afterSave: nightMaps != null && !PcCompanion.IsRestoringCheckpoint &&
                Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_MORNING_PRESSURE") != "1");
            CheckPressure(Environment.TickCount64, false, false, saved: true, saveReservation: SaveBuffer.End());
            if (nightMaps != null) nightDraws = 8;
            return FarmRefresh.Open(null, checkEdits);
        }
#endif
        if (stage == "farm-event") return FarmRefresh.Handler(id);
        return new StartupWorkScope(this, Maintenance ? null : diagnostics,
            new LaunchWork(stage, id, startupClock.ElapsedMilliseconds), report);
    }

    private sealed class StartupWorkScope : IDisposable
    {
        private readonly NSAutoreleasePool pool = new();
        private readonly long start = Stopwatch.GetTimestamp();
        private readonly ModDiagnostics? diagnostics;
        private readonly LaunchWork work;
        private readonly CoreSceneDelegate owner;

        private readonly StartSlices? slices;
        private readonly Dictionary<string, object?> report;

        internal StartupWorkScope(CoreSceneDelegate owner, ModDiagnostics? diagnostics, LaunchWork work, Dictionary<string, object?> report)
        {
            this.report = report;
            if (work is { Stage: "launched", Id: "PeacefulEnd.AlternativeTextures" })
                slices = StartSlices.Begin();
            this.diagnostics = diagnostics;
            this.work = work;
            this.owner = owner;
            Record(null);
            if (owner.launchWatch != null && diagnostics?.Current is { } record)
            {
                owner.launchWatch.Advance(work);
                owner.loading?.BeginItem(work, record);
            }
        }

        [DllImport("__Internal", EntryPoint = "os_proc_available_memory")]
        private static extern nuint AvailableBytes();

        private void Record(long? ms)
        {
            if (diagnostics == null) return;
            try
            {
                nuint bytes = AvailableBytes();
                diagnostics.NoteStartupWork(work, ms, bytes == 0 ? null : (long)(bytes / 1048576));
            }
            catch { } // A missing sample must never cause a mod load failure.
        }

        public void Dispose()
        {
            slices?.Dispose();
            pool.Dispose();
            long ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (slices != null)
            {
                report["atSliceCopies"] = slices.Copies;
                report["atSliceMisses"] = slices.Misses;
                report["atSlicePixels"] = slices.CopiedPixels;
                report["atLaunchMs"] = ms;
            }
            Record(ms);
            if (owner.launchWatch != null)
            {
                owner.launchWatch.Advance(null);
                // Never leave a completed callback named as the current operation.
                owner.loading?.EndItem(work);
            }
        }
    }

    private void SampleLaunch(string stage, Assembly? assembly = null)
    {
        if (diagnostics?.Current is not { Healthy: false, Phase: not "failed" }) return;
        try
        {
            long resident = -1;
#if STARDUO_NATIVE_UI
            resident = PerformanceRecorder.ResidentBytes();
#endif
            diagnostics.NoteLaunchSample(new(stage, startupClock.ElapsedMilliseconds,
                resident > 0 ? resident / (1024 * 1024) : null, NSProcessInfo.ProcessInfo.ThermalState.ToString())
                { AssemblyVersion = assembly?.GetName().Version?.ToString() });
        }
        catch { } // Optional metadata, including on older native hosts.
    }

    private void Save(string stage, string? error = null, bool compact = false)
    {
        if (stage is "game-constructed" or "async-game-started")
            SampleLaunch(stage);
        if (stage != "drawing" && stage != (report.GetValueOrDefault("stage") as string))
            startupPhases.Add(new { stage, milliseconds = Math.Round(startupClock.Elapsed.TotalMilliseconds, 2) });
        report["startupPhases"] = startupPhases;
        report["stage"] = stage;
        report["timestampUtc"] = DateTime.UtcNow.ToString("O");
        if (error is not null) report["error"] = error;
        bool periodic = stage == "drawing" && error is null;
        var values = new Dictionary<string,object?>(report) { ["startupPhases"] = startupPhases.ToArray() };
        // These two dictionaries accumulate stopwatch readings on the game thread.
        // Other entries are scalars, immutable records, or published arrays.
        foreach (var key in new[] { "gameLoadSteps", "resumeLoadSteps" })
            if (values.GetValueOrDefault(key) is IReadOnlyDictionary<string,double> steps)
                values[key] = new Dictionary<string,double>(steps);
        var snapshot = new StatusWrite(compact, Interlocked.Increment(ref statusVersion), Path.Combine(documentRoot,"pc-core-status.json"),values);
        if (periodic)
        {
            drawingStatus ??= new LatestBackgroundWrite<StatusWrite>(item => WriteStatus(item));
            drawingStatus.Publish(snapshot);
            return;
        }
        // Recovery and failure diagnostics must be on disk even if launch ends here.
        // A failed optional status write must not escape the scene delegate or
        // recursively break Save("failed") before recovery can be presented.
        string json;
        try { json = WriteStatus(snapshot); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"[Stardew status] {failure.GetType().Name}");
            return;
        }
        Console.WriteLine(json);
        if (statusView is not null) statusView.Text = json;
    }

    private string WriteStatus(StatusWrite snapshot)
    {
        string json = JsonSerializer.Serialize(snapshot.Values,snapshot.Compact ? null : StatusJson);
        Directory.CreateDirectory(Path.GetDirectoryName(snapshot.Path)!);
        string temporary = snapshot.Path + "." + snapshot.Version + ".tmp";
        try
        {
            File.WriteAllText(temporary,json);
            lock (statusCommit)
            {
                // A late regular update must not replace a newer failure record.
                if (snapshot.Version > committedVersion)
                {
                    File.Move(temporary,snapshot.Path,true);
                    committedVersion = snapshot.Version;
                }
            }
        }
        finally { File.Delete(temporary); }
        return json;
    }

    [DllImport("__Internal", EntryPoint="starduo_native_fps")]
    private static extern void NativeFramesPerSecond(double frames);

    private sealed class FrameMonitor : DrawableGameComponent
    {
        private readonly CoreSceneDelegate owner;
        private int draws;
        private bool recordedPlayable;
        private long lastReport = Stopwatch.GetTimestamp();
        private int lastReportDraws;
        private long lastStatusWrite;
        private readonly bool compactStatus = NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.CompactStatus")
            || Environment.GetEnvironmentVariable("STARDUO_COMPACT_STATUS") == "1";
        private readonly PerformanceRecorder performance;
#if PRECOMPILED_PC_CORE
        private int? titleGeneration;

        private void FinishStartup()
        {
            if (!Game.IsActive || owner.launcherState != LauncherState.Other || owner.startupFailed ||
                owner.diagnostics?.Current is not { Healthy: true, ModsReady: true, SafeMode: false, Mods.Length: > 0 } ||
                PcCompanion.WaitingForStartupResume || MobileWorld.Ready || StardewValley.SaveGame.IsProcessing ||
                StardewValley.Game1.currentLoader != null ||
                StardewValley.Game1.activeClickableMenu is not StardewValley.Menus.TitleMenu ||
                StardewValley.Menus.TitleMenu.subMenu != null)
                return;

            // Leave the first draw and initial title asset loads alone. Only
            // discard rebuildable host copies, never Mod textures or content.
            if (draws == 10)
            {
                Microsoft.Xna.Framework.Graphics.HostedDynamicShader.ReleaseLightingSheets();
                titleGeneration = GC.CollectionCount(GC.MaxGeneration);
            }
            else if (pressure.TitleCollection(Environment.TickCount64, titleGeneration,
                GC.CollectionCount(GC.MaxGeneration), GC.GetTotalMemory(false)))
            {
                long start = Stopwatch.GetTimestamp();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
                if (HostedTimeline.Enabled)
                    owner.report["titleCollectionRequestMs"] = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
            }
        }
#endif
        public FrameMonitor(Game game, CoreSceneDelegate owner) : base(game) { this.owner = owner; performance = new(owner.documentRoot); }
        public override void Draw(GameTime gameTime)
        {
            draws++;
#if PRECOMPILED_PC_CORE
            FarmRefresh.FinishConfigSave();
            if (draws is 10 or 30) FinishStartup();
            if (owner.nightDraws > 0) owner.RetireOvernightMaps();
            if (pressure.RefreshPending && owner.nightDraws == 0)
            {
                // The callbacks have unwound and the display has had a
                // chance to retire replaced maps, even on the first day.
                if (StardewValley.Game1.gameMode != 3 || StardewValley.Game1.IsMultiplayer ||
                    StardewValley.SaveGame.IsProcessing || StardewValley.Game1.currentLoader != null)
                    pressure.CancelRefresh();
                else if (CheckPressure(Environment.TickCount64, false, false, refreshed: true))
                    owner.NoteTravel("gc");
            }
            bool warp = owner.ObserveTravel(out bool arrived);
            if (warp) ReleaseMapCaches();
            if (arrived && !OriginalLoadMemory && owner.nightDraws == 0 && owner.nightMaps != null)
                owner.RetireOvernightMaps(arrival: true);
            bool entering = pressure.Entering(StardewValley.Game1.locationRequest != null ||
                StardewValley.Game1.fadeToBlack ||
                (owner.diagnostics?.CreatingFarm == true && Volatile.Read(ref owner.farmPhase) >= 4));
            if (warp || arrived || entering || StardewValley.Game1.gameMode == 3)
            {
                long now = Environment.TickCount64;
                if (pressure.Sample(now, warp || arrived || entering) && CheckPressure(now, false, warp))
                    owner.NoteTravel("gc");
            }
#endif
            if (owner.diagnostics?.CreatingFarm == true || owner.farmOverlay != null)
                owner.ObserveFarmDraw();
            if (draws == 1)
            {
                owner.EndLaunchWatch();
                owner.loading?.FirstDraw();
                owner.SampleLaunch("first-draw");
            }
            if (draws == 1 && owner.launcherState == LauncherState.Other)
                owner.HideLoadingWindow();
            if (draws == 2 && HostedTimeline.Enabled) RuntimeProfile.StartProbe();
            if (RuntimeProfile.ProbeMilliseconds is double probe && owner.report["corlibProbeMs"] is null)
                owner.report["corlibProbeMs"] = probe;
            if (owner.launcherState == LauncherState.Loading)
            {
#if PRECOMPILED_PC_CORE
                if (PcCompanion.WaitingForStartupResume)
                {
                    if (draws == 1) owner.loading?.Show("正在恢复上次进度…");
                }
                else
#endif
                {
                    owner.launcherState = LauncherState.Other;
                    owner.HideLoadingWindow();
                }
            }
            if (draws == 1)
            {
                owner.report["firstFrameMilliseconds"] = Math.Round(owner.startupClock.Elapsed.TotalMilliseconds, 2);
                owner.report["gameStartToFirstFrameMilliseconds"] = Math.Round(Stopwatch.GetElapsedTime(owner.gameStarted).TotalMilliseconds, 2);
            }
#if PRECOMPILED_PC_CORE
            GeodePreviewDraw.EndFrame();
            var location = StardewValley.Game1.currentLocation;
            string phase = !MobileWorld.Ready ? "loading" :
                StardewValley.Game1.fadeToBlack || StardewValley.Game1.locationRequest != null ? "transition" :
                StardewValley.Game1.activeClickableMenu != null ? "menu" : StardewValley.Game1.eventUp ? "event" :
                location.IsOutdoors ? "outdoor-world" : "indoor-world";
            Microsoft.Xna.Framework.HostedFrameMetrics.SetScene(location, phase);
            performance.Scene(location?.Name, location is StardewValley.Locations.MineShaft mine ? mine.mineLevel : 0);
            performance.Sample(PcCompanion.LastTapToMoveMilliseconds);
#else
            performance.Sample();
#endif
            bool justPlayable = false;
#if PRECOMPILED_PC_CORE
            if (!recordedPlayable && PcCompanion.FarmerCanMove)
            {
                justPlayable = recordedPlayable = true;
                owner.report["gameLanguageAtControl"] = StardewValley.LocalizedContentManager.CurrentLanguageCode.ToString();
                double elapsed = NativeLauncher.PlayElapsedMilliseconds();
                if(elapsed<0)elapsed=Stopwatch.GetElapsedTime(owner.playRequested).TotalMilliseconds;
                owner.report["playToControlMilliseconds"] = Math.Round(elapsed, 2);
                if(PcCompanion.ResumeLoadSteps is { Count:>0 } resume)
                    owner.report["resumeLoadSteps"] = resume;
                if(PcCompanion.ResumeOutcome is { } outcome)
                    owner.report["resume"] = outcome;
            }
#endif
            if (HostedImageOverlay.Measure && (draws == 1 || justPlayable))
            {
                var sample = HostedImageOverlay.Snapshot();
                if (draws == 1) owner.report["overlayAtFirstFrame"] = sample;
                if (justPlayable)
                {
                    owner.report["overlayAtControl"] = sample;
                    owner.report["scheduleSearches"] = StarDuo.ModRuntime.ScheduleQueueMetrics.Searches;
                    owner.report["scheduleQueueEnabled"] = StarDuo.ModRuntime.ScheduleQueueMetrics.Enabled;
#if PRECOMPILED_PC_CORE
                    // Opt-in, isolated save only, after the timed load. Never export dialogue.
                    if (Environment.GetEnvironmentVariable("STARDUO_QA_LANGUAGE") == "1")
                    {
                        foreach (string key in new[] { "Characters/Dialogue/Abigail", "Data/Events/Town", "Data/Events/Farm" })
                        {
                            try
                            {
                                var data = StardewValley.Game1.content.Load<Dictionary<string, string>>(key);
                                owner.report["languageCheck:" + key] = new {
                                    entries = data.Count,
                                    latin = data.Values.Count(v => v?.Any(char.IsAsciiLetter) == true),
                                    han = data.Values.Count(v => v?.Any(c => c is >= '一' and <= '鿿') == true)
                                };
                            }
                            catch (Exception ex) { owner.report["languageCheck:" + key] = ex.GetType().Name; }
                        }
                    }
#endif
                }
            }
            if (draws == 1 || justPlayable || draws % 120 == 0)
            {
                var now = Stopwatch.GetTimestamp();
                if (draws > 1)
                    owner.report["recentFramesPerSecond"] = Math.Round((draws - lastReportDraws) / Stopwatch.GetElapsedTime(lastReport, now).TotalSeconds, 2);
                if (draws > 1 && LaunchSettings.NativeUi)
                    NativeFramesPerSecond((double)owner.report["recentFramesPerSecond"]!);
                lastReport = now;
                lastReportDraws = draws;
            }
            long statusNow = Stopwatch.GetTimestamp();
            if (draws == 1 || justPlayable || (compactStatus ? Stopwatch.GetElapsedTime(lastStatusWrite,statusNow).TotalSeconds >= 10 : draws % 120 == 0))
            {
                lastStatusWrite = statusNow;
                owner.report["draws"] = draws;
                var game1 = owner.gameAssembly?.GetType("StardewValley.Game1");
                var menu = game1?.GetField("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                    ?? game1?.GetProperty("activeClickableMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                owner.report["activeMenu"] = menu?.GetType().FullName;
                owner.report["gameIsActive"] = Game.IsActive;
                owner.report["targetFrameMilliseconds"] = Game.TargetElapsedTime.TotalMilliseconds;
                if (owner.smapiCore is not null)
                {
                    var context = owner.smapiCore.GetType().Assembly.GetType("StardewModdingAPI.Context");
                    owner.report["smapiVerified"] = context?.GetProperty("IsGameLaunched", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as bool? == true;
                    owner.report["worldReady"] = context?.GetProperty("IsWorldReady", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as bool? == true;
                    if (!Maintenance && !owner.startupFailed && owner.report["smapiVerified"] is true)
                        owner.diagnostics!.MarkHealthy();
                }
                else {
#if PRECOMPILED_PC_CORE
                    owner.report["worldReady"]=MobileWorld.Ready;
#endif
                    if (!Maintenance && !owner.startupFailed) owner.diagnostics!.MarkHealthy();
                }
                owner.report["modDiagnostics"] = owner.diagnostics?.Current;
                owner.Save("drawing",compact:compactStatus);
            }
            base.Draw(gameTime);
        }
    }

    private sealed class ResourceProgress(Action<BundledRuntimeInstaller.Progress> update) : IProgress<BundledRuntimeInstaller.Progress>
    {
        private long last;
        public void Report(BundledRuntimeInstaller.Progress value)
        {
            long now = Stopwatch.GetTimestamp();
            if (value.CompletedFiles != value.TotalFiles && last != 0 && Stopwatch.GetElapsedTime(last, now).TotalMilliseconds < 100) return;
            last = now; update(value);
        }
    }
}
