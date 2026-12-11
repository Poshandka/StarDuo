using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Input
{
    // UIKit, the GCKeyboard handler and the hosted game loop run on the main queue.
    // Only the companion's independent one-shot producer needs synchronization.
    public static class HostedInputDevices
    {
        public static bool Enabled { get; private set; }
        public static bool PointerEnabled { get; private set; }
        public static bool Active { get; private set; }
        public static Action<bool> ModeChanged { get; set; }
        public static bool Editing { get; set; }

        private static bool periodEscape, graveEscape;
        private static readonly Keys[] bindings = new Keys[232];
        private static readonly Queue<Keys> pulses = new Queue<Keys>(16);
        private static KeyboardState held, observed, newPresses;
        private static volatile bool keyboardDirty;
        private static bool releasePulse;
        internal static KeyboardState KeyboardFrame { get; private set; }

        public static void Configure(bool enabled, bool tablet, double gain, string escape)
        {
            Reset();
            Enabled = enabled;
            PointerEnabled = enabled && tablet;
            periodEscape = escape != "off";
            graveEscape = escape == "grave";
            scrollGain = double.IsFinite(gain) ? Math.Clamp(gain, .25, 4) : 1;
        }

        private static readonly Keys[] usages = BuildUsageTable();

        internal static Keys FromUsage(int usage) => (uint)usage < usages.Length ? usages[usage] : Keys.None;

        private static Keys[] BuildUsageTable()
        {
            var table = new Keys[232];
            for (int i = 0; i < 26; i++) table[4 + i] = Keys.A + i;
            for (int i = 0; i < 9; i++)
            {
                table[30 + i] = Keys.D1 + i;
                table[89 + i] = Keys.NumPad1 + i;
            }
            for (int i = 0; i < 12; i++) table[58 + i] = Keys.F1 + i;
            new[] {
                Keys.D0, Keys.Enter, Keys.Escape, Keys.Back, Keys.Tab, Keys.Space,
                Keys.OemMinus, Keys.OemPlus, Keys.OemOpenBrackets, Keys.OemCloseBrackets,
                Keys.OemPipe, Keys.OemPipe, Keys.OemSemicolon, Keys.OemQuotes, Keys.OemTilde,
                Keys.OemComma, Keys.OemPeriod, Keys.OemQuestion, Keys.CapsLock
            }.CopyTo(table, 39);
            new[] {
                Keys.PrintScreen, Keys.Scroll, Keys.Pause, Keys.Insert, Keys.Home, Keys.PageUp,
                Keys.Delete, Keys.End, Keys.PageDown, Keys.Right, Keys.Left, Keys.Down, Keys.Up,
                Keys.NumLock, Keys.Divide, Keys.Multiply, Keys.Subtract, Keys.Add, Keys.Enter
            }.CopyTo(table, 70);
            table[98] = Keys.NumPad0;
            table[99] = Keys.Decimal;
            table[100] = Keys.OemBackslash;
            table[101] = Keys.Apps;
            table[103] = Keys.OemPlus;
            table[133] = Keys.Separator;
            new[] {
                Keys.LeftControl, Keys.LeftShift, Keys.LeftAlt, Keys.LeftWindows,
                Keys.RightControl, Keys.RightShift, Keys.RightAlt, Keys.RightWindows
            }.CopyTo(table, 224);
            return table;
        }

        private static void SetActive(bool active)
        {
            if (Active == active) return;
            Active = active;
            ModeChanged?.Invoke(active);
        }

        public static void ChangeKey(int usage, bool down)
        {
            if (!Enabled || (uint)usage >= bindings.Length) return;
            Keys key = bindings[usage];
            if (down == (key != Keys.None)) return;
            if (down)
            {
                key = FromUsage(usage);
                if (key == Keys.None) return;
                if (key == Keys.LeftWindows || key == Keys.RightWindows)
                {
                    // A shortcut must not leak an already held movement key into the game.
                    if (!held.IsKeyDown(Keys.LeftWindows) && !held.IsKeyDown(Keys.RightWindows))
                        ClearPhysicalKeys();
                }
                else if (held.IsKeyDown(Keys.LeftWindows) || held.IsKeyDown(Keys.RightWindows))
                {
                    if (!periodEscape || key != Keys.OemPeriod) return;
                    key = Keys.Escape;
                }
                else if (graveEscape && !Editing && key == Keys.OemTilde) key = Keys.Escape;

                bindings[usage] = key;
                held.InternalSetKey(key);
                observed.InternalSetKey(key);
                newPresses.InternalSetKey(key);
                if (key != Keys.LeftWindows && key != Keys.RightWindows) SetActive(true);
            }
            else
            {
                bindings[usage] = Keys.None;
                // Enter, Escape and a few punctuation keys have multiple physical sources.
                if (Array.IndexOf(bindings, key) < 0)
                {
                    held.InternalClearKey(key);
                    if (!newPresses.IsKeyDown(key)) observed.InternalClearKey(key);
                }
            }
            keyboardDirty = true;
            if (HostedTimeline.Enabled) keyEvents++;
        }

        public static void EscapeCommand()
        {
            // A UIKeyCommand has no key-up. Fold it into the same one-update
            // edge as a quick physical press, even if both APIs report it.
            if (!Enabled || Editing || observed.IsKeyDown(Keys.Escape) ||
                KeyboardFrame.IsKeyDown(Keys.Escape)) return;
            SetActive(true);
            observed.InternalSetKey(Keys.Escape);
            newPresses.InternalSetKey(Keys.Escape);
            keyboardDirty = true;
            if (HostedTimeline.Enabled) keyEvents += 2;
        }

        public static void DisconnectKeyboard()
        {
            // A short keyboard session can end between make and Update. Keep
            // just an undelivered cancel, never a held action or movement.
            bool pending = Enabled && !Editing && newPresses.IsKeyDown(Keys.Escape) &&
                KeyboardFrame.IsKeyUp(Keys.Escape);
            ClearPhysicalKeys();
            if (pending)
            {
                observed.InternalSetKey(Keys.Escape);
                newPresses.InternalSetKey(Keys.Escape);
            }
        }

        public static void ClearPhysicalKeys()
        {
            Array.Clear(bindings);
            held = observed = newPresses = KeyboardFrame = default;
            keyboardDirty = true;
        }

        internal static void Pulse(Keys key)
        {
            lock (pulses)
            {
                pulses.Enqueue(key);
                keyboardDirty = true;
            }
        }

        internal static void AdvanceKeys()
        {
            if (!keyboardDirty) return;
            lock (pulses)
            {
                // observed retains even a press released between adjacent fixed updates.
                var frame = observed;
                observed = held;
                newPresses = default;
                if (releasePulse) releasePulse = false;
                else if (pulses.Count != 0)
                {
                    frame.InternalSetKey(pulses.Dequeue());
                    releasePulse = true;
                }
                KeyboardFrame = frame;
                keyboardDirty = frame != held || releasePulse || pulses.Count != 0;
            }
        }

        public static void Reset()
        {
            ClearPhysicalKeys();
            lock (pulses)
            {
                pulses.Clear();
                releasePulse = false;
            }
            CancelPointer();
            SetActive(false);
        }

        public static void DisconnectPointer()
        {
            if (!PointerEnabled || !Active) return;
            // A short pointer session can end before the next Update. Deliver its
            // final hover but never replay a click, drag, wheel or pending chord.
            var last = count != 0 ? samples[(next + count - 1) & (samples.Length - 1)] : default;
            CancelPointer();
            if (last.Hover)
            {
                samples[0] = last;
                count = 1;
            }
            SetActive(false);
        }

        public static void UseTouchOrController()
        {
            // A real handoff still supersedes an unconsumed disconnected hover.
            if (!Active && (count == 0 || !samples[next].Hover)) return;
            CancelPointer();
            SetActive(false);
        }

        private struct PointerSample
        {
            internal int X, Y, Buttons;
            internal bool Movement, ShiftSecondary, Hover;
        }

        // Movement coalesces in place. Preserve a down/up pair even if both arrived
        // between updates. On extreme overflow preserve the newest physical state.
        private static readonly PointerSample[] samples = new PointerSample[256];
        private static int next, count, hardwareButtons, wheel;
        private static bool releaseButtons;
        private static double scrollGain = 1, scrollRemainder;
        private const double PointsPerNotch = 32;

        internal static void QueuePointer(int x, int y, int buttons, bool movement, bool shiftSecondary = false, bool hover = false)
        {
            int last = (next + count - 1) & (samples.Length - 1);
            if (count != 0 && movement && samples[last].Movement && samples[last].Buttons == buttons)
            {
                samples[last].X = x;
                samples[last].Y = y;
                samples[last].Hover = hover;
                return;
            }
            if (count == samples.Length)
            {
                if (movement) return;
                count--;
            }
            int index = (next + count++) & (samples.Length - 1);
            samples[index] = new PointerSample { X = x, Y = y, Buttons = buttons, Movement = movement, ShiftSecondary = shiftSecondary, Hover = hover };
        }

#if IOS
        public static void PointerInView(UIKit.UIView view, float x, float y, int buttons, bool hover)
        {
            if (!PointerEnabled || !(view is iOSGameView canvas)) return;
            var pixel = canvas.GetOffsetPosition(new Vector2(x, y), true);
            Pointer((int)pixel.X, (int)pixel.Y, buttons, hover);
        }

        internal static bool HandleIndirect(iOSGameView view, UIKit.UITouch touch, UIKit.UIEvent evt)
        {
            if (!PointerEnabled || touch.Type != UIKit.UITouchType.IndirectPointer) return false;
            var position = touch.LocationInView(view);
            int mask = touch.Phase == UIKit.UITouchPhase.Ended || touch.Phase == UIKit.UITouchPhase.Cancelled
                ? 0 : (int)evt.ButtonMask & 3;
            if ((mask & 2) != 0 && (evt.ModifierFlags & UIKit.UIKeyModifierFlags.Shift) != 0) mask |= 4;
            PointerInView(view, (float)position.X, (float)position.Y, mask, false);
            return true;
        }
#endif

        public static void Pointer(int x, int y, int buttons, bool hover)
        {
            if (!PointerEnabled || (hover && hardwareButtons != 0)) return;
            bool shiftSecondary = (buttons & 2) != 0 && (hardwareButtons & 2) == 0 &&
                ((buttons & 4) != 0 || held.IsKeyDown(Keys.LeftShift) || held.IsKeyDown(Keys.RightShift));
            buttons &= 3;
            bool movement = buttons == hardwareButtons;
            // A pending hover is superseded by the first down at its new position.
            if (!movement && hardwareButtons == 0 && count > 0)
            {
                var last = samples[(next + count - 1) & (samples.Length - 1)];
                if (last.Movement && last.Buttons == 0) count--;
            }
            hardwareButtons = buttons;
            SetActive(true);
            QueuePointer(x, y, buttons, movement, shiftSecondary, hover);
            if (HostedTimeline.Enabled)
            {
                if (movement) movements++;
                else buttonEdges++;
            }
        }

        public static void Scroll(double points)
        {
            if (!PointerEnabled || points == 0 || !double.IsFinite(points)) return;
            SetActive(true);
            scrollRemainder += points / PointsPerNotch;
            int notches = (int)scrollRemainder;
            scrollRemainder -= notches;
            wheel += (int)(notches * 120 * scrollGain);
            if (HostedTimeline.Enabled) scrollEvents++;
        }

        internal static void AdvancePointer(ref MouseState state)
        {
            if (releaseButtons)
            {
                state.LeftButton = state.RightButton = ButtonState.Released;
                releaseButtons = false;
            }
            if (wheel != 0)
            {
                state.ScrollWheelValue += wheel;
                wheel = 0;
            }
            if (count == 0) return;
            ref var sample = ref samples[next];
            if (sample.ShiftSecondary)
            {
                // InventoryMenu.rightClick reads LeftShift from Game1.oldKBState.
                // A fresh chord needs one keyboard update before its mouse edge.
                // Do not change the physical state or delay an already held Shift.
                observed.InternalSetKey(Keys.LeftShift);
                keyboardDirty = true;
                if (!KeyboardFrame.IsKeyDown(Keys.LeftShift))
                {
                    state.X = sample.X;
                    state.Y = sample.Y;
                    return;
                }
            }
            next = (next + 1) & (samples.Length - 1);
            count--;
            state.X = sample.X;
            state.Y = sample.Y;
            state.LeftButton = (ButtonState)(sample.Buttons & 1);
            state.RightButton = (ButtonState)((sample.Buttons >> 1) & 1);
        }

        internal static void CancelPointer()
        {
            count = next = hardwareButtons = wheel = 0;
            scrollRemainder = 0;
            releaseButtons = true;
        }

        private static int keyEvents, movements, buttonEdges, scrollEvents;
        public static (int Keys, int Movement, int Buttons, int Scroll) TakeCounts()
        {
            var result = (keyEvents, movements, buttonEdges, scrollEvents);
            keyEvents = movements = buttonEdges = scrollEvents = 0;
            return result;
        }
    }
}
