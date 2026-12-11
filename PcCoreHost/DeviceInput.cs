#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Globalization;
using System.Runtime.InteropServices;
using Foundation;
using Microsoft.Xna.Framework.Input;
using ObjCRuntime;
using StardewValley;
using UIKit;

internal sealed partial class PcCompanion
{
    // Matches NativeUI/DeviceInput.h. UIKit converts coordinates in the game view's
    // own bounds, before MonoGame applies the backing layer's pixel scale.
    private enum DeviceEvent { KeyUp, KeyDown, KeyboardRemoved, Reset, Touch, Pointer, Hover, Scroll, PointerRemoved, EscapeCommand }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DeviceCallback(DeviceEvent kind, int value, float x, float y);
    private static readonly DeviceCallback deviceCallback = HandleDeviceEvent;
    [DllImport("__Internal", EntryPoint="starduo_device_input")]
    private static extern void NativeDeviceInput(DeviceCallback? callback, int pointer, int hidePointer);
    [DllImport("__Internal", EntryPoint="starduo_device_controls")]
    private static extern void NativeDeviceControls(int hidden);
    private UIView? inputView;
    private bool hideDeviceControls;
    private Options? previousOptions;
    private bool savedGamepad, savedCursor;

    private void AttachDevices(UIView view)
    {
        inputView = view;
        static string? Setting(string key) =>
            NSUserDefaults.StandardUserDefaults.StringForKey("launcher." + key) ?? Environment.GetEnvironmentVariable(key);

        bool enabled = Setting("DM_KBM") != "0";
        hideDeviceControls = Setting("DM_KBM_HIDE_TOUCH") != "0";
        if (!double.TryParse(Setting("DM_SCROLL_GAIN"), NumberStyles.Float, CultureInfo.InvariantCulture, out var gain))
            gain = 1;
        HostedInputDevices.Configure(enabled, MobileHud.Tablet, gain, Setting("DM_ESC_ALT") ?? "cmd-period");
        HostedInputDevices.ModeChanged = ChangeInputMode;
        NativeDeviceInput(enabled ? deviceCallback : null, HostedInputDevices.PointerEnabled ? 1 : 0,
            Setting("DM_POINTER_HIDE") == "0" ? 0 : 1);
    }

    [MonoPInvokeCallback(typeof(DeviceCallback))]
    private static void HandleDeviceEvent(DeviceEvent kind, int value, float x, float y)
    {
        switch (kind)
        {
            case DeviceEvent.KeyUp:
            case DeviceEvent.KeyDown:
                HostedInputDevices.ChangeKey(value, kind == DeviceEvent.KeyDown);
                break;
            case DeviceEvent.EscapeCommand:
                HostedInputDevices.EscapeCommand();
                break;
            case DeviceEvent.KeyboardRemoved:
                HostedInputDevices.DisconnectKeyboard();
                HostedInputDevices.UseTouchOrController();
                break;
            case DeviceEvent.Reset:
                HostedInputDevices.Reset();
                break;
            case DeviceEvent.PointerRemoved:
                HostedInputDevices.DisconnectPointer();
                break;
            case DeviceEvent.Touch:
                HostedInputDevices.UseTouchOrController();
                break;
            case DeviceEvent.Pointer:
            case DeviceEvent.Hover:
                if (instance?.inputView is { } view)
                    HostedInputDevices.PointerInView(view, x, y, value, kind == DeviceEvent.Hover);
                break;
            case DeviceEvent.Scroll:
                HostedInputDevices.Scroll(y);
                break;
        }
    }

    // Loading a save can replace the title screen's Options instance while a
    // keyboard is still active. Save and restore the new instance's own settings.
    internal static void MaintainKeyboardMode()
    {
        var current = instance;
        var options = Game1.options;
        if (current == null || options == null) return;
        if (!ReferenceEquals(current.previousOptions, options))
        {
            current.previousOptions = options;
            current.savedGamepad = options.gamepadControls;
            current.savedCursor = options.hardwareCursor;
            options.hardwareCursor = false;
            Game1.mouseCursorTransparency = 1f;
        }
        options.gamepadControls = false;
    }

    private void ChangeInputMode(bool active)
    {
        if (active)
        {
            world.Cancel();
            MobileHud.TouchMenu = null;
            MaintainKeyboardMode();
        }
        else
        {
            if (previousOptions != null && ReferenceEquals(previousOptions, Game1.options))
            {
                previousOptions.gamepadControls = savedGamepad;
                previousOptions.hardwareCursor = savedCursor;
            }
            previousOptions = null;
        }
        MobileHud.HideTouchActions = active && hideDeviceControls;
        NativeDeviceControls(MobileHud.HideTouchActions ? 1 : 0);
    }
}
#endif
