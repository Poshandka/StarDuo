// SMAPI keeps ownership of propagation order, locale variants and the final
// pathfinding rebuild. Only break between complete assets, never mid-editor.
internal sealed class ConfigBatch(int total, Func<bool> next)
{
    internal int Total { get; } = total;
    internal int Completed { get; private set; }
    private bool finished;

    internal bool Advance(Func<bool> outOfTime)
    {
        if (finished) return false;
        do
        {
            if (!next())
            {
                finished = true;
                return false;
            }
            Completed++;
            // One extra MoveNext completes the route rebuild and log summary.
        } while (Completed >= Total || !outOfTime());
        return true;
    }

    // Measure growth only between completed edits. A major GC in the meantime
    // starts a fresh observation and a cooldown, even if it wasn't ours.
    private const long MiB = 1L << 20;
    // The first large sheet can outrun a growth check. Wait for CP to
    // confirm an actual batch, then check the heap before loading any of it.
    internal bool Preflight(long heap, long available, bool alreadyCollected) =>
        !alreadyCollected && Total >= 8 && available <= 2048 * MiB &&
        heap >= (available is > 0 and <= 1024 * MiB ? 1024 : 1664) * MiB;

    private int generation = -1;
    private long floor, retry;
    internal bool Collect(long now, long heap, long available, int collections)
    {
        if (generation != collections || heap < floor)
        {
            generation = collections;
            floor = heap;
            retry = now + 1000;
        }
        bool tight = available > 0 && available <= 1024 * MiB;
        if (now < retry || available > 2048 * MiB || heap < (tight ? 768 : 1536) * MiB ||
            heap - floor < (tight ? 64 : 192) * MiB) return false;
        floor = heap;
        retry = now + 2000;
        return true;
    }
}
