// One synchronous overnight edit batch. Track counters only, never keep the
// previous map, the editor or any texture alive for the next callback.
internal sealed class NightEdits
{
    private const long MiB = 1L << 20;
    private readonly int generation;
    private readonly long baseline;
    private long threshold;
    private bool finished;

    internal NightEdits() : this(GC.GetTotalAllocatedBytes(false), GC.GetTotalMemory(false),
        GC.CollectionCount(GC.MaxGeneration)) { }

    internal NightEdits(long allocated, long heap, int collections)
    {
        threshold = allocated + 384 * MiB;
        baseline = heap;
        generation = collections;
    }

    // Check the cheap counters first. Sample the heap only between completed
    // edits and at most once per additional 128 MiB of transient work.
    internal bool Ready(long allocated, int collections)
    {
        if (collections != generation) finished = true;
        if (finished || allocated < threshold) return false;
        threshold = allocated + 128 * MiB;
        return true;
    }

    internal bool Allow(long heap, long available)
    {
        if (finished || available is <= 512 * MiB or > 1920 * MiB ||
            heap < 1920 * MiB || heap - baseline < 192 * MiB) return false;
        finished = true;
        return true;
    }
}
