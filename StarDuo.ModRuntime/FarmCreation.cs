namespace StarDuo.ModRuntime;

// Only the original new-character path arms these notifications. A shared
// map loader, save, or new day reached through an existing farm is inert.
public static class FarmCreation
{
    public static Action<string>? Observe { private get; set; }

    public static void Confirm(bool skipIntro) => Report(skipIntro ? "confirm" : "intro");
    public static void Load() => Report("maps");
    public static void Day() => Report("day");
    public static void Save() => Report("save");

    private static void Report(string step)
    {
        try { Observe?.Invoke(step); }
        catch { /* Optional telemetry must never interrupt a save. */ }
    }
}
