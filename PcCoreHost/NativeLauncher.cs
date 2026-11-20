using System.Runtime.InteropServices;
using ObjCRuntime;
using UIKit;

/// <summary>The original shared Swift launcher, connected to the PC host.</summary>
internal static class NativeLauncher
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StartCallback();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ModsCallback();
    private static readonly StartCallback OnStart = Start;
    private static readonly ModsCallback OnMods = CreateMods;
    private static Action? play;
    private static Func<UIViewController>? mods;
    private static UIViewController? modController;
    private static bool requested;

    public static void ConfigurePaths(string documents, string saves) => SetPaths(documents, Path.GetFullPath(saves));
    public static string Language => Marshal.PtrToStringUTF8(GetLanguage()) ?? "zh-Hans";

    public static bool Show(UIViewController owner, Action start, Func<UIViewController> factory)
    {
        play = start; mods = factory; requested = false;
        Register(OnStart, OnMods);
        return ShowNative(owner.Handle) != 0;
    }
    [MonoPInvokeCallback(typeof(StartCallback))]
    private static void Start()
    {
        if (requested) return;
        requested = true;
        UIApplication.SharedApplication.BeginInvokeOnMainThread(() => play?.Invoke());
    }
    [MonoPInvokeCallback(typeof(ModsCallback))]
    private static IntPtr CreateMods()
    {
        modController = mods?.Invoke();
        return modController?.Handle ?? IntPtr.Zero;
    }
    [DllImport("__Internal", EntryPoint = "starduo_launcher_callbacks")]
    private static extern void Register(StartCallback start, ModsCallback factory);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_show")]
    private static extern int ShowNative(IntPtr owner);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_close_mods")]
    public static extern void CloseMods();
    [DllImport("__Internal", EntryPoint = "starduo_launcher_paths")]
    private static extern void SetPaths(string documents, string saves);
    [DllImport("__Internal", EntryPoint = "starduo_launcher_language")]
    private static extern IntPtr GetLanguage();
}
