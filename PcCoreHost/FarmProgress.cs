using System.Runtime.InteropServices;
using Foundation;
using UIKit;

public sealed partial class CoreSceneDelegate
{
    private UIWindow? farmOverlay;
    private bool firstSave, loadingMap;
    private int farmDraws, visibleFarmDraws;
    private long overlaySince;
    private bool skipIntro;

    [DllImport("__Internal", EntryPoint = "os_proc_available_memory")]
    private static extern nuint FarmAvailableBytes();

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
            if (step == "save") Volatile.Write(ref firstSave, true);
            if (!NSThread.IsMain) return;
            if (step is "confirm" or "intro")
            {
                firstSave = loadingMap = false;
                skipIntro = step == "confirm";
                farmDraws = visibleFarmDraws = 0;
            }
            if (step == "maps") loadingMap = true;
            string? label = step switch
            {
                "maps" => "正在创建农场，首次加载大型 Mod 需要一些时间…",
                "day" => "正在准备第一天…",
                "save" => "正在保存新角色，请勿退出…",
                _ => null
            };
            if (label == null || (gameWindow ?? Window)?.WindowScene is not { } scene) return;
            // Core Animation continues without a nested message loop. Don't
            // take key-window ownership or obscure a cutscene on the next draw.
            farmOverlay ??= new UIWindow(scene) {
                WindowLevel = UIWindowLevel.Alert - 1, UserInteractionEnabled = false,
                RootViewController = new StartupLoadingController()
            };
            overlaySince = Environment.TickCount64;
            farmOverlay.Hidden = false;
            ((StartupLoadingController)farmOverlay.RootViewController!).Show(label);
        }
        catch { /* Diagnostics and presentation are best effort. */ }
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
            bool saved = Volatile.Read(ref firstSave);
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
                // Never cover an interactive Mod menu, cutscene, background
                // transition or error. Keep the spinner through the black frame
                // between map creation and the synchronous first-day tick.
                else if (farmOverlay != null && skipIntro && !playingIntro && (menu == null || saving)
                    && !clear && Environment.TickCount64 - overlaySince < 120_000
                    && UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active)
                    return;
            }
        }
#endif
        HideFarmOverlay();
    }
}
