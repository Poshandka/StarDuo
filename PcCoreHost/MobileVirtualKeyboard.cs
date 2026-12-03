#if PRECOMPILED_PC_CORE && STARDUO_NATIVE_UI && !MACOS_PC_CORE
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using ObjCRuntime;
using UIKit;

internal static class MobileVirtualKeyboard
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HitCallback(float x, float y);
    private static readonly HitCallback OnHit = Hit;
    private static Func<float, float, bool>? contains;

    [DllImport("__Internal", EntryPoint = "starduo_virtual_keyboard_hits")]
    private static extern void SetHitTest(HitCallback? callback);

    internal static void Connect(Game game)
    {
        var api = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")
            ?.GetType("StardewModdingAPI.Framework.ModLoading.VirtualKeyboardCompatibility");
        Action<string, string, Func<string, bool>, Action<string?, string?>> editor =
            (key, alias, valid, finish) => Prompt(game, key, alias, valid, finish);
        try
        {
            contains = (Func<float, float, bool>?)api?.GetMethod("Connect")?.Invoke(null, [editor]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VirtualKeyboard] Could not attach touch controls: {ex.GetBaseException().Message}");
            contains = null;
        }
        SetHitTest(contains == null ? null : OnHit);
    }

    [MonoPInvokeCallback(typeof(HitCallback))]
    private static int Hit(float x, float y)
    {
        try { return contains?.Invoke(x, y) == true ? 1 : 0; }
        catch (Exception ex)
        {
            contains = null;
            SetHitTest(null);
            Console.WriteLine($"[VirtualKeyboard] Disabled touch capture after a layout error: {ex.GetBaseException().Message}");
            return 0;
        }
    }

    private static void Prompt(Game game, string key, string alias, Func<string, bool> valid, Action<string?, string?> finish)
    {
        var owner = (game.Services.GetService(typeof(UIViewController)) as UIViewController)?.View?.Window?.RootViewController;
        while (owner?.PresentedViewController is { } presented)
            owner = presented;
        if (owner?.View?.Window == null || owner is UIAlertController)
        {
            finish(null, null);
            return;
        }
        var alert = UIAlertController.Create("虚拟键盘按键", "输入快捷键名称，例如 P、F2 或 Escape。", UIAlertControllerStyle.Alert);
        alert.AddTextField(f =>
        {
            f.Placeholder = "快捷键"; f.Text = key; f.AccessibilityIdentifier = "virtual-keyboard.key";
            f.AutocorrectionType = UITextAutocorrectionType.No; f.AutocapitalizationType = UITextAutocapitalizationType.None;
        });
        alert.AddTextField(f => { f.Placeholder = "显示名称（可选）"; f.Text = alias; f.AccessibilityIdentifier = "virtual-keyboard.label"; });
        var fields = alert.TextFields!;
        var save = UIAlertAction.Create("保存", UIAlertActionStyle.Default, _ => finish(fields[0].Text, fields[1].Text));
        save.Enabled = valid(key);
        fields[0].EditingChanged += (_, _) => save.Enabled = valid(fields[0].Text ?? "");
        alert.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, _ => finish(null, null)));
        alert.AddAction(save);
        owner.PresentViewController(alert, true, null);
    }
}
#endif
