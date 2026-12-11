using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Devices = Microsoft.Xna.Framework.Input.HostedInputDevices;

internal static class Program
{
    private static MouseState mouse;
    private static int cases;

    private static void Check(bool correct, string message)
    {
        if (!correct) throw new InvalidOperationException(message);
    }

    private static void Test(string name, Action run)
    {
        Devices.Configure(true, true, 1, "cmd-period");
        Devices.Editing = false;
        Devices.TakeCounts();
        mouse = default;
        run();
        Console.WriteLine($"PASS {++cases} {name}");
    }

    private static KeyboardState Tick()
    {
        Devices.AdvancePointer(ref mouse);
        Devices.AdvanceKeys();
        return Devices.KeyboardFrame;
    }

    private static void Tap(int code)
    {
        Devices.ChangeKey(code, true);
        Devices.ChangeKey(code, false);
    }

    private static void Exercise()
    {
        for (int i = 0; i < 10000; i++)
        {
            Tap(26);
            Devices.Pointer(i, 2, 2, false);
            Devices.Pointer(i, 2, 0, false);
            Devices.Scroll(4);
            Tick();
            Tick();
            Tick();
        }
    }

    private static void Main()
    {
        Test("USB keyboard usage ranges", () =>
        {
            for (int i = 0; i < 26; i++) Check(Devices.FromUsage(4 + i) == Keys.A + i, "letter");
            for (int i = 0; i < 12; i++) Check(Devices.FromUsage(58 + i) == Keys.F1 + i, "function");
            for (int i = 0; i < 9; i++)
            {
                Check(Devices.FromUsage(30 + i) == Keys.D1 + i, "digit");
                Check(Devices.FromUsage(89 + i) == Keys.NumPad1 + i, "keypad");
            }
            foreach (var (code, key) in new[] {
                (39,Keys.D0), (41,Keys.Escape), (42,Keys.Back), (43,Keys.Tab), (44,Keys.Space),
                (45,Keys.OemMinus), (46,Keys.OemPlus), (47,Keys.OemOpenBrackets), (48,Keys.OemCloseBrackets),
                (49,Keys.OemPipe), (51,Keys.OemSemicolon), (52,Keys.OemQuotes), (53,Keys.OemTilde),
                (54,Keys.OemComma), (55,Keys.OemPeriod), (56,Keys.OemQuestion), (74,Keys.Home),
                (75,Keys.PageUp), (76,Keys.Delete), (77,Keys.End), (78,Keys.PageDown),
                (79,Keys.Right), (80,Keys.Left), (81,Keys.Down), (82,Keys.Up), (88,Keys.Enter),
                (98,Keys.NumPad0), (99,Keys.Decimal), (224,Keys.LeftControl), (225,Keys.LeftShift),
                (226,Keys.LeftAlt), (227,Keys.LeftWindows), (228,Keys.RightControl), (229,Keys.RightShift),
                (230,Keys.RightAlt), (231,Keys.RightWindows), (-1,Keys.None), (65535,Keys.None) })
                Check(Devices.FromUsage(code) == key, key.ToString());
        });
        Test("sustained WASD, short E and two independent companion pulses", () =>
        {
            Devices.ChangeKey(26, true);
            Devices.ChangeKey(4, true);
            Tap(8);
            Devices.Pulse(Keys.B);
            Devices.Pulse(Keys.B);
            var keys = Tick();
            Check(keys.IsKeyDown(Keys.W) && keys.IsKeyDown(Keys.A) && keys.IsKeyDown(Keys.E) && keys.IsKeyDown(Keys.B), "union");
            Check(Tick().GetPressedKeyCount() == 2, "pulse release");
            Check(Tick().IsKeyDown(Keys.B) && Tick().IsKeyUp(Keys.B), "second pulse");
            Devices.ChangeKey(26, false);
            Check(Tick().IsKeyUp(Keys.W) && Tick().IsKeyDown(Keys.A), "W up");
        });
        Test("overlapping first key from UIKit, connection snapshot and GameController", () =>
        {
            HostedTimeline.Enable();
            Devices.ChangeKey(8, true);
            Devices.ChangeKey(8, true);
            Devices.ChangeKey(8, true);
            Devices.ChangeKey(8, false);
            Devices.ChangeKey(8, false);
            Check(Tick().IsKeyDown(Keys.E) && Tick().IsKeyUp(Keys.E), "one menu edge");
            Check(Devices.TakeCounts() == (2,0,0,0), "no duplicated make or break");
            Devices.ChangeKey(227, true);
            Devices.ChangeKey(227, true);
            Devices.ChangeKey(55, true);
            Devices.ChangeKey(55, true);
            var frame = Tick();
            Check(frame.IsKeyDown(Keys.Escape) && frame.IsKeyUp(Keys.OemPeriod), "modifiers before period");
            Devices.ClearPhysicalKeys();
            Check(Tick().GetPressedKeyCount() == 0, "detached keyboard");
            Devices.TakeCounts();
            HostedTimeline.Disable();
        });
        Test("UIKit Escape and a physical make deliver a single cancel in either order", () =>
        {
            Devices.EscapeCommand(); Devices.EscapeCommand();
            Tap(41);
            Check(Tick().IsKeyDown(Keys.Escape), "command then GCKeyboard");
            Devices.EscapeCommand();
            Check(Tick().IsKeyUp(Keys.Escape), "same press after a tick");
            Devices.ChangeKey(41,true); Devices.EscapeCommand();
            Check(Tick().IsKeyDown(Keys.Escape), "held make with command");
            Devices.ChangeKey(41,false); Devices.EscapeCommand();
            Check(Tick().IsKeyUp(Keys.Escape), "command at physical release");
            Devices.EscapeCommand();
            Check(Tick().IsKeyDown(Keys.Escape) && Tick().IsKeyUp(Keys.Escape), "command alone");
        });
        Test("disconnect keeps one pending Escape and never replays movement or a delivered key", () =>
        {
            Devices.ChangeKey(26,true); Tap(41); Devices.DisconnectKeyboard();
            var keys = Tick();
            Check(keys.IsKeyDown(Keys.Escape) && keys.IsKeyUp(Keys.W), "cancel without movement");
            Devices.DisconnectKeyboard();
            Check(Tick().IsKeyUp(Keys.Escape), "no repeat");
            Devices.ChangeKey(227,true); Tap(55); Devices.DisconnectKeyboard();
            Check(Tick().IsKeyDown(Keys.Escape) && Tick().IsKeyUp(Keys.Escape), "short Cmd-period");
            Devices.EscapeCommand(); Devices.DisconnectKeyboard(); Devices.Reset();
            Check(Tick().IsKeyUp(Keys.Escape), "suspension wins");
        });
        Test("command Escape respects editing, phone keyboard, disabled mode and companion pulses", () =>
        {
            Devices.Editing=true; Devices.EscapeCommand();
            Check(Tick().IsKeyUp(Keys.Escape), "editor owns cancel");
            Devices.Editing=false; Devices.Configure(true,false,1,"off"); Devices.Pulse(Keys.B);
            Devices.EscapeCommand();
            var state=Tick();
            Check(state.IsKeyDown(Keys.Escape) && state.IsKeyDown(Keys.B), "phone Escape plus companion");
            Devices.Configure(false,true,1,"off"); Devices.EscapeCommand();
            Check(Tick().IsKeyUp(Keys.Escape) && !Devices.Active, "disabled");
        });
        Test("system shortcuts and command-period", () =>
        {
            Devices.ChangeKey(227, true);
            Tap(43); Tap(11); Tap(55);
            var keys = Tick();
            Check(keys.IsKeyDown(Keys.LeftWindows) && keys.IsKeyDown(Keys.Escape) &&
                keys.IsKeyUp(Keys.OemPeriod) && keys.IsKeyUp(Keys.Tab) && keys.IsKeyUp(Keys.H), "command chord");
            Devices.ChangeKey(227, false);
            Check(Tick().GetPressedKeyCount() == 0, "shortcut release");
            Devices.Configure(true,true,1,"off");
            Devices.ChangeKey(231,true);
            Tap(55);
            Check(Tick().IsKeyUp(Keys.Escape), "off");
        });
        Test("grave respects editing and aliases release independently", () =>
        {
            Devices.Configure(true,true,1,"grave");
            Tap(53); Check(Tick().IsKeyDown(Keys.Escape), "grave");
            Devices.Editing=true;
            Tap(53); Check(Tick().IsKeyDown(Keys.OemTilde), "typing");
            Devices.ChangeKey(40,true); Devices.ChangeKey(88,true); Tick();
            Devices.ChangeKey(40,false); Check(Tick().IsKeyDown(Keys.Enter), "pad enter");
            Devices.ChangeKey(88,false); Check(Tick().IsKeyUp(Keys.Enter), "both up");
        });
        Test("same-step clicks, chording, hover and movement coalescing", () =>
        {
            Devices.Pointer(3,4,1,false); Devices.Pointer(6,7,3,false);
            Devices.Pointer(9,8,2,false); Devices.Pointer(10,10,0,false);
            Tick(); Check(mouse.LeftButton == ButtonState.Pressed && mouse.RightButton == ButtonState.Released, "primary");
            Tick(); Check(mouse.RightButton == ButtonState.Pressed && mouse.LeftButton == ButtonState.Pressed, "both");
            Tick(); Check(mouse.RightButton == ButtonState.Pressed && mouse.LeftButton == ButtonState.Released, "secondary");
            Tick(); Check(mouse.RightButton == ButtonState.Released && mouse.X == 10, "release");
            for (int i=0;i<1000;i++) Devices.Pointer(i,7,0,true);
            Tick(); Check(mouse.X == 999 && mouse.Y == 7,"coalesce");
        });
        Test("disconnect between hover and update preserves only the final position", () =>
        {
            Devices.Pointer(10, 5, 0, true);
            Devices.Pointer(120, 53, 0, true);
            Devices.DisconnectPointer();
            Tick();
            Check(mouse.X == 120 && mouse.Y == 53 && !Devices.Active, "last hover before disconnect");
            Check(mouse.LeftButton == ButtonState.Released && mouse.RightButton == ButtonState.Released, "no click");
        });
        Test("mouse removal cancels buttons and cannot override touch or background", () =>
        {
            Devices.Pointer(3,4,1,false); Tick();
            Devices.Scroll(64);
            Devices.Pointer(7,9,2 | 4,false);
            Devices.DisconnectPointer();
            Check(Tick().IsKeyUp(Keys.LeftShift) && mouse.X == 3 && mouse.Y == 4 &&
                mouse.LeftButton==ButtonState.Released && mouse.RightButton==ButtonState.Released &&
                mouse.ScrollWheelValue==0, "disconnect cancels pending actions");
            Devices.Pointer(77,55,0,true); Devices.DisconnectPointer(); Devices.UseTouchOrController(); Tick();
            Check(mouse.X==3 && mouse.Y==4, "touch wins");
            Devices.Pointer(88,66,0,true); Devices.DisconnectPointer(); Devices.Reset(); Tick();
            Check(mouse.X==3 && mouse.Y==4, "background clears even the final hover");
            Devices.QueuePointer(14,16,1,false); Devices.DisconnectPointer(); Tick();
            Check(mouse.X==14 && mouse.LeftButton==ButtonState.Pressed, "unrelated touch is intact");
        });
        Test("quick Shift+right-click reaches the previous and current keyboard state", () =>
        {
            Devices.Pointer(10,11,0,true);
            Devices.ChangeKey(225,true);
            Devices.Pointer(24,25,2,false);
            Devices.Pointer(24,25,0,false);
            Devices.ChangeKey(225,false);
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.X == 24 && mouse.Y == 25 &&
                mouse.RightButton == ButtonState.Released, "modifier precedes the edge");
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.RightButton == ButtonState.Pressed, "modifier and press");
            Check(Tick().IsKeyUp(Keys.LeftShift) && mouse.RightButton == ButtonState.Released, "release both");
        });
        Test("pointer Shift flag, established Shift and cancellation", () =>
        {
            Devices.Pointer(23,24,2 | 4,false);
            Devices.Pointer(23,24,0,false);
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.RightButton==ButtonState.Released, "event modifier");
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.RightButton==ButtonState.Pressed, "click");
            Check(Tick().IsKeyUp(Keys.LeftShift) && mouse.RightButton==ButtonState.Released, "no stuck key");
            Devices.ChangeKey(225,true); Tick();
            Devices.Pointer(25,26,2,false); Tick();
            Check(mouse.RightButton==ButtonState.Pressed, "held Shift has no extra latency");
            Devices.ChangeKey(225,false); Devices.Pointer(25,26,0,false); Tick();
            Devices.Pointer(24,25,6,false); Tick(); Devices.Reset();
            Check(Tick().IsKeyUp(Keys.LeftShift) && mouse.RightButton==ButtonState.Released, "cancel pending click");
        });
        Test("wheel fractional movement, sign, sensitivity and independent delivery", () =>
        {
            Devices.Scroll(10); Devices.Scroll(21); Tick(); Check(mouse.ScrollWheelValue == 0, "partial notch");
            Devices.Scroll(1); Devices.Pointer(20,30,2,false); Tick();
            Check(mouse.ScrollWheelValue == 120 && mouse.RightButton == ButtonState.Pressed, "notch");
            Devices.Scroll(-64); Tick(); Check(mouse.ScrollWheelValue == -120, "reverse");
            Devices.Configure(true,true,.25,"off");
            Devices.Scroll(32); Tick(); Check(mouse.ScrollWheelValue == -90, "minimum gain");
            Devices.Configure(true,true,4,"off");
            Devices.Scroll(32); Tick(); Check(mouse.ScrollWheelValue == 390, "maximum gain");
        });
        Test("keyboard disconnect and suspension release stale events", () =>
        {
            Devices.ChangeKey(26,true); Tick();
            Devices.ClearPhysicalKeys(); Check(Tick().IsKeyUp(Keys.W),"disconnect");
            Devices.Pointer(1,2,2,false); Tick();
            Devices.Scroll(64); Tap(4); Devices.Reset();
            Check(Tick().GetPressedKeyCount()==0 && mouse.ScrollWheelValue==0 && mouse.RightButton==ButtonState.Released && !Devices.Active,"reset");
        });
        Test("phone keyboard only, disabled mode and original finger click", () =>
        {
            Devices.Configure(true,false,1,"cmd-period");
            Devices.Pointer(77,44,2,false); Devices.Scroll(32); Tap(8);
            Check(Tick().IsKeyDown(Keys.E) && mouse.X==0 && mouse.ScrollWheelValue==0, "phone gate");
            Devices.Configure(false,true,1,"cmd-period");
            Tap(26); Devices.Pointer(77,44,2,false); Devices.Scroll(32);
            Devices.QueuePointer(1,2,1,false); Devices.QueuePointer(1,2,0,false);
            Check(Tick().IsKeyUp(Keys.W) && mouse.LeftButton==ButtonState.Pressed && mouse.RightButton==ButtonState.Released, "finger");
            Tick(); Check(mouse.LeftButton==ButtonState.Released && !Devices.Active, "finger released");
        });
        Test("recording counts contain only events", () =>
        {
            Tap(8); Tick(); Check(Devices.TakeCounts()==default,"off");
            HostedTimeline.Enable();
            Tap(8); Devices.Pointer(3,5,0,true); Devices.Pointer(3,5,2,false); Devices.Pointer(3,5,0,false); Devices.Scroll(-1);
            Check(Devices.TakeCounts()==(2,1,2,1) && Devices.TakeCounts()==default, "window totals");
            HostedTimeline.Disable();
        });
        Test("no managed allocations on the warmed event and idle paths", () =>
        {
            HostedTimeline.Enable();
            Exercise();
            long start=GC.GetAllocatedBytesForCurrentThread();
            Exercise();
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            HostedTimeline.Disable();
            Check(bytes==0, $"allocated {bytes} bytes");
        });
    }
}
