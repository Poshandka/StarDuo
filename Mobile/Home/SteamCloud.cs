using System.Runtime.InteropServices;
using UIKit;

public sealed partial class MobileHome
{
    [DllImport("__Internal", EntryPoint = "sd_cloud_panel")] private static extern void PresentCloud(IntPtr parent);
    [DllImport("__Internal", EntryPoint = "sd_cloud_active")] private static extern ulong ActiveCloudFarm();
    [DllImport("__Internal", EntryPoint = "sd_cloud_end")] private static extern void EndCloudPlay();

    private bool showingCloud;
    internal ulong CloudFarmId { get; private set; }

    private void OpenCloud()
    {
        if (busy || opening || showingCloud || previous == null || FailedLaunchSettings != null ||
            PresentedViewController != null || Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") != null) return;
        // Do not create a second save tree on an upgrade that has yet to migrate the old folder.
        var legacy = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "StardewValley", "Saves"));
        string expected = Path.GetRelativePath(legacy.Parent!.FullName, Path.Combine(Docs, "Saves"));
        if (legacy.LinkTarget is { } target ? target != expected : legacy.Exists)
        {
            var alert = UIAlertController.Create("请先打开游戏", "旧版存档尚未迁移。请先启动游戏，完全退出后再同步。", UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("返回", UIAlertActionStyle.Cancel, null));
            PresentViewController(alert, true, null);
            return;
        }
        showingCloud = true;
        PresentCloud(Handle);
    }

    private void CloudClosed()
    {
        showingCloud = false;
        CloudFarmId = ActiveCloudFarm();
        if (CloudFarmId != 0) BeginInvokeOnMainThread(() => StartLocal());
    }

    private void CancelCloudLaunch()
    {
        if (CloudFarmId == 0) return;
        CloudFarmId = 0;
        EndCloudPlay();
    }
}

public sealed partial class CoreSceneDelegate
{
    [DllImport("__Internal", EntryPoint = "sd_cloud_saved")]
    private static extern void CloudSaved([MarshalAs(UnmanagedType.LPUTF8Str)] string name, int date);

    // Existing instrumentation signals Save() entry even without SMAPI. The game may be on a
    // worker. Wait for the save to finish on the game thread and require a matching pair on disk.
    private void ObserveCloudSaves(ulong farmId)
    {
        int generation = 0;
        StarDuo.ModRuntime.FarmCreation.Observe = step =>
        {
            ObserveFarm(step);
            if (step != "save" || MobileCheckpoint.Saving || MobileCheckpoint.SaveRootOverride != null) return;
            int current = Interlocked.Increment(ref generation);
            BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    for (int attempt = 0; attempt < 120; attempt++)
                    {
                        await Task.Delay(1000);
                        if (current != Volatile.Read(ref generation)) return;
                        if (StardewValley.SaveGame.IsProcessing || !MobileWorld.Ready || MobileCheckpoint.Saving) continue;
                        if (StardewValley.Game1.uniqueIDForThisGame != farmId || StardewValley.Game1.IsMultiplayer ||
                            MobileCheckpoint.SaveRootOverride != null) return;
                        string name = StardewValley.SaveGame.FilterFileName(StardewValley.Game1.GetSaveGameName()) + "_" + farmId;
                        int season = StardewValley.Utility.getSeasonNumber(StardewValley.Game1.currentSeason);
                        CloudSaved(name, (StardewValley.Game1.year * 4 + season) * 28 + StardewValley.Game1.dayOfMonth);
                        return;
                    }
                }
                catch (Exception) { /* Optional cloud work must never interrupt local play. */ }
            });
        };
    }
}
