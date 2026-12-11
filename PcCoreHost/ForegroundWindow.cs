// Lifecycle notifications account for the time when a paused CADisplayLink has no samples.
internal sealed class ForegroundWindow(long start, bool active)
{
    private long previous = start, total, foreground;
    private bool isActive = active;
    internal void Changed(long now, bool next)
    {
        long delta = Math.Max(0,now - previous);
        if (isActive) foreground += delta;
        total += delta; previous = now; isActive = next;
    }
    internal double Take(long now)
    {
        Changed(now,isActive);
        double fraction = total > 0 ? (double)foreground/total : isActive ? 1 : 0;
        total = foreground = 0;
        return fraction;
    }
}
