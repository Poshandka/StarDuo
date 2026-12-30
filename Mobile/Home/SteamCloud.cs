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
