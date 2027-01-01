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
        public static bool HardwarePointerActive { get; private set; }
        public static Action<bool> ModeChanged { get; set; }
        internal static Action MenuInput { get; set; }
        public static bool Editing { get; set; }

        private static bool periodEscape, graveEscape;
        private const ulong LeftAxis = 1UL << 32, RightAxis = 1UL << 33;
        private static ulong manualInputs, suppressedInputs;
        internal static bool SuppressHeldPad => suppressedInputs != 0;
        public static bool TouchOwnsWorld { get; private set; }
        private static bool waitForPointerUp, havePointer;
        private static int lastPointerX, lastPointerY;
        private static long cornerDue;
        private static int cornerX, cornerY;
        private static bool nearOrigin;
        private static bool lastWasRecognizedHover;
        private static Point departedHover;
        private static int regionEchoUpdates, echoSeenAt;
        private static Point echoCandidate;
        private static readonly Keys[] bindings = new Keys[232];
        private static readonly byte[] remap = new byte[232];
        private static bool swapButtons;
        private static readonly Queue<Keys> pulses = new Queue<Keys>(16);
        private static KeyboardState held, observed, newPresses;
        private static volatile bool keyboardDirty;
        private static bool releasePulse;
        internal static KeyboardState KeyboardFrame { get; private set; }

        public static void Configure(bool enabled, bool tablet, double gain, string escape, bool pcScroll = true)
        {
            Reset();
            Array.Clear(remap);
            swapButtons = false;
            Enabled = enabled;
            PointerEnabled = enabled && tablet;
            periodEscape = escape != "off";
            graveEscape = escape == "grave";
            // Pan translation follows content movement. The PC wheel value
            // increases toward the previous slot before game preferences apply.
            scrollDirection = pcScroll ? -1 : 1;
            scrollGain = double.IsFinite(gain) ? Math.Clamp(gain, .25, 4) : 1;
        }

        // Accept only permutations. Editing, system chords, modifiers and
        // companion key pulses never go through a gameplay remapping.
        private static bool Mappable(byte code) => code >= 4 && code <= 39 ||
            code >= 44 && code <= 46 || code >= 79 && code <= 82;
        public static bool ConfigureBindings(string layout, bool swap)
        {
            swapButtons = PointerEnabled && swap;
            Array.Clear(remap);
            if (string.IsNullOrEmpty(layout)) return true;
            var candidate = new byte[remap.Length];
            var used = new bool[remap.Length];
            foreach (var pair in layout.Split(','))
            {
                var fields = pair.Split(':');
                if (fields.Length != 2 || !byte.TryParse(fields[0], out byte source) ||
                    !byte.TryParse(fields[1], out byte target) || !Mappable(source) || !Mappable(target) ||
                    candidate[source] != 0 || used[target]) return false;
                candidate[source] = target;
                used[target] = true;
            }
            for (int i = 0; i < candidate.Length; ++i)
                if (used[i] != (candidate[i] != 0)) return false;
            Array.Copy(candidate, remap, candidate.Length);
            return true;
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
            if (active)
            {
                suppressedInputs |= manualInputs;
                TouchOwnsWorld = false;
            }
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
                else if (!Editing && remap[usage] != 0) key = FromUsage(remap[usage]);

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
            if (!HardwarePointerActive) SetActive(false);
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
            manualInputs = suppressedInputs = 0;
            TouchOwnsWorld = waitForPointerUp = havePointer = false;
            ClearPhysicalKeys();
            lock (pulses)
            {
                pulses.Clear();
                releasePulse = false;
            }
            CancelPointer();
            SetActive(false);
        }

        public static void DisconnectPointer() => RemovePointer(false, 0);

        // Return true when the menu must cancel a drag or a held shop purchase.
        // A surviving physical device may keep holding its own contact. Button
        // ownership that UIKit could not identify is cancelled conservatively.
        public static bool RemovePointer(bool hasPeer, int peerButtons)
        {
            EndHover();
            if (!hasPeer) havePointer = waitForPointerUp = false;
            if (!PointerEnabled || !HardwarePointerActive) return false;
            if (swapButtons) peerButtons = ((peerButtons & 1) << 1) | ((peerButtons & 2) >> 1);
            if (hasPeer && hardwareButtons != 0 && (hardwareButtons & peerButtons) == hardwareButtons)
                return false;

            // Preserve a final queued hover even when removal precedes Update.
            // A disconnect must never complete an interrupted drop or purchase.
            var last = count != 0 ? samples[(next + count - 1) & (samples.Length - 1)] : default;
            CancelPointer();
            if (last.Hover)
            {
                samples[0] = last;
                count = 1;
            }
            if (hasPeer) HardwarePointerActive = true;
            else if (held == default(KeyboardState)) SetActive(false);
            return true;
        }

        // The desktop game treats a short RS release as a chat shortcut.
        // Leave a held stick alone: it also owns the long-press emote wheel.
        public static bool IsStickChatRelease(int heldMs, int emoteMs, bool pressed) =>
            !pressed && heldMs > 0 && heldMs < emoteMs;

        // Called after dequeue, outside the producer lock. A held axis may
        // publish many samples. Only a fresh deflection or button takes over.
        internal static bool ObservePad(uint buttons, float leftSquared, float rightSquared)
        {
            if (!Enabled) return false;
            ulong sample = buttons;
            if (leftSquared > .01f) sample |= LeftAxis;
            if (rightSquared > .01f) sample |= RightAxis;
            bool edge = (sample & ~manualInputs) != 0;
            manualInputs = sample;
            // Pressing a fresh button can take over without waking a stick
            // that is still deflected, or a trigger left down during a drag.
            suppressedInputs &= sample;
            if (!edge) return false;
            EndHover();
            CancelScroll();
            TouchOwnsWorld = false;
            if (!Active) return false;
            ReleaseDevices();
            return true;
        }

        internal static uint AllowedButtons(uint raw) => raw & ~(uint)suppressedInputs;
        internal static bool AllowLeftStick => (suppressedInputs & LeftAxis) == 0;
        internal static bool AllowRightStick => (suppressedInputs & RightAxis) == 0;

