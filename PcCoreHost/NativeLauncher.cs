using System.Runtime.InteropServices;
using System.Text.Json;
using Foundation;
using ObjCRuntime;
using UIKit;

/// <summary>The original shared Swift launcher, connected to the PC host.</summary>
internal static class NativeLauncher
{
#if ON_DEVICE_GAME
    public const bool IsPackaged = false;
#else
    public const bool IsPackaged = true;
#endif
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StartCallback();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ModsCallback(int feedback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr HistoryCallback();
    private static readonly StartCallback OnStart = Start;
    private static readonly ModsCallback OnMods = CreateMods;
    private static readonly HistoryCallback OnHistory = ReadHistory;
    private static string? documentRoot;
    private static Action? play;
    private static Func<bool, UIViewController>? mods;
    private static UIViewController? modController;
    private static bool requested;

    public static void ConfigurePaths(string documents, string saves)
    {
        documentRoot = documents;
        SetPaths(documents, Path.GetFullPath(saves));
    }
    public static string Language => Marshal.PtrToStringUTF8(GetLanguage()) ?? "zh-Hans";

    public static bool Show(UIViewController owner, Action start, Func<bool, UIViewController> factory,
        (DateTime? LatestUtc, string? Location, string? Farm) checkpoints, bool hasRunningGame, bool allowSync)
    {
        play = start; mods = factory; requested = false;
        long savedAt = checkpoints.LatestUtc is { Kind: DateTimeKind.Utc } stamp
            ? new DateTimeOffset(stamp).ToUnixTimeSeconds() : 0;
#if ON_DEVICE_GAME
        int home = owner is MobileHome ? 1 : 0;
#else
        const int home = 0;
#endif
        SetResumeAvailable(checkpoints.LatestUtc.HasValue ? 1 : 0, checkpoints.Location,
            hasRunningGame ? 1 : 0, allowSync ? 1 : 0, savedAt, IsPackaged ? 1 : 0, checkpoints.Farm, home);
        Register(OnStart, OnMods, OnHistory);
        return ShowNative(owner.Handle) != 0;
    }
    [MonoPInvokeCallback(typeof(StartCallback))]
    private static void Start()
    {
        if (requested) return;
        requested = true;
        var start = play;
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            if (!ReferenceEquals(play, start)) return;
            // The standalone callback owns the pre-game home until this handoff.
            play = null;
            mods = null;
            modController = null;
            start?.Invoke();
        });
    }
    [MonoPInvokeCallback(typeof(ModsCallback))]
    private static IntPtr CreateMods(int feedback)
    {
        modController = mods?.Invoke(feedback != 0);
        return modController?.Handle ?? IntPtr.Zero;
    }
    [MonoPInvokeCallback(typeof(HistoryCallback))]
    private static IntPtr ReadHistory()
    {
        try
        {
#if PRECOMPILED_PC_CORE
            if (documentRoot is { } root)
                return NSString.CreateNative(JsonSerializer.Serialize(CheckpointIndex.History(root), JsonSerializerOptions.Web));
#endif
            return NSString.CreateNative("[]");
        }
        catch (Exception error)
        {
            Console.WriteLine($"[StarDuo checkpoint] history unavailable: {error.GetType().Name}");
            return IntPtr.Zero;
        }
    }
    [DllImport("__Internal", EntryPoint = "starduo_launcher_callbacks")]
    private static extern void Register(StartCallback start, ModsCallback factory, HistoryCallback history);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_show")]
    private static extern int ShowNative(IntPtr owner);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_resume_available")]
    private static extern void SetResumeAvailable(int latest, string? location, int running, int allowSync,
        long savedAt, int packaged, string? farm, int home);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_checkpoint_id")]
    private static extern IntPtr GetCheckpointId();
    public static string? SelectedCheckpointId => Marshal.PtrToStringUTF8(GetCheckpointId());
    [DllImport("__Internal", EntryPoint = "starduo_launcher_resume_selection")]
    public static extern int ResumeSelection();
    [DllImport("__Internal", EntryPoint = "starduo_launcher_play_elapsed_ms")]
    public static extern double PlayElapsedMilliseconds();
    [DllImport("__Internal", EntryPoint = "starduo_launcher_close_mods")]
    public static extern void CloseMods();
    [DllImport("__Internal", EntryPoint = "starduo_launcher_paths")]
    private static extern void SetPaths(string documents, string saves);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_language")]
    private static extern IntPtr GetLanguage();
}
