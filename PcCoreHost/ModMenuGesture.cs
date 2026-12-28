// Used after the native view's six-point drag threshold. A pending drag
// (even if too short to scroll) must never turn into a tap on release.
internal struct ModMenuGesture
{
    internal enum Mode { Tap, Pending, Scroll, Control }
    internal Mode Kind { get; private set; }
    private int startX, startY, anchor;
    private bool onRail, onlyScroll;

    internal void Begin(int x, int y, bool scrollbar, bool scrollOnly = false)
    {
        startX = x;
        startY = anchor = y;
        onRail = scrollbar;
        onlyScroll = scrollOnly;
        Kind = Mode.Tap;
    }

    internal int Drag(int x, int y)
    {
        if (Kind is Mode.Tap or Mode.Pending)
        {
            int dx = System.Math.Abs(x - startX), dy = System.Math.Abs(y - startY);
            // Require clear horizontal intent before pressing a slider. Bias
            // diagonal starts towards scrolling, never send both streams.
            if (!onlyScroll && (onRail || (dx >= 14 && dx > 2 * dy))) Kind = Mode.Control;
            else if (dy >= 10 && dy >= dx) Kind = Mode.Scroll;
            else { Kind = Mode.Pending; return 0; }
        }
        if (Kind != Mode.Scroll) return 0;
        int steps = (y - anchor) / 64;
        anchor += steps * 64;
        return steps;
    }
}