#if IOS
        internal static GamePadState FilterPadState(GamePadState state)
        {
            if (!SuppressHeldPad) return state;
            var buttons = (Buttons)AllowedButtons((uint)state.Buttons._buttons);
            return new GamePadState(new GamePadThumbSticks(AllowLeftStick ? state.ThumbSticks.Left : Vector2.Zero,
                    AllowRightStick ? state.ThumbSticks.Right : Vector2.Zero),
                new GamePadTriggers((buttons & Buttons.LeftTrigger) != 0 ? state.Triggers.Left : 0,
                    (buttons & Buttons.RightTrigger) != 0 ? state.Triggers.Right : 0),
                new GamePadButtons(buttons), new GamePadDPad(buttons), Array.Empty<GamePadTouchPad>());
        }
#endif

        public static void UseTouchOrController()
        {
            if (!Enabled) return;
            EndHover();
            CancelScroll();
            TouchOwnsWorld = true;
            suppressedInputs |= manualInputs;
            // A real handoff still supersedes an unconsumed disconnected hover.
            if (!Active && (count == 0 || !samples[next].Hover)) return;
            ReleaseDevices();
        }

        private static void ReleaseDevices()
        {
            // Do not clear IME composition or the companion's queued key pulses.
            if (!Editing) ClearPhysicalKeys();
            waitForPointerUp |= hardwareButtons != 0;
            CancelPointer();
            SetActive(false);
        }

        private struct PointerSample
        {
            internal int X, Y, Buttons;
            internal bool Movement, ShiftClick, OptionClick, Positioned, Hover, FromRegion;
            internal int Edges;
            internal uint Contact;
        }

        // Movement coalesces in place. Preserve a down/up pair even if both arrived
        // between updates. On extreme overflow preserve the newest physical state.
        private static readonly PointerSample[] samples = new PointerSample[256];
        private static int next, count, hardwareButtons, wheel;
        private static bool releaseButtons;
        // Keep the bounds of each physical press before coalescing movement.
        // The menu can receive its press one update late, even after a quick
        // release or another press. Never let one contact inherit another's path.
        private struct ContactPath
        {
            internal uint Id;
            internal Point Min, Max;
            internal bool Held;
        }
        private static readonly ContactPath[] paths = new ContactPath[samples.Length];
        private static uint serial, cancelledThrough;
        public static uint PrimaryContact { get; private set; }

        private static void TrackPrimary(int x, int y, int edges)
        {
            bool down = (edges & PressLeft) != 0;
            if (down && ++serial == 0) serial++;
            ref var path = ref paths[serial & (paths.Length - 1)];
            if (down)
                path = new ContactPath { Id = serial, Min = new Point(x,y), Max = new Point(x,y), Held = true };
            else
            {
                path.Min = new Point(Math.Min(x, path.Min.X), Math.Min(y, path.Min.Y));
                path.Max = new Point(Math.Max(x, path.Max.X), Math.Max(y, path.Max.Y));
                if ((edges & ReleaseLeft) != 0) path.Held = false;
            }
        }

        public static bool TryGetPrimaryPath(uint contact, out Point min, out Point max, out bool heldDown)
        {
            ref var path = ref paths[contact & (paths.Length - 1)];
            min = path.Min;
            max = path.Max;
            heldDown = path.Held;
            return contact != 0 && path.Id == contact &&
                unchecked(serial - contact) < unchecked(serial - cancelledThrough);
        }

        private const int PressLeft = 1, PressRight = 2, ReleaseLeft = 4;
        private static int pointerEdges, eventX, eventY;
        public static bool HasPendingPointerInput => count != 0;
        public static bool PrimaryPressed => (pointerEdges & PressLeft) != 0;
        public static bool PrimaryReleased => (pointerEdges & ReleaseLeft) != 0;
        public static bool SecondaryPressed => (pointerEdges & PressRight) != 0;
        // The native overlay and the MonoGame view use the same button mask.
        // A drag with no reported buttons is a position sample, not a release.
        internal const int ContinuingContact = 8;
        public const int CancelContact = 16;
        public const int OptionModifier = 32;
        // Some SMAPI tools read Game1.currentCursorTile (last simulation step)
        // in ButtonPressed. Only a loaded tool with a selection needs this.
        public static Func<bool> PreviewBeforePrimary { get; set; }
        private static int scrollDirection = -1;
        private static double scrollGain = 1, scrollRemainder;
        private const double PointsPerNotch = 32;

        // A finger requests a logical menu action. Physical button remapping,
        // hover ownership and the world's hardware click edges don't apply.
        public static void QueueMenuTap(int x, int y, bool secondary)
        {
            if (samples.Length - count < 2) return;
            QueuePointer(x, y, secondary ? 2 : 1, false);
            QueuePointer(x, y, 0, false);
        }

        internal static void QueuePointer(int x, int y, int buttons, bool movement, bool shiftClick = false, bool hover = false, int edges = 0, bool fromRegion = false, bool optionClick = false)
        {
            int last = (next + count - 1) & (samples.Length - 1);
            if (count != 0 && movement && samples[last].Movement && samples[last].Buttons == buttons)
            {
                samples[last].X = x;
                samples[last].Y = y;
                samples[last].Hover = hover;
                samples[last].FromRegion = fromRegion;
                return;
            }
            if (count == samples.Length)
            {
                if (movement) return;
                count--;
            }
            int index = (next + count++) & (samples.Length - 1);
            samples[index] = new PointerSample { X = x, Y = y, Buttons = buttons, Movement = movement, ShiftClick = shiftClick, OptionClick = optionClick, Hover = hover, Edges = edges, FromRegion = fromRegion, Contact = serial };
        }

        private static void ResetCorner()
        {
            cornerDue = 0;
            nearOrigin = false;
        }

        public static void EndHover()
        {
            ResetCorner();
            lastWasRecognizedHover = false;
            regionEchoUpdates = 0;
        }

        // A scroll or short pointer session can end with a spurious hover near
        // (0,0). Validate it before coalescing, or it replaces the last good
        // sample even when the pointer disconnects before the next Update.
        // Distances are in UIKit points; keep the actual game pixels unmodified.
        internal static void ViewHover(float x, float y, int px, int py, bool region = false)
        {
            if (!PointerEnabled || hardwareButtons != 0) return;
            // UIKit also queries regions during layout or focus changes. Such a
            // query cannot take over from touch/controller input or confirm a
            // discontinuous move to the origin. A genuine hover can do both.
            if (region && (Editing || TouchOwnsWorld || !HardwarePointerActive ||
                (x < 12 && y < 12 && !nearOrigin))) return;

            // Layout queries can arrive with the previous slot's coordinates.
            // Within a pending burst the recognizer owns the final position,
            // even when it only confirms the last region at the same pixel.
            if (count > 0)
            {
                ref var pending = ref samples[(next + count - 1) & (samples.Length - 1)];
                if (pending.Hover)
                {
                    if (region && !pending.FromRegion) return;
                    if (!region && pending.X == px && pending.Y == py) pending.FromRegion = false;
                }
            }
            // The canvas and the overlay can both query the previous point.
            // Allow two backing pixels of rounding only after a distinct move.
            // Duplicates in one update don't confirm a return. A real gesture,
            // a click or a steady region in another update still wins.
            if (region && count == 0 && regionEchoUpdates > 0)
            {
                int slack = Math.Abs(eventX-departedHover.X)>4 || Math.Abs(eventY-departedHover.Y)>4 ? 2 : 0;
                if (Math.Abs(px-departedHover.X)<=slack && Math.Abs(py-departedHover.Y)<=slack)
                {
                    var candidate = new Point(px,py);
                    if (echoSeenAt == 0 || echoSeenAt == regionEchoUpdates || echoCandidate != candidate)
                    {
                        echoSeenAt = regionEchoUpdates;
                        echoCandidate = candidate;
                        return;
                    }
                    regionEchoUpdates = 0;
                }
            }
            if (HardwarePointerActive && havePointer && px == lastPointerX && py == lastPointerY)
            {
                cornerDue = 0;
                return;
            }
            if (x < 12 && y < 12 && !nearOrigin)
            {
                if (cornerDue == 0)
                    cornerDue = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 5;
                cornerX = px;
                cornerY = py;
                return;
            }
            ApplyPointer(px, py, 0, true, region);
            nearOrigin = x < 24 && y < 24 && HardwarePointerActive;
        }

        internal static void ConfirmHover(long now)
        {
            if (cornerDue == 0 || now < cornerDue) return;
            cornerDue = 0;
            Pointer(cornerX, cornerY, 0, true);
            nearOrigin = HardwarePointerActive;
        }

