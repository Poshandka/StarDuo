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
    private enum DeviceEvent { KeyUp, KeyDown, KeyboardRemoved, Reset, Touch, Pointer, Hover, Scroll, PointerRemoved, EscapeCommand, HoverEnded, HoverRegion }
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
        HostedInputDevices.Configure(enabled, MobileHud.Tablet, gain, Setting("DM_ESC_ALT") ?? "cmd-period",
            Setting("DM_SCROLL_DIRECTION") != "system");
        var defaults = NSUserDefaults.StandardUserDefaults;
        HostedInputDevices.ConfigureBindings(defaults.StringForKey("Stardew.KeyboardLayout.v1") ?? "",
            defaults.BoolForKey("Stardew.SwapMouseButtons"));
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
                break;
            case DeviceEvent.Reset:
                HostedInputDevices.Reset();
                break;
            case DeviceEvent.HoverEnded:
                HostedInputDevices.EndHover();
                break;
            case DeviceEvent.PointerRemoved:
                if (HostedInputDevices.RemovePointer((value & 1) != 0, (value >> 1) & 3))
                    HardwareMenuInput.Interrupt();
                break;
            case DeviceEvent.Touch:
                HostedInputDevices.UseTouchOrController();
                break;
            case DeviceEvent.Pointer:
            case DeviceEvent.Hover:
            case DeviceEvent.HoverRegion:
                if (kind == DeviceEvent.Pointer && (value & HostedInputDevices.CancelContact) != 0) HardwareMenuInput.Interrupt();
                if (instance?.inputView is { } view)
                    HostedInputDevices.PointerInView(view, x, y, value, kind != DeviceEvent.Pointer, kind == DeviceEvent.HoverRegion);
                break;
            case DeviceEvent.Scroll:
                HostedInputDevices.Scroll(y, discrete: value != 0);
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
            Game1.mouseCursorTransparency = 1f;
        }
        // PC menus and save loads may reset the software cursor while the
        // physical mouse is still in use. Restore its original mode on handoff.
        if (options.hardwareCursor) options.hardwareCursor = false;
        if (HostedInputDevices.HardwarePointerActive && Game1.mouseCursorTransparency < 1f)
            Game1.mouseCursorTransparency = 1f;
        options.gamepadControls = false;
    }

    public static void BeforeWorldCursor()
    {
        // The game restores alpha at the end of drawMouseCursor. Hide the
        // stale pointer for this draw, leaving placement previews and the
        // game's draw cleanup intact. Menus and controller focus are native.
        if (HostedInputDevices.TouchOwnsWorld && Game1.activeClickableMenu == null &&
            Game1.currentMinigame == null && MobileWorld.Ready)
            Game1.mouseCursorTransparency = 0f;
    }

    private void ChangeInputMode(bool active)
    {
        StarDuo.ModRuntime.ToolbarHover.BeforeCursorDraw =
            active && HostedInputDevices.PointerEnabled ? MobileHud.HasToolbarHover : null;
        if (active)
        {
            world.CancelMoveIt();
            world.CancelPointerWalk();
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
            if (MobileWorld.WorldInput && Game1.activeClickableMenu == null)
            {
                Game1.mouseCursorTransparency = 0f;
                Game1.wasMouseVisibleThisFrame = false;
            }
        }
        if (active) HardwareMenuInput.Cancel();
        else HardwareMenuInput.Interrupt();
        MobileHud.HideTouchActions = active && hideDeviceControls;
        NativeDeviceControls(MobileHud.HideTouchActions ? 1 : 0);
    }
}
#endif
