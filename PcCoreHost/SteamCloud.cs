using System.Runtime.InteropServices;

public sealed partial class CoreSceneDelegate
{
    [DllImport("__Internal", EntryPoint = "sd_cloud_active")]
    private static extern ulong ActiveSteamFarm();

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