#if IOS
        public static void PointerInView(UIKit.UIView view, float x, float y, int buttons, bool hover, bool region = false)
        {
            if (!PointerEnabled || !(view is iOSGameView canvas)) return;
            var pixel = canvas.GetOffsetPosition(new Vector2(x, y), true);
            if (hover) ViewHover(x, y, (int)pixel.X, (int)pixel.Y, region);
            else Pointer((int)pixel.X, (int)pixel.Y, buttons, false);
        }

        internal static bool HandleIndirect(iOSGameView view, UIKit.UITouch touch, UIKit.UIEvent evt)
        {
            if (!PointerEnabled || touch.Type != UIKit.UITouchType.IndirectPointer) return false;
            var position = touch.LocationInView(view);
            int mask = touch.Phase == UIKit.UITouchPhase.Ended || touch.Phase == UIKit.UITouchPhase.Cancelled
                ? 0 : (int)evt.ButtonMask & 3;
            if ((mask & 3) != 0 && (evt.ModifierFlags & UIKit.UIKeyModifierFlags.Shift) != 0) mask |= 4;
            if ((mask & 3) != 0 && (evt.ModifierFlags & UIKit.UIKeyModifierFlags.Alternate) != 0) mask |= OptionModifier;
            if (touch.Phase == UIKit.UITouchPhase.Cancelled) mask = CancelContact;
            if (touch.Phase == UIKit.UITouchPhase.Moved || touch.Phase == UIKit.UITouchPhase.Stationary)
                mask |= ContinuingContact;
            PointerInView(view, (float)position.X, (float)position.Y, mask, false);
            return true;
        }
