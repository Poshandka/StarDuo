using System;
using Microsoft.Xna.Framework.Input;

// The owner checks location and menu state before dispatching a command.
// No repeats for destructive actions, and never catch up several grid cells
// after a slow draw.
internal struct MoveItPad
{
    internal enum Command { None, Toggle, Cancel, Select, Undo, ToggleRepeat, Multi, Copy, Move }
    internal const Buttons Shortcut = Buttons.LeftStick | Buttons.RightStick;
    private Buttons previous;
    private double delay;
    private int dx, dy;
    internal bool Captured { get; private set; }

    internal Command Sample(Buttons keys, float x, float y, double elapsed, bool active, out int stepX, out int stepY)
    {
        stepX = stepY = 0;
        var pressed = keys & ~previous;
        previous = keys;
        bool chord = (keys & Shortcut) == Shortcut;
        if (!active)
        {
            dx = dy = 0;
            if (keys == 0 && Math.Abs(x) < .25f && Math.Abs(y) < .25f) Captured = false;
            if (Captured || !chord || (pressed & Shortcut) == 0) return Command.None;
        }
        Captured = keys != 0 || Math.Abs(x) >= .25f || Math.Abs(y) >= .25f;
        if (chord) return (pressed & Shortcut) != 0 ? Command.Toggle : Command.None;
        if ((pressed & Buttons.B) != 0) return Command.Cancel;
        if ((pressed & Buttons.LeftShoulder) != 0) return Command.Multi;
        if ((pressed & Buttons.RightShoulder) != 0) return Command.Copy;
        if ((pressed & Buttons.X) != 0) return Command.Undo;
        if ((pressed & Buttons.Y) != 0) return Command.ToggleRepeat;
        if ((pressed & Buttons.A) != 0) return Command.Select;

        int h = ((keys & Buttons.DPadRight) != 0 ? 1 : 0) - ((keys & Buttons.DPadLeft) != 0 ? 1 : 0);
        int v = ((keys & Buttons.DPadDown) != 0 ? 1 : 0) - ((keys & Buttons.DPadUp) != 0 ? 1 : 0);
        if (h == 0 && v == 0)
        {
            // A slight bias on the other axis should not move diagonally.
            if (Math.Abs(x) > .45f && Math.Abs(x) >= .65f * Math.Abs(y)) h = Math.Sign(x);
            if (Math.Abs(y) > .45f && Math.Abs(y) >= .65f * Math.Abs(x)) v = -Math.Sign(y);
        }
        if (h == 0 && v == 0) { dx = dy = 0; return Command.None; }
        bool change = h != dx || v != dy;
        if (!change && (delay -= elapsed) > 0) return Command.None;
        delay = change ? .32 : .105;
        stepX = dx = h;
        stepY = dy = v;
        return Command.Move;
    }
}
