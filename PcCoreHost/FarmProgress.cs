using System.Runtime.InteropServices;
using Foundation;
using UIKit;

public sealed partial class CoreSceneDelegate
{
    private UIWindow? farmOverlay;
    private int farmPhase, shownPhase;
    private int farmDraws, visibleFarmDraws;
    private long overlaySince;
    private bool skipIntro;

    [DllImport("__Internal", EntryPoint = "os_proc_available_memory")]
    private static extern nuint FarmAvailableBytes();

    private static readonly MapMemoryPressure pressure = new();

#if PRECOMPILED_PC_CORE
    private static readonly bool OriginalTravel =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_TRAVEL_PRESSURE") == "1";
    private static readonly bool OriginalSavePressure =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SAVE_PRESSURE") == "1";

#if STARDUO_NATIVE_UI && !MACOS_PC_CORE && !WINDOWS_DESKTOP
    private static readonly bool OriginalNightEdits =
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_NIGHT_EDITS") == "1";

    private static void CheckNightEdits(NightEdits edits)
    {
        if (!pressure.CanCheckEdits(Environment.TickCount64) ||
            !StardewValley.Game1.IsOnMainThread() || StardewValley.Game1.gameMode != 3 ||
            StardewValley.Game1.multiplayerMode != StardewValley.Game1.singlePlayer ||
            StardewValley.Game1.IsMultiplayer || StardewValley.Game1.server != null || StardewValley.Game1.client != null ||
            StardewValley.GameRunner.instance?.gameInstances.Count != 1 || StardewValley.SaveGame.IsProcessing ||
            StardewValley.Game1.currentLoader != null || PcCompanion.IsRestoringCheckpoint) return;
        long left;
        try { left = (long)FarmAvailableBytes(); }
        catch (EntryPointNotFoundException) { return; }
        if (!edits.Allow(GC.GetTotalMemory(false), left)) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
        pressure.CompletedEdit(GC.GetTotalAllocatedBytes(false), GC.CollectionCount(GC.MaxGeneration));
    }
#endif

    private static void ReleaseMapCaches()
    {
        // Retire only host-owned products. Leave the game's map, content
        // managers, shared tilesheets and Mod texture handles intact.
        Microsoft.Xna.Framework.Graphics.HostedDynamicShader.ReleaseMapRows();
        Microsoft.Xna.Framework.Graphics.HostedRoofMesh.ReleaseMapRoofs();
        MobileCamera.ReleaseSpare();
    }

    internal static bool RelievePressure(bool warning) =>
        CheckPressure(Environment.TickCount64, warning, false);

    private static bool CheckPressure(long now, bool warning, bool warp, bool saved = false, bool refreshed = false,
        int saveReservation = 0)
    {
        long? left = null;
        if (!warning)
        {
            try { left = (long)FarmAvailableBytes(); }
            catch (EntryPointNotFoundException) { }
        }
        if (pressure.Trim(now, left, warning))
        {
            if (!warp) ReleaseMapCaches();
            if (!warning)
            {
                // UIApplication already does both on an explicit warning.
                Microsoft.Xna.Framework.Graphics.HostedWorldBudget.MemoryWarning();
                Microsoft.Xna.Framework.Graphics.HostedDynamicShader.ReleaseLightingSheets();
            }
        }
        if (!warning && !warp && !saved && !refreshed && !MapMemoryPressure.Low(left)) return false;

        // Request a non-blocking major cycle. No finalizer wait, compacting
        // collection, content invalidation or work on a save worker.
        if (!pressure.ShouldCollect(now, GC.GetTotalMemory(false), left, warning,
            warp, GC.CollectionCount(GC.MaxGeneration), saved,
            refreshAllocated: refreshed ? GC.GetTotalAllocatedBytes(false) : null,
            soloTravel: warp && !OriginalTravel && !OriginalLoadMemory && StardewValley.Game1.gameMode == 3 &&
                !StardewValley.Game1.IsMultiplayer && !StardewValley.SaveGame.IsProcessing &&
                StardewValley.Game1.currentLoader == null && !PcCompanion.IsRestoringCheckpoint,
            splitSave: saved && !OriginalSavePressure && !StardewValley.SaveGame.IsProcessing &&
                StardewValley.Game1.currentLoader == null, saveReservation: saveReservation)) return false;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
        return true;
    }

    private string? lastDrawnMap, pendingMap;

    // Keep only names, never the locations or their content managers.
    private bool ObserveTravel(out bool arrived)
    {
        arrived = false;
        if (!MobileWorld.Ready) return false;
        var request = StardewValley.Game1.locationRequest;
        if (request != null)
        {
            if (request.Name != pendingMap)
            {
                pendingMap = request.Name;
                NoteTravel("request");
                return true;
            }
            return false;
        }
        if (StardewValley.Game1.fadeToBlack || StardewValley.Game1.fadeIn ||
            StardewValley.Game1.fadeToBlackAlpha > .01f) return false;
        string? here = StardewValley.Game1.currentLocation?.Name;
        if (here == null || (here == lastDrawnMap && pendingMap == null)) return false;
        // An instantaneous warp can finish between draws.
        bool missedRequest = pendingMap == null && lastDrawnMap != null;
        pendingMap = null;
        lastDrawnMap = here;
        arrived = true;
        NoteTravel("draw");
        return missedRequest;
    }