#endif

        public static void Pointer(int x, int y, int buttons, bool hover) =>
            ApplyPointer(x, y, buttons, hover, false);

        private static void ApplyPointer(int x, int y, int buttons, bool hover, bool fromRegion)
        {
            if (!PointerEnabled || (hover && hardwareButtons != 0)) return;
            if (hover) ResetCorner();
            else EndHover();
            if ((buttons & CancelContact) != 0)
            {
                waitForPointerUp = false;
                if (hardwareButtons != 0) CancelPointer();
                return;
            }
            if (waitForPointerUp)
            {
                if (!hover && buttons == 0) waitForPointerUp = false;
                // A new began or a hover also proves the old contact ended.
                else if (!hover && (buttons & ContinuingContact) != 0) return;
                else waitForPointerUp = false;
                if (!hover && buttons == 0) return;
            }
            // UIKit can replay a stationary hover when controls reappear.
            // Measure from the last accepted sample so slow deliberate motion wins.
            if (hover && !Active && havePointer &&
                Math.Abs(x - lastPointerX) <= 6 && Math.Abs(y - lastPointerY) <= 6) return;
            // An old contact can end after a disconnect, focus change or
            // cancelled drag. Only a fresh press may start a button sequence.
            if (!hover && hardwareButtons == 0 && ((buttons & ContinuingContact) != 0 || (buttons & 3) == 0))
                return;
            bool moved = !havePointer || lastPointerX != x || lastPointerY != y;
            lastPointerX = x;
            lastPointerY = y;
            havePointer = true;
            if (swapButtons) buttons = (buttons & ~3) | ((buttons & 1) << 1) | ((buttons & 2) >> 1);
            if ((buttons & ContinuingContact) != 0 && (buttons & 3) == 0) buttons = hardwareButtons;
            int edges = (buttons & 3) & ~hardwareButtons;
            if ((hardwareButtons & 1) != 0 && (buttons & 1) == 0) edges |= ReleaseLeft;
            if ((edges & 3) != 0)
            {
                // Don't scroll away from a clicked slot. Preserve a simultaneous
                // single wheel tick, but never drain a fling through a purchase.
                wheel = Math.Sign(wheel);
                scrollRemainder = 0;
            }
            bool shiftClick = (edges & 3) != 0 &&
                ((buttons & 4) != 0 || held.IsKeyDown(Keys.LeftShift) || held.IsKeyDown(Keys.RightShift));
            bool optionClick = (edges & PressLeft) != 0 && !Editing &&
                (held.IsKeyDown(Keys.LeftAlt) || observed.IsKeyDown(Keys.LeftAlt) ||
                 ((buttons & OptionModifier) != 0 && !held.IsKeyDown(Keys.RightAlt) && !observed.IsKeyDown(Keys.RightAlt)));
            buttons &= 3;
            bool movement = buttons == hardwareButtons;
            // A pending hover is superseded by the first down at its new position.
            if (!movement && hardwareButtons == 0 && count > 0)
            {
                var last = samples[(next + count - 1) & (samples.Length - 1)];
                if (last.Movement && last.Buttons == 0) count--;
            }
            if (((buttons | hardwareButtons) & 1) != 0) TrackPrimary(x, y, edges);
            hardwareButtons = buttons;
            HardwarePointerActive = true;
            SetActive(true);
            QueuePointer(x, y, buttons, movement, shiftClick, hover, edges, fromRegion, optionClick);
            if (!fromRegion && !Editing && (moved || !movement)) MenuInput?.Invoke();
            if (HostedTimeline.Enabled)
            {
                if (movement) movements++;
                else buttonEdges++;
            }
        }

        public static void CancelScroll()
        {
            wheel = 0;
            scrollRemainder = 0;
        }

        public static void Scroll(double points, bool discrete = false)
        {
            if (!PointerEnabled || points == 0 || !double.IsFinite(points)) return;
            EndHover();
            if (HostedTimeline.Enabled) scrollEvents++;
            // Most PC paths use only the sign of the wheel delta. Apply gain
            // before quantization and send one detent per fixed update. Cap a
            // fling at six pending steps (100 ms); reversal drops stale travel.
            double delta = (discrete ? Math.Sign(points) : points / PointsPerNotch) * scrollDirection * scrollGain;
            if (scrollRemainder * delta < 0 || wheel * delta < 0) CancelScroll();
            scrollRemainder += Math.Clamp(delta, -6, 6);
            int steps = (int)scrollRemainder;
            if (steps == 0) return;
            scrollRemainder -= steps;
            wheel = Math.Clamp(wheel + steps, -6, 6);
            HardwarePointerActive = true;
            SetActive(true);
            if (!Editing) MenuInput?.Invoke();
        }

        private static bool deliveredHover, pointerActivity;
        // Only the real pointer can keep a menu responsive. Layout queries,
        // touch emulation and a stationary cursor must not keep it awake.
        public static bool MouseOwnsWorld => Active && HardwarePointerActive && !TouchOwnsWorld && !Editing;
        public static bool PointerInteracting => MouseOwnsWorld && (pointerActivity || hardwareButtons != 0);
        private static int previousHoverX, previousHoverY;

        // A final position can still be delivered after a disconnect. Only a
        // pointer that retains ownership can wake a hidden toolbar tooltip.
        public static bool HasActiveHover => Active && HardwarePointerActive && deliveredHover && !TouchOwnsWorld && !Editing;

        public static bool GetHoverMovement(out Point previous, out Point current)
        {
            previous = new Point(previousHoverX, previousHoverY);
            current = new Point(eventX, eventY);
            return deliveredHover && previous != current && !TouchOwnsWorld && !Editing;
        }

        internal static void AdvancePointer(ref MouseState state)
        {
            deliveredHover = false;
            pointerActivity = wheel != 0;
            pointerEdges = 0;
            if (regionEchoUpdates > 0) regionEchoUpdates--;
            if (cornerDue != 0) ConfirmHover(System.Diagnostics.Stopwatch.GetTimestamp());
            if (releaseButtons)
            {
                state.LeftButton = state.RightButton = ButtonState.Released;
                releaseButtons = false;
            }
            if (wheel != 0)
            {
                int step = Math.Sign(wheel);
                state.ScrollWheelValue = unchecked(state.ScrollWheelValue + step * 120);
                wheel -= step;
            }
            if (count == 0) return;
            ref var sample = ref samples[next];
            // Preserve modifiers on a quick click even when the keyboard has
            // already sent key-up. Prime both in the same step, never twice.
            bool prime = false;
            if (sample.ShiftClick)
            {
                observed.InternalSetKey(Keys.LeftShift);
                keyboardDirty = true;
                prime = KeyboardFrame.IsKeyUp(Keys.LeftShift);
            }
            if (sample.OptionClick && !Editing)
            {
                observed.InternalSetKey(Keys.LeftAlt);
                keyboardDirty = true;
                prime |= KeyboardFrame.IsKeyUp(Keys.LeftAlt);
            }
            if (!sample.Positioned && (prime ||
                ((sample.Edges & PressLeft) != 0 && MouseOwnsWorld && (state.X != sample.X || state.Y != sample.Y) &&
                 (sample.OptionClick || PreviewBeforePrimary?.Invoke() == true))))
            {
                sample.Positioned = true;
                state.X = sample.X;
                state.Y = sample.Y;
                return;
            }
            next = (next + 1) & (samples.Length - 1);
            count--;
            deliveredHover = sample.Hover;
            bool recognizedHover = sample.Hover && !sample.FromRegion && HardwarePointerActive;
            pointerActivity |= sample.Edges != 0 ||
                (recognizedHover && (sample.X != state.X || sample.Y != state.Y));
            regionEchoUpdates = 0;
            if (recognizedHover && lastWasRecognizedHover && (sample.X != eventX || sample.Y != eventY))
            {
                departedHover = new Point(eventX, eventY);
                regionEchoUpdates = 3;
                echoSeenAt = 0;
            }
            lastWasRecognizedHover = recognizedHover;
            previousHoverX = state.X;
            previousHoverY = state.Y;
            state.X = sample.X;
            state.Y = sample.Y;
            pointerEdges = sample.Edges;
            if (PrimaryPressed) PrimaryContact = sample.Contact;
            eventX = sample.X;
            eventY = sample.Y;
            state.LeftButton = (ButtonState)(sample.Buttons & 1);
            state.RightButton = (ButtonState)((sample.Buttons >> 1) & 1);
        }

        // pressUseToolButton reads getOldMouseX/Y after testing the click.
        // The hover and down may have been coalesced in a single fixed step.
        // Only align position: old button and scroll values must stay intact.
        public static bool AlignWorldPress(ref MouseState previous, float ratio = 1, float originX = 0, float originY = 0,
            MouseState? action = null, bool primary = false)
        {
            if (!MouseOwnsWorld) return false;
            int x = eventX, y = eventY;
            if (action is MouseState accepted)
            {
                // SMAPI's accepted sample may trail the raw pointer. Only the
                // game's own tool-use callback can also aim a held left button.
                if (primary ? accepted.LeftButton != ButtonState.Pressed :
                    accepted.RightButton != ButtonState.Pressed || previous.RightButton != ButtonState.Released)
                    return false;
                x = accepted.X;
                y = accepted.Y;
            }
            else if (!PrimaryPressed) return false;
            previous.X = (int)Math.Round(x * ratio + originX);
            previous.Y = (int)Math.Round(y * ratio + originY);
            return true;
        }

        internal static void CancelPointer()
        {
            EndHover();
            deliveredHover = false;
            pointerEdges = 0;
            HardwarePointerActive = false;
            pointerActivity = false;
            cancelledThrough = serial;
            PrimaryContact = 0;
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
