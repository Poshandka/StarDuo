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
        Devices.PreviewBeforePrimary = null;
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
            Devices.ViewHover(0, 0, 0, 0);
            Devices.ViewHover(110, 70, 220, 140);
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
        Test("Move It captures the chord, never repeats A or B, then drains release", () =>
        {
            var pad = new MoveItPad();
            MoveItPad.Command Key(Buttons key, bool active) => pad.Sample(key, 0, 0, .016, active, out _, out _);
            Check(Key(Buttons.LeftStick, false) == MoveItPad.Command.None && !pad.Captured, "single stick");
            Check(Key(MoveItPad.Shortcut, false) == MoveItPad.Command.Toggle && pad.Captured, "enter");
            Check(Key(MoveItPad.Shortcut, true) == MoveItPad.Command.None, "held chord");
            Check(Key(Buttons.A, true) == MoveItPad.Command.Select, "select");
            Check(Key(Buttons.A, true) == MoveItPad.Command.None, "held confirm");
            Check(Key(Buttons.A | Buttons.B, true) == MoveItPad.Command.Cancel, "cancel wins");
            Check(Key(Buttons.B, false) == MoveItPad.Command.None && pad.Captured, "B cannot open a menu");
            Check(Key(0, false) == MoveItPad.Command.None && !pad.Captured, "release");
            Check(Key(Buttons.X, true) == MoveItPad.Command.Undo && Key(Buttons.X, true) == MoveItPad.Command.None, "one undo");
            Check(Key(Buttons.Y, true) == MoveItPad.Command.ToggleRepeat, "repeat toggle");
            Check(Key(Buttons.LeftShoulder, true) == MoveItPad.Command.Multi &&
                Key(Buttons.LeftShoulder, true) == MoveItPad.Command.None, "LB toggles box once");
            Check(Key(Buttons.RightShoulder, true) == MoveItPad.Command.Copy &&
                Key(Buttons.RightShoulder, true) == MoveItPad.Command.None, "RB toggles copy once");
            Check(Key(0, false) == MoveItPad.Command.None && Key(Buttons.LeftShoulder, false) == MoveItPad.Command.None &&
                Key(Buttons.RightShoulder, false) == MoveItPad.Command.None && !pad.Captured, "outside move mode shoulders stay free");
        });
        Test("Move It targets the grid on stick or pad without catch-up after a stall", () =>
        {
            var pad = new MoveItPad();
            Check(pad.Sample(0, .2f, 0, .1, true, out _, out _) == MoveItPad.Command.None, "dead zone");
            Check(pad.Sample(0, .5f, .95f, .1, true, out int x, out int y) == MoveItPad.Command.Move && x == 0 && y == -1, "up");
            Check(pad.Sample(0, 0, 1, .2, true, out _, out _) == MoveItPad.Command.None, "initial delay");
            Check(pad.Sample(0, 0, 1, 1, true, out x, out y) == MoveItPad.Command.Move && y == -1, "one step");
            Check(pad.Sample(0, 0, 1, .01, true, out _, out _) == MoveItPad.Command.None, "no burst");
            Check(pad.Sample(Buttons.DPadLeft, 0, 1, 0, true, out x, out y) == MoveItPad.Command.Move && x == -1 && y == 0, "D-pad");
        });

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
        Test("keyboard permutations preserve typing, releases, companion input and reserved shortcuts", () =>
        {
            Check(Devices.ConfigureBindings("26:82,82:26,8:9,9:8", false), "permutation");
            Devices.ChangeKey(82,true); Check(Tick().IsKeyDown(Keys.W), "up to W");
            Devices.Editing = true;
            Devices.ChangeKey(82,false); Check(Tick().IsKeyUp(Keys.W), "release original mapped key");
            Tap(8); Check(Tick().IsKeyDown(Keys.E), "unmapped typing"); Tick();
            Devices.Editing = false;
            Tap(8); Check(Tick().IsKeyDown(Keys.F), "menu and journal swap"); Tick();
            Devices.Pulse(Keys.E); Check(Tick().IsKeyDown(Keys.E), "companion bypass"); Tick();
            foreach (var invalid in new[]{"26:4","26:41,41:26","8:4,8:26","4:8,26:8","-1:4","99:999"})
                Check(!Devices.ConfigureBindings(invalid,false), "reject invalid or incomplete layout");
            Tap(26); Check(Tick().IsKeyDown(Keys.W), "fallback default");
        });
        Test("swap mouse buttons without changing finger or Shift split semantics", () =>
        {
            Check(Devices.ConfigureBindings("",true), "swap enabled");
            Devices.Pointer(4,8,2,false); Tick();
            Check(mouse.LeftButton == ButtonState.Pressed && mouse.RightButton == ButtonState.Released, "secondary uses tool");
            Devices.Pointer(5,8,Devices.ContinuingContact,false); Tick();
            Check(mouse.LeftButton == ButtonState.Pressed, "held through missing mask");
            Devices.Pointer(6,9,0,false); Tick();
            Devices.Pointer(8,9,5,false);
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.RightButton == ButtonState.Released, "shift precedes split");
            Tick(); Check(mouse.RightButton == ButtonState.Pressed && mouse.LeftButton == ButtonState.Released, "shift split");
            Devices.Pointer(8,9,0,false); Tick(); Devices.UseTouchOrController();
            Devices.QueuePointer(8,9,1,false); Tick(); Check(mouse.LeftButton==ButtonState.Pressed, "touch stays primary");
        });
        Test("inventory taps preserve pick-up, secondary action and release in order", () =>
        {
            Devices.ConfigureBindings("", true);
            Devices.QueueMenuTap(8, 9, false);
            Devices.QueueMenuTap(90, 17, true);
            Tick(); Check(mouse.LeftButton == ButtonState.Pressed && mouse.RightButton == ButtonState.Released && mouse.X == 8, "pick up");
            Tick(); Check(mouse.LeftButton == ButtonState.Released && mouse.RightButton == ButtonState.Released, "pick-up released");
            Tick(); Check(mouse.RightButton == ButtonState.Pressed && mouse.LeftButton == ButtonState.Released &&
                mouse.X == 90 && mouse.Y == 17, "one secondary click at target");
            Check(!Devices.SecondaryPressed && !Devices.HardwarePointerActive, "not a hardware press");
            Tick(); Check(mouse.LeftButton == ButtonState.Released && mouse.RightButton == ButtonState.Released &&
                !Devices.HasPendingPointerInput, "no swap or repeat");
            Devices.Configure(false, false, 1, "off");
            Devices.QueueMenuTap(2, 4, true);
            Tick(); Check(mouse.RightButton == ButtonState.Pressed, "secondary on phone without hardware");
            Devices.Reset();
            Tick(); Check(mouse.RightButton == ButtonState.Released, "cancel releases secondary");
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
        Test("aim the initial tool swing at the down position without replaying its edge", () =>
        {
            Devices.Pointer(20, 40, 0, true); Devices.Scroll(-32); Tick();
            var previous = mouse;
            Devices.Pointer(65, 79, 0, true);
            Devices.Pointer(81, 93, 1, false);
            Devices.Pointer(81, 93, 0, false);
            Tick();
            Check(Devices.AlignWorldPress(ref previous) && previous.X == 81 && previous.Y == 93, "actual press tile");
            Check(previous.LeftButton == ButtonState.Released && previous.ScrollWheelValue == 120, "original edges");
            Check(mouse.LeftButton == ButtonState.Pressed && mouse.RightButton == ButtonState.Released, "use tool");
            Tick(); Check(!Devices.AlignWorldPress(ref previous) && mouse.LeftButton == ButtonState.Released, "released");
            Devices.Pointer(125, 97, 2, false); Tick();
            Check(Devices.SecondaryPressed && !Devices.PrimaryPressed && mouse.RightButton == ButtonState.Pressed, "secondary stays interaction");
            Check(Devices.AlignWorldPress(ref previous, action: mouse) && previous.X == 125 && previous.Y == 97, "right-click uses new tile");
            Check(Devices.AlignWorldPress(ref previous, .8f, 12, 20, mouse) && previous.X == 112 && previous.Y == 98, "crop once, before projection");
        });
        Test("right click uses the sample consumed by the game even a tick later", () =>
        {
            Devices.Pointer(50, 80, 0, true); Tick();
            var previous = mouse;
            Devices.Pointer(260, 345, 2, false); Tick();
            var accepted = mouse;
            Devices.Pointer(267, 348, 0, false); Tick();
            Check(!Devices.SecondaryPressed && Devices.AlignWorldPress(ref previous, action: accepted) &&
                previous.X == 260 && previous.Y == 345 && previous.RightButton == ButtonState.Released, "accepted sample");
            Check(!Devices.AlignWorldPress(ref previous, action: mouse), "no aim on keyboard action");
            var held = accepted;
            Check(!Devices.AlignWorldPress(ref held, action: accepted), "no repeat");
            Devices.UseTouchOrController();
            Check(!Devices.AlignWorldPress(ref previous, action: accepted), "handoff cancels delayed click");
        });
        Test("hold a tool through drag, missing button masks and hover until explicit release", () =>
        {
            Devices.Pointer(12, 13, 1, false); Tick();
            var previous = mouse;
            for (int i = 0; i < 120; ++i)
            {
                Devices.Pointer(15, 16, Devices.ContinuingContact | (i % 2), false);
                Devices.Pointer(99, 99, 0, true); Tick();
                Check(mouse.LeftButton == ButtonState.Pressed && mouse.RightButton == ButtonState.Released, "held primary");
                Check(mouse.X == 15 && !Devices.AlignWorldPress(ref previous), "no extra edge");
            }
            Devices.Pointer(16, 17, 0, false); Tick();
            Check(mouse.LeftButton == ButtonState.Released && mouse.RightButton == ButtonState.Released, "explicit release");
            Devices.Pointer(16, 17, 2, false); Tick();
            Devices.Pointer(17, 18, Devices.ContinuingContact, false); Tick();
            Check(mouse.RightButton == ButtonState.Pressed && mouse.LeftButton == ButtonState.Released, "held interaction");
            Devices.UseTouchOrController(); Tick();
            Check(mouse.RightButton == ButtonState.Released, "handoff");
            Devices.QueuePointer(42, 43, 1, false); Tick();
            Check(!Devices.AlignWorldPress(ref previous), "finger is not a hardware tool edge");
        });
        Test("a fresh pad edge releases the keyboard, a held stick cannot steal it back", () =>
        {
            Devices.ChangeKey(26, true); Tick();
            Check(!Devices.ObservePad(0, .0025f, 0) && Devices.Active, "neutral noise");
            Check(Devices.ObservePad(0, .36f, 0) && !Devices.Active, "take over");
            Check(Tick().IsKeyUp(Keys.W), "no stale WASD");
            Devices.ChangeKey(26, false); Tap(8); Tick();
            Check(Devices.Active && Devices.SuppressHeldPad, "new key wins");
            Check(!Devices.ObservePad(0, .55f, 0) && Devices.Active, "same deflection");
            Check(Devices.ObservePad(1, .55f, 0) && !Devices.Active && !Devices.AllowLeftStick &&
                Devices.AllowedButtons(1)==1, "new pad button must not release a stale stick");
            Tap(8); Tick();
            Check(!Devices.ObservePad(0, 0, 0) && Devices.Active && !Devices.SuppressHeldPad, "release leaves keyboard alone");
            Check(Devices.ObservePad(0, 0, .4f), "new right stick");
        });
        Test("handoff gates each pad source independently until neutral", () =>
        {
            Devices.ObservePad(2, .6f, .3f);
            Devices.UseTouchOrController();
            Check(Devices.TouchOwnsWorld && !Devices.AllowLeftStick && !Devices.AllowRightStick &&
                Devices.AllowedButtons(2)==0, "touch owns the game");
            Devices.ObservePad(6, .6f, 0);
            Check(!Devices.TouchOwnsWorld && !Devices.AllowLeftStick && Devices.AllowRightStick &&
                Devices.AllowedButtons(6)==4, "only new button");
            Devices.ObservePad(4, 0, .2f);
            Check(!Devices.SuppressHeldPad && Devices.AllowedButtons(6)==6, "neutral releases old sources");
            Devices.Pointer(51, 43, 1, false); Tick();
            Devices.DisconnectPointer();
            Devices.Pointer(60, 42, Devices.ContinuingContact | 1, false);
            Devices.Pointer(60, 42, 0, false); Tick();
            Check(!Devices.Active && mouse.LeftButton==ButtonState.Released, "late drag/up after unplug");
        });
        Test("touch suppresses a stale drag, stationary hover and held keys", () =>
        {
            Devices.ChangeKey(26, true);
            Devices.Pointer(100, 200, 1, false); Tick();
            Devices.UseTouchOrController();
            Devices.Pointer(100, 200, Devices.ContinuingContact | 1, false);
            Check(Tick().IsKeyUp(Keys.W) && !Devices.Active && mouse.LeftButton == ButtonState.Released, "drag cancelled");
            Devices.Pointer(100, 200, 0, false); Devices.Pointer(102, 200, 0, true); Tick();
            Check(!Devices.Active, "no new owner from re-layout");
            Devices.Pointer(107, 200, 0, true); Tick(); Check(Devices.Active, "slow real motion");
            Devices.DisconnectKeyboard(); Check(Devices.HardwarePointerActive && Devices.Active, "independent mouse");
            Devices.ChangeKey(26, true); Devices.DisconnectPointer(); Check(Devices.Active && Tick().IsKeyDown(Keys.W), "independent keyboard");
            Devices.Reset(); Check(!Devices.Active && !Devices.SuppressHeldPad, "suspend");
        });
        Test("cursor ownership follows hardware pointer input without a keyboard-only takeover", () =>
        {
            Tap(26); Tick(); Check(Devices.Active && !Devices.HardwarePointerActive, "keyboard only");
            Devices.Pointer(3, 4, 0, true); Tick(); Check(Devices.HardwarePointerActive, "hover");
            Devices.UseTouchOrController(); Tick(); Check(!Devices.HardwarePointerActive, "touch or controller");
            Devices.Scroll(3); Check(!Devices.HardwarePointerActive, "trackpad noise");
            Devices.Scroll(29); Check(Devices.HardwarePointerActive, "trackpad scroll");
            Devices.DisconnectPointer(); Tick(); Check(!Devices.HardwarePointerActive, "pointer removed");
            Devices.Pointer(4, 5, 1, false); Devices.Reset(); Tick();
            Check(!Devices.HardwarePointerActive && mouse.LeftButton == ButtonState.Released, "background");
        });
        Test("region and recognizer share a hover edge and never generate buttons", () =>
        {
            Devices.ViewHover(160, 150, 320, 300); Tick();
            Devices.ViewHover(200, 160, 400, 320, region: true);
            Devices.ViewHover(200, 160, 400, 320); Tick();
            Check(Devices.GetHoverMovement(out var old, out var now) && old == new Point(320,300) &&
                now == new Point(400,320) && mouse.LeftButton == ButtonState.Released, "one delivered hover");
            Tick(); Check(!Devices.GetHoverMovement(out _,out _), "no duplicate or idle edge");
            Devices.ViewHover(.5f,.5f,1,1,region:true); Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 400 && mouse.Y == 320, "region query cannot manufacture corner hover");
            Devices.UseTouchOrController();
            Devices.ViewHover(220, 180, 440, 360, region:true); Tick();
            Check(!Devices.Active && mouse.X == 400, "layout query cannot take over from finger");
            Devices.ViewHover(220,180,440,360); Tick();
            Devices.Pointer(130,110,1,false); Tick();
            Check(!Devices.GetHoverMovement(out _,out _) && mouse.LeftButton==ButtonState.Pressed, "click kept separate");
        });
        Test("a late region query cannot replace the last real movement in a burst", () =>
        {
            Devices.ViewHover(160, 150, 320, 300); Tick();
            Devices.ViewHover(200, 160, 400, 320);
            Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
            Check(mouse.X == 400 && mouse.Y == 320 && Devices.HasActiveHover, "stale region");
            Devices.ViewHover(210, 160, 420, 320, region: true);
            Devices.ViewHover(210, 160, 420, 320);
            Devices.ViewHover(205, 160, 410, 320, region: true); Tick();
            Check(mouse.X == 420, "confirmed region takes priority");
            Devices.ViewHover(220, 160, 440, 320, region: true);
            Devices.ViewHover(230, 160, 460, 320, region: true); Tick();
            Check(mouse.X == 460 && Devices.HasActiveHover, "new region-only position");
            Devices.ViewHover(225, 160, 450, 320);
            Devices.ViewHover(220, 160, 440, 320);
            Devices.Pointer(400, 300, 1, false); Tick();
            Check(mouse.X == 400 && Devices.PrimaryPressed && !Devices.HasActiveHover, "press wins");
        });
        Test("press bounds survive an out-and-back between updates and early delivery", () =>
        {
            Devices.Pointer(50,50,1,false);
            Devices.Pointer(190,20,9,false);
            Devices.Pointer(45,52,9,false);
            Tick();
            uint contact=Devices.PrimaryContact;
            Check(Devices.TryGetPrimaryPath(contact,out var lo,out var hi,out var down) &&
                down && lo==new Point(45,20) && hi==new Point(190,52), "excursion before menu arm");
            Tick();
            Check(mouse.X==45 && mouse.Y==52, "movement still coalesced");
            Devices.Pointer(48,49,0,false);
            Check(Devices.TryGetPrimaryPath(contact,out _,out _,out down) && !down,"release before update");
            Devices.Pointer(34,37,1,false); Tick(); Tick();
            Check(Devices.PrimaryContact!=contact &&
                Devices.TryGetPrimaryPath(Devices.PrimaryContact,out lo,out hi,out down) &&
                down && lo==hi && hi==new Point(34,37), "fresh path");
            Check(Devices.TryGetPrimaryPath(contact,out lo,out hi,out down) && !down && hi.X==190, "old contact retained");
            Devices.UseTouchOrController();
            Check(!Devices.TryGetPrimaryPath(contact,out _,out _,out _),"handoff invalidates previous path");
        });
        Test("return to source retains drag extent without magnifying click jitter", () =>
        {
            Devices.Pointer(110,110,1,false); Tick();
            uint id=Devices.PrimaryContact;
            Devices.Pointer(109,112,9,false); Devices.Pointer(110,110,0,false); Tick(); Tick();
            Check(Devices.TryGetPrimaryPath(id,out var lo,out var hi,out var held) && !held &&
                lo==new Point(109,110) && hi==new Point(110,112),"jitter at source");
            Devices.Pointer(110,110,1,false); Tick();
            id=Devices.PrimaryContact;
            Devices.Pointer(110,390,9,false); Devices.Pointer(110,110,9,false);
            Devices.Pointer(110,110,0,false); Tick(); Tick();
            Check(Devices.TryGetPrimaryPath(id,out lo,out hi,out held) && !held &&
                hi.Y==390 && mouse.Y==110,"left and returned to source");
            Devices.DisconnectPointer();
            Check(!Devices.TryGetPrimaryPath(id,out _,out _,out _),"no drop on disconnect");
        });
        Test("a delayed layout echo cannot undo the last delivered hover", () =>
        {
            for (int delay = 1; delay <= 3; delay++)
            {
                Devices.ViewHover(160, 150, 320, 300); Tick();
                Devices.ViewHover(200, 160, 400, 320); Tick();
                for (int frame = 1; frame < delay; frame++) Tick();
                Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
                Check(mouse.X == 400 && mouse.Y == 320 && !Devices.HasActiveHover &&
                    !Devices.PrimaryPressed && !Devices.SecondaryPressed, $"old region at update {delay}");
                Devices.ViewHover(160, 150, 320, 300); Tick();
                Check(mouse.X == 320 && mouse.Y == 300 && Devices.HasActiveHover, "deliberate reversal");
            }
        });
        Test("overlay rounding and duplicate stale queries do not replace a real hover", () =>
        {
            for (int delay=1;delay<=3;delay++)
            foreach (int offset in new[]{-2,-1,1,2})
            {
                Devices.ViewHover(160,150,320,300); Tick();
                Devices.ViewHover(200,160,400,320); Tick();
                for (int i=1;i<delay;i++) Tick();
                for (int i=0;i<2;i++) Devices.ViewHover(160,150,320+offset,300-offset,true);
                Tick();
                Check(mouse.X==400 && mouse.Y==320 && !Devices.HasActiveHover,"old overlay burst");
                Devices.ViewHover(160,150,320+offset,300-offset); Tick();
                Check(mouse.X==320+offset && mouse.Y==300-offset,"immediate genuine reversal");
            }
        });
        Test("small movements and new coordinates remain reachable after overlay rounding", () =>
        {
            Devices.ViewHover(160,150,320,300); Tick();
            Devices.ViewHover(161,150,322,300); Tick();
            Devices.ViewHover(160.5f,150,321,300,true); Tick();
            Check(mouse.X==321,"fine control");
            Devices.ViewHover(160,150,320,300); Tick();
            Devices.ViewHover(200,160,400,320); Tick();
            Devices.ViewHover(161,150,322,300,true); Tick();
            Devices.ViewHover(160,150,319,300,true); Tick();
            Check(mouse.X==400,"two different echoes");
            Devices.ViewHover(160,150,319,300,true); Tick();
            Check(mouse.X==319,"stable confirmation");
            Devices.ViewHover(160,150,320,300); Tick();
            Devices.ViewHover(200,160,400,320); Tick();
            Devices.ViewHover(160,150,323,300,true); Tick();
            Check(mouse.X==323,"new position");
        });
        Test("a short layout guard lets new regions, clicks and confirmed returns through", () =>
        {
            Devices.ViewHover(160, 150, 320, 300); Tick();
            Devices.ViewHover(200, 160, 400, 320); Tick();
            Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
            Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
            Check(mouse.X == 320 && Devices.HasActiveHover, "repeated region-only return");
            Devices.ViewHover(230, 160, 460, 320, region: true); Tick();
            Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
            Check(mouse.X == 320 && Devices.HasActiveHover, "region-only sweep and reversal");
            Devices.ViewHover(230, 160, 460, 320); Tick();
            Devices.ViewHover(240, 160, 480, 320); Tick();
            Devices.ViewHover(250, 160, 500, 320, region: true);
            Devices.ViewHover(230, 160, 460, 320, region: true); Tick();
            Check(mouse.X == 460, "region-only reversal in a new burst");
            Devices.ViewHover(190, 150, 380, 300); Tick();
            Devices.ViewHover(210, 150, 420, 300); Tick();
            Devices.ViewHover(190, 150, 380, 300, region: true);
            Devices.Pointer(380, 300, 1, false); Tick();
            Check(mouse.X == 380 && Devices.PrimaryPressed && !Devices.HasActiveHover, "click at prior slot");
            Devices.Pointer(420, 300, 1 | Devices.ContinuingContact, false); Tick();
            Check(mouse.X == 420 && mouse.LeftButton == ButtonState.Pressed, "drag");
        });
        Test("region history expires after three updates and ends on handoff", () =>
        {
            Devices.ViewHover(160, 150, 320, 300); Tick();
            Devices.ViewHover(200, 160, 400, 320); Tick();
            Tick(); Tick(); Tick();
            Devices.ViewHover(160, 150, 320, 300, region: true); Tick();
            Check(mouse.X == 320 && Devices.HasActiveHover, "expired");
            Devices.ViewHover(210, 150, 420, 300); Tick();
            Devices.ViewHover(240, 150, 480, 300); Tick();
            Devices.UseTouchOrController(); Tick();
            Devices.ViewHover(210, 150, 420, 300, region: true); Tick();
            Check(!Devices.Active && mouse.X == 480, "touch owns the game");
            Devices.ViewHover(210, 150, 420, 300); Tick();
            Devices.ViewHover(240, 150, 480, 300, region: true); Tick();
            Check(mouse.X == 480 && Devices.HasActiveHover, "first movement of a new session");
        });
        Test("a layout query after a touch and a key cannot reclaim mouse ownership", () =>
        {
            Devices.ViewHover(180, 140, 360, 280); Tick();
            Devices.UseTouchOrController(); Tick();
            Devices.ChangeKey(26, true); Tick();
            Devices.ViewHover(180, 140, 360, 280, region: true); Tick();
            Check(Devices.Active && !Devices.HardwarePointerActive && !Devices.HasActiveHover, "keyboard alone");
            Devices.ViewHover(185, 140, 370, 280); Tick();
            Check(Devices.HasActiveHover && mouse.X == 370, "real mouse can take over");
        });
        Test("only a delivered hover from the active pointer can wake a HUD tooltip", () =>
        {
            Devices.Pointer(320, 300, 0, true); Tick();
            Check(Devices.HasActiveHover, "first movement");
            Devices.Editing = true;
            Check(!Devices.HasActiveHover, "text field");
            Devices.Editing = false; Tick();
            Check(!Devices.HasActiveHover, "idle");
            Devices.Pointer(325, 300, 1, false); Tick();
            Check(!Devices.HasActiveHover, "click");
            Devices.Pointer(325, 300, 0, false); Tick();
            Devices.Pointer(340, 300, 0, true); Devices.DisconnectPointer(); Tick();
            Check(mouse.X == 340 && !Devices.HasActiveHover, "last position of removed pointer");
            Devices.ViewHover(170, 150, 340, 300); Tick();
            Check(Devices.HasActiveHover && !Devices.GetHoverMovement(out _, out _), "new session at the same slot");
            Devices.Pointer(400, 300, 0, true); Tick(); Devices.UseTouchOrController();
            Check(!Devices.HasActiveHover, "touch handoff");
        });
        Test("a transient origin cannot replace an undelivered hover on disconnect", () =>
        {
            Devices.ViewHover(665.5f, 383.5f, 1331, 767);
            Devices.ViewHover(.5f, .5f, 1, 1);
            Devices.DisconnectPointer();
            Devices.ConfirmHover(long.MaxValue);
            Tick();
            Check(mouse.X == 1331 && mouse.Y == 767 && !Devices.Active, "last valid position");
            Devices.ViewHover(.5f, .5f, 1, 1);
            Devices.EndHover();
            Devices.ConfirmHover(long.MaxValue);
            Tick();
            Check(mouse.X == 1331 && mouse.Y == 767 && !Devices.Active, "no reconnect on hover exit");
        });
        Test("a new slot or scroll supersedes a pending corner", () =>
        {
            Devices.ViewHover(428, 269, 856, 538); Tick();
            Devices.ViewHover(8.5f, 8.5f, 17, 17); Tick();
            Check(mouse.X == 856 && mouse.Y == 538, "no intermediate jump");
            Devices.ViewHover(374, 269, 748, 538);
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 748 && mouse.Y == 538, "new slot");
            Devices.ViewHover(.5f, .5f, 1, 1);
            Devices.Scroll(1, discrete: true);
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 748 && mouse.Y == 538 && Math.Abs(mouse.ScrollWheelValue) == 120, "wheel");
        });
        Test("deliberate corner hover, motion along either edge, clicks and drags remain reachable", () =>
        {
            Devices.ViewHover(16, 15, 32, 30); Tick();
            Devices.ViewHover(.5f, .5f, 1, 1); Tick();
            Check(mouse.X == 1 && mouse.Y == 1, "approach");
            Devices.ViewHover(0, 250, 0, 500); Tick();
            Check(mouse.X == 0 && mouse.Y == 500, "left edge");
            Devices.ViewHover(280, 0, 560, 0); Tick();
            Check(mouse.X == 560 && mouse.Y == 0, "top edge");
            Devices.ViewHover(0, 0, 0, 0);
            Devices.ViewHover(1, 2, 2, 4);
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 2 && mouse.Y == 4, "settled at corner");
            Devices.ViewHover(374, 269, 748, 538); Tick();
            Devices.ViewHover(0, 0, 0, 0);
            Devices.Pointer(1, 1, 1, false); Tick();
            Check(mouse.X == 1 && mouse.Y == 1 && mouse.LeftButton == ButtonState.Pressed, "click");
            Devices.Pointer(3, 5, 1 | Devices.ContinuingContact, false); Tick();
            Devices.Pointer(3, 5, 0, false); Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 3 && mouse.Y == 5 && mouse.LeftButton == ButtonState.Released, "release");
        });
        Test("corner candidate cannot steal focus after handoff or background", () =>
        {
            Devices.ViewHover(428, 269, 856, 538); Tick();
            Devices.ViewHover(0, 0, 0, 0); Devices.UseTouchOrController();
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 856 && !Devices.Active, "touch");
            Devices.ViewHover(0, 0, 0, 0); Devices.ObservePad(1, 0, 0);
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 856 && !Devices.Active, "gamepad");
            Devices.ViewHover(0, 0, 0, 0); Devices.Reset();
            Devices.ConfirmHover(long.MaxValue); Tick();
            Check(mouse.X == 856 && !Devices.Active, "reset");
        });
        Test("removing one mouse preserves the other pointer and its proven buttons", () =>
        {
            Devices.ViewHover(200, 120, 400, 240);
            Devices.RemovePointer(true, 0);
            Tick();
            Check(Devices.Active && Devices.HardwarePointerActive && mouse.X == 400, "surviving trackpad");
            Devices.Pointer(402, 238, 1, false); Tick();
            Check(!Devices.RemovePointer(true, 1), "drag belongs to surviving device");
            Tick();
            Check(mouse.LeftButton == ButtonState.Pressed, "held button");
            Devices.Pointer(410, 244, 0, false); Tick();
            Check(mouse.LeftButton == ButtonState.Released && mouse.X == 410, "normal drop");
            Devices.ConfigureBindings("", true);
            Devices.Pointer(424, 250, 1, false); Tick();
            Check(mouse.RightButton == ButtonState.Pressed && !Devices.RemovePointer(true, 1), "swapped buttons");
        });
        Test("removing the drag owner cancels the drop and touch may take over immediately", () =>
        {
            Devices.Pointer(100, 200, 1, false); Tick();
            Devices.Pointer(160, 204, 1 | Devices.ContinuingContact, false);
            Check(Devices.RemovePointer(true, 0), "cancel unproven drag");
            Devices.Pointer(333, 230, Devices.ContinuingContact, false);
            Devices.Pointer(333, 230, 0, false); Tick();
            Check(mouse.LeftButton == ButtonState.Released && mouse.X == 100 && Devices.HardwarePointerActive, "no stale release");
            Devices.UseTouchOrController();
            Devices.QueuePointer(45, 55, 1, false); Tick();
            Check(!Devices.Active && mouse.X == 45 && mouse.LeftButton == ButtonState.Pressed, "finger owns click");
            Devices.QueuePointer(45, 55, 0, false); Tick();
            Devices.ViewHover(136, 89, 272, 178); Tick();
            Check(Devices.HardwarePointerActive && mouse.X == 272, "trackpad resumes without a click");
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
        Test("PC wheel maps upward content motion to the previous slot and keeps fractional deltas", () =>
        {
            Devices.Scroll(-17); Tick(); Check(mouse.ScrollWheelValue == 0, "partial up");
            Devices.Scroll(-15); Tick(); Check(mouse.ScrollWheelValue == 120, "previous");
            Devices.Scroll(32); Tick(); Check(mouse.ScrollWheelValue == 0, "next");
            Devices.Scroll(15); Devices.Configure(true, true, 1, "off", pcScroll: false);
            Devices.Scroll(17); Tick(); Check(mouse.ScrollWheelValue == 0, "no pending delta across changes");
            Devices.Scroll(15); Tick(); Check(mouse.ScrollWheelValue == 120, "system direction");
        });
        Test("wheel fractional movement, sign, sensitivity and independent delivery", () =>
        {
            Devices.Configure(true, true, 1, "off", pcScroll: false);
            Devices.Scroll(10); Devices.Scroll(21); Tick(); Check(mouse.ScrollWheelValue == 0, "partial notch");
            Devices.Scroll(1); Devices.Pointer(20,30,2,false); Tick();
            Check(mouse.ScrollWheelValue == 120 && mouse.RightButton == ButtonState.Pressed, "notch");
            Devices.Scroll(-64); Tick(); Check(mouse.ScrollWheelValue == 0, "reverse");
            Tick(); Check(mouse.ScrollWheelValue == -120, "second detent");
            Devices.Configure(true,true,.25,"off", pcScroll: false);
            for (int i=0;i<3;i++) { Devices.Scroll(32,true); Tick(); }
            Check(mouse.ScrollWheelValue == -120 && !Devices.Active, "minimum gain");
            Devices.Scroll(32,true); Tick(); Check(mouse.ScrollWheelValue==0, "four quarter-steps");
            Devices.Configure(true,true,4,"off", pcScroll: false);
            Devices.Scroll(32);
            for (int i=1;i<=4;i++) { Tick(); Check(mouse.ScrollWheelValue==120*i, "maximum gain"); }
        });
        Test("wheel bursts do not collapse, reverse or leak across handoffs and pages", () =>
        {
            for(int i=0;i<3;i++) Devices.Scroll(-2,true);
            for(int i=1;i<=3;i++) { Tick(); Check(mouse.ScrollWheelValue==i*120, "three distinct deltas"); }
            Devices.Scroll(-1e6); for(int i=0;i<12;i++) Tick();
            Check(mouse.ScrollWheelValue==1080, "bounded fling");
            Devices.Scroll(-160); Tick(); Devices.Scroll(1,true); Tick(); Tick();
            Check(mouse.ScrollWheelValue==1080, "instant reversal");
            Devices.Scroll(-128); Devices.UseTouchOrController(); Tick();
            Devices.Scroll(-31); Devices.ObservePad(1,0,0); Devices.Scroll(-1); Tick();
            Devices.Scroll(-128); Devices.CancelScroll(); Tick();
            Check(mouse.ScrollWheelValue==1080, "cancel full and fractional movement");
        });
        Test("quick Shift plus primary presents modifier before backpack or shop click", () =>
        {
            Devices.Pointer(91,81,5,false); Devices.Pointer(91,81,0,false);
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.LeftButton==ButtonState.Released,"prime Shift");
            Check(Tick().IsKeyDown(Keys.LeftShift) && mouse.LeftButton==ButtonState.Pressed,"click");
            Check(Tick().IsKeyUp(Keys.LeftShift) && mouse.LeftButton==ButtonState.Released,"release");
        });
        Test("delayed and held tool uses follow only the game-accepted primary sample", () =>
        {
            Devices.Pointer(75,19,1,false); Tick();
            var accepted=mouse;
            Devices.Pointer(94,34,1 | Devices.ContinuingContact,false); Tick();
            var old=mouse;
            Check(Devices.AlignWorldPress(ref old,action:accepted,primary:true) && old.X==75 && old.Y==19, "first");
            Check(Devices.AlignWorldPress(ref old,action:mouse,primary:true) && old.X==94 && old.Y==34, "held");
            Devices.Pointer(94,34,0,false); Tick();
            Check(!Devices.AlignWorldPress(ref old,action:mouse,primary:true), "no primary from keyboard");
            Devices.UseTouchOrController();
            Check(!Devices.AlignWorldPress(ref old,action:accepted,primary:true), "cancel on handoff");
        });
        Test("world mouse hands off to fingers without a phantom click or W release", () =>
        {
            Devices.ChangeKey(26,true);
            Devices.Pointer(99,18,1,false); Devices.Pointer(99,18,0,false);
            Check(Tick().IsKeyDown(Keys.W) && Devices.MouseOwnsWorld && Devices.PrimaryPressed, "attack");
            Check(Tick().IsKeyDown(Keys.W) && Devices.PrimaryReleased, "walking");
            Devices.Pointer(5,11,2,false); Tick();
            var old=default(MouseState);
            Check(Devices.SecondaryPressed && Devices.AlignWorldPress(ref old,action:mouse), "block");
            old=mouse;
            Tick();
            Check(!Devices.SecondaryPressed && !Devices.AlignWorldPress(ref old,action:mouse), "held block");
            Devices.UseTouchOrController();
            Tick();
            Check(!Devices.MouseOwnsWorld && mouse.RightButton==ButtonState.Released, "touch");
        });
        Test("Option selects with the new cursor tile before a rapid click", () =>
        {
            Devices.Pointer(140,208,1|Devices.OptionModifier,false);
            Devices.Pointer(140,208,0,false);
            Check(Tick().IsKeyDown(Keys.LeftAlt) && !Devices.PrimaryPressed &&
                mouse.X==140 && mouse.Y==208 && mouse.LeftButton==ButtonState.Released, "prime");
            Check(Tick().IsKeyDown(Keys.LeftAlt) && Devices.PrimaryPressed, "select");
            Check(Tick().IsKeyUp(Keys.LeftAlt) && Devices.PrimaryReleased, "released");
            Devices.PreviewBeforePrimary=()=>true;
            Devices.Pointer(215,43,1,false); Devices.Pointer(215,43,0,false);
            Tick(); Check(!Devices.PrimaryPressed && mouse.X==215 && mouse.Y==43, "target");
            Check(Tick().IsKeyUp(Keys.LeftAlt) && Devices.PrimaryPressed, "place");
            Tick(); Check(Devices.PrimaryReleased, "released target");
            Devices.Pointer(215,43,1,false); Tick(); Check(Devices.PrimaryPressed, "same tile");
        });
        Test("Option chords preserve sides and do not survive input cancellation", () =>
        {
            Devices.ChangeKey(230,true);
            Devices.Pointer(120,100,1|Devices.OptionModifier,false);
            var frame=Tick();
            Check(frame.IsKeyDown(Keys.RightAlt) && frame.IsKeyUp(Keys.LeftAlt) && Devices.PrimaryPressed, "right Alt");
            Devices.Pointer(120,100,0,false); Devices.ChangeKey(230,false); Tick();
            Devices.ChangeKey(226,true); Devices.Pointer(35,37,1,false); Devices.ChangeKey(226,false);
            Check(Tick().IsKeyDown(Keys.LeftAlt) && !Devices.PrimaryPressed, "physical Option");
            Check(Tick().IsKeyDown(Keys.LeftAlt) && Devices.PrimaryPressed, "quick release");
            Devices.Pointer(35,37,0,false); Tick();
            Devices.Pointer(54,55,1|Devices.OptionModifier,false); Tick();
            Devices.UseTouchOrController();
            Check(Tick().IsKeyUp(Keys.LeftAlt) && !Devices.PrimaryPressed && mouse.LeftButton==ButtonState.Released, "cancel");
        });
        Test("wheel detents ignore acceleration and trackpad reversals start clean", () =>
        {
            Devices.Scroll(-2,true); Tick(); Check(mouse.ScrollWheelValue == 120, "short detent");
            Devices.Scroll(200,true); Tick(); Check(mouse.ScrollWheelValue == 0, "accelerated detent");
            Devices.Scroll(-31); Devices.Scroll(32); Tick(); Check(mouse.ScrollWheelValue == -120, "reverse immediately");
        });
        Test("cancel, handoff and release cannot synthesize a slot drop", () =>
        {
            Devices.Pointer(50,50,1,false); Tick(); Check(Devices.PrimaryPressed, "begin");
            Devices.Pointer(90,50,Devices.CancelContact,false); Tick();
            Check(!Devices.PrimaryReleased && mouse.LeftButton==ButtonState.Released, "cancel");
            Devices.Pointer(50,50,1,false); Tick(); Devices.Pointer(90,50,0,false); Tick();
            Check(Devices.PrimaryReleased, "real release"); Tick(); Check(!Devices.PrimaryReleased, "one shot");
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
        Test("stick release skips chat without consuming long presses or keyboard chat", () =>
        {
            foreach (bool keyboard in new[] { true, false })
            {
                Devices.Configure(keyboard, true, 1, "cmd-period");
                Check(!Devices.IsStickChatRelease(0, 250, false), "axis movement only");
                Check(!Devices.IsStickChatRelease(16, 250, true), "still held");
                Check(Devices.IsStickChatRelease(16, 250, false), "one-tick click");
                Check(Devices.IsStickChatRelease(249, 250, false), "short release");
                Check(!Devices.IsStickChatRelease(250, 250, false), "emote threshold");
                Check(!Devices.IsStickChatRelease(300, 250, true), "emote still held");
            }
            Devices.Configure(true, true, 1, "cmd-period");
            Tap(40); Check(Tick().IsKeyDown(Keys.Enter), "keyboard chat stays available");
        });
        Test("idle menu wake is issued before the next input update", () =>
        {
            int requests=0;
            Devices.MenuInput=()=>requests++;
            try
            {
                Devices.ViewHover(80,80,160,160);
                Check(requests==1,"immediate hover");
                Tick();
                Devices.ViewHover(80,80,160,160);
                Devices.ViewHover(150,80,300,160,true); Tick();
                Check(requests==1,"ignore queries and duplicates");
                Devices.Pointer(300,160,1,false);
                Check(requests==2,"press on same spot");
                Tick(); Devices.Pointer(300,160,0,false); Tick();
                Devices.Scroll(1,true);
                Check(requests==4,"release and wheel");
                Tick(); Devices.Editing=true;
                Devices.ViewHover(200,80,400,160); Devices.Scroll(1,true);
                Check(requests==4,"typing does not wake menus");
            }
            finally { Devices.MenuInput=null; Devices.Editing=false; }
        });
        Test("menu activity follows real movement, holds and scroll, not layout or touch", () =>
        {
            Devices.ViewHover(80,80,160,160); Tick();
            Check(Devices.PointerInteracting,"first hover");
            Tick(); Check(!Devices.PointerInteracting,"stationary");
            Devices.ViewHover(130,130,260,260,true); Tick();
            Check(!Devices.PointerInteracting,"layout only");
            Devices.Pointer(110,110,1,false); Tick(); Tick();
            Check(Devices.PointerInteracting,"held drag");
            Devices.Pointer(130,145,0,false); Tick();
            Check(Devices.PointerInteracting,"release");
            Tick(); Check(!Devices.PointerInteracting,"released");
            Devices.Scroll(1,true); Tick();
            Check(Devices.PointerInteracting,"wheel");
            Devices.UseTouchOrController(); Tick();
            Check(!Devices.PointerInteracting,"touch");
        });
        Test("mod scroll consumes drag without tapping a checkbox or slider", () =>
        {
            var g = new ModMenuGesture();
            g.Begin(100, 200, false);
            Check(g.Kind == ModMenuGesture.Mode.Tap, "stationary");
            Check(g.Drag(109, 192) == 0 && g.Kind == ModMenuGesture.Mode.Pending, "ignore jitter");
            Check(g.Drag(102, 137) == 0 && g.Kind == ModMenuGesture.Mode.Scroll, "no short tap");
            Check(g.Drag(199, 68) == -2 && g.Kind == ModMenuGesture.Mode.Scroll, "retain direction");
            Check(g.Drag(186, 136) == 1, "reverse scroll");
        });
        Test("CJB item swipes never press the item, arrows still tap", () =>
        {
            var g = new ModMenuGesture();
            g.Begin(100, 200, false, scrollOnly: true);
            Check(g.Kind == ModMenuGesture.Mode.Tap, "arrow");
            Check(g.Drag(131, 196) == 0 && g.Kind == ModMenuGesture.Mode.Pending, "no item");
            Check(g.Drag(127, 70) == -2 && g.Kind == ModMenuGesture.Mode.Scroll, "page down");
            Check(g.Drag(126, 140) == 1, "page up");
            g.Begin(300, 12, false);
            Check(g.Drag(333, 9) == 0 && g.Kind == ModMenuGesture.Mode.Control, "normal slider");
        });
        Test("mod controls retain drag and reset for a new touch", () =>
        {
            var g = new ModMenuGesture();
            g.Begin(20, 20, false);
            Check(g.Drag(44, 22) == 0 && g.Kind == ModMenuGesture.Mode.Control, "horizontal");
            Check(g.Drag(41, 133) == 0 && g.Kind == ModMenuGesture.Mode.Control, "stay horizontal");
            g.Begin(20, 20, true);
            Check(g.Drag(21, 121) == 0 && g.Kind == ModMenuGesture.Mode.Control, "thumb");
            g.Begin(20, 20, false);
            Check(g.Kind == ModMenuGesture.Mode.Tap && g.Drag(20, 148) == 2, "new stream");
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