    internal void NoteTravel(string kind)
    {
        try
        {
            if (diagnostics?.Current?.Healthy != true) return;
            long? rss = null, available = null;
#if STARDUO_NATIVE_UI
            try
            {
                rss = PerformanceRecorder.ResidentBytes() / 1048576;
                available = (long)(FarmAvailableBytes() / 1048576);
            }
            catch (EntryPointNotFoundException) { }
#endif
            diagnostics.RecordTravel(kind, lastDrawnMap, pendingMap, rss, available, GC.GetTotalMemory(false) / 1048576);
        }
        catch { /* Diagnostics must not interfere with the map or a memory warning. */ }
    }
#endif

    private void ObserveFarm(string step)
    {
        try
        {
            var log = diagnostics;
            if (log == null || (step is not ("confirm" or "intro") && !log.CreatingFarm)) return;
            long? resident = null, available = null;
#if STARDUO_NATIVE_UI
            try
            {
                resident = PerformanceRecorder.ResidentBytes() / 1048576;
                available = (long)(FarmAvailableBytes() / 1048576);
            }
            catch { /* A missing metric must not drop the checkpoint. */ }
#endif
            if (!log.RecordCreation(step, resident, available)) return;
            if (step is "confirm" or "intro")
            {
                Volatile.Write(ref farmPhase, 0);
                skipIntro = step == "confirm";
                farmDraws = visibleFarmDraws = 0;
                if (NSThread.IsMain) { HideFarmOverlay(); shownPhase = 0; }
                return;
            }
            int phase = step switch { "maps" => 1, "day" => 2, "save" => 3, "refresh" => 4, _ => 0 };
            if (phase == 0) return;
            // NewDay can run on a worker. Preserve the newest checkpoint
            // there, then reconcile on the next main-thread draw.
            Volatile.Write(ref farmPhase, phase);
            if (NSThread.IsMain && (skipIntro || phase > 1)) ShowFarmOverlay(phase);
        }
        catch { /* Diagnostics and presentation are best effort. */ }
    }

    private void ShowFarmOverlay(int phase)
    {
        try
        {
            if ((gameWindow ?? Window)?.WindowScene is not { } scene ||
                UIApplication.SharedApplication.ApplicationState != UIApplicationState.Active) return;
            // Never take keyboard focus or put a modal dialog over the game.
            farmOverlay ??= new UIWindow(scene) {
                WindowLevel = UIWindowLevel.Alert - 1, UserInteractionEnabled = false,
                RootViewController = new FarmLoadingController()
            };
            if (shownPhase != phase) overlaySince = Environment.TickCount64;
            shownPhase = phase;
            farmOverlay.Hidden = false;
            ((FarmLoadingController)farmOverlay.RootViewController!).ShowStage(phase);
        }
        catch { HideFarmOverlay(); }
    }

    private void HideFarmOverlay()
    {
        if (farmOverlay == null) return;
        farmOverlay.Hidden = true;
        farmOverlay.Dispose();
        farmOverlay = null;
    }

    private void ObserveFarmDraw()
    {
#if PRECOMPILED_PC_CORE
        if (diagnostics?.CreatingFarm == true)
        {
            var menu = StardewValley.Game1.activeClickableMenu;
            bool playingIntro = StardewValley.Game1.currentMinigame != null;
            bool saving = menu is StardewValley.Menus.SaveGameMenu;
            int phase = Volatile.Read(ref farmPhase);
            bool loadingMap = phase >= 1, saved = phase >= 3;
            if (loadingMap && ++farmDraws > 2 && menu is StardewValley.Menus.TitleMenu &&
                !playingIntro && !StardewValley.Game1.fadeToBlack)
                ObserveFarm("title");
            else
            {
                // First NewDay starts before the save, and the location exists
                // while the game can still be drawing a solid black transition.
                bool clear = MobileWorld.Ready && !playingIntro && !saving &&
                    StardewValley.Game1.locationRequest == null &&
                    !StardewValley.Game1.fadeToBlack && StardewValley.Game1.fadeToBlackAlpha <= .01f &&
                    (saved || (!skipIntro && loadingMap && !StardewValley.Game1.saveOnNewDay));
                visibleFarmDraws = clear ? visibleFarmDraws + 1 : 0;
                if (visibleFarmDraws >= 3)
                    ObserveFarm("world");
                // Keep the intro and interactive Mod menus unobscured.
                // After the intro the game may still draw black for an entire
                // NewDay and SaveGame. Rejoin at the actual current phase.
                else if (!clear && phase > 0 && (skipIntro || phase >= 2) && !playingIntro &&
                    (menu == null || saving) &&
                    (shownPhase != phase || Environment.TickCount64 - overlaySince < 120_000) &&
                    UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active)
                {
                    if (shownPhase != phase || farmOverlay == null) ShowFarmOverlay(phase);
                    return;
                }
            }
        }
#endif
        HideFarmOverlay();
    }
}
