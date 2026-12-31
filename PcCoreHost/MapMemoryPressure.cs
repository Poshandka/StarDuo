// Main thread only. Keep numbers here, never references to game or Mod objects.
internal sealed class MapMemoryPressure
{
    private const long MiB = 1L << 20;
    private long nextRequest, nextTrim, nextSample;
    private long heapFloor, lastWarp;
    private int generation, consecutiveWarps;
    private bool transitioning;

    internal bool Entering(bool loading)
    {
        bool first = loading && !transitioning;
        transitioning = loading;
        return first;
    }

    internal bool Sample(long now, bool edge)
    {
        if (!edge && now < nextSample) return false;
        nextSample = now + 2_000;
        return true;
    }

    internal static bool Low(long? bytes) => bytes is > 0 and <= 512 * MiB;

    // One opportunity per launch. A collection since the title settled already
    // covered the loading buffers. Don't delay a later OS low-memory request.
    internal bool TitleCollection(long now, int? settledGeneration, int collections, long heapBytes) =>
        now >= nextRequest && settledGeneration == collections && heapBytes >= 128 * MiB;

    // Trimming scratch buffers is useful even with a small managed heap.
    internal bool Trim(long now, long? available, bool warning)
    {
        if (!warning && (!Low(available) || now < nextTrim)) return false;
        nextTrim = now + 10_000;
        return true;
    }

    private long beforeSave;
    private int saveGeneration;
    private long beforeRefresh;
    private int refreshGeneration;
    private bool includeSave;

    internal bool RefreshPending => beforeRefresh != 0;

    internal void Refreshing(long heapBytes, int collections)
    {
        beforeRefresh = heapBytes;
        refreshGeneration = collections;
        includeSave = false;
    }

    internal void CancelRefresh() => beforeRefresh = 0;

    internal void Saving(long heapBytes, int collections)
    {
        CancelRefresh();
        beforeSave = heapBytes;
        saveGeneration = collections;
    }

    internal bool ShouldCollect(long now, long heapBytes, long? availableBytes, bool warning,
        bool warp = false, int collections = 0, bool saved = false, bool refreshed = false)
    {
        bool growing = false;
        if (refreshed)
        {
            // SaveLoaded/Saved and DayStarted can rebuild a whole set of
            // sheets. Never request another cycle if the runtime caught up.
            growing = RefreshPending && collections == refreshGeneration &&
                heapBytes >= 768 * MiB && heapBytes - beforeRefresh >= (includeSave ? 64 : 96) * MiB &&
                !(availableBytes > 1024 * MiB);
            CancelRefresh();
        }
        else if (saved)
        {
            // One opportunity after the save worker has finished, before Mods
            // rebuild assets. A collection during serialization cancels it.
            growing = beforeSave > 0 && collections == saveGeneration && heapBytes >= 768 * MiB &&
                heapBytes - beforeSave >= 64 * MiB && !(availableBytes > 1024 * MiB);
            // Under moderate pressure combine the two windows. Wait until the
            // replaced maps have been unbound, without deferring low-memory
            // relief or carrying a large heap into the next day's rebuild.
            if (growing && RefreshPending && !Low(availableBytes) && heapBytes < 1024 * MiB)
            {
                beforeRefresh = beforeSave;
                refreshGeneration = saveGeneration;
                includeSave = true;
                growing = false;
            }
            beforeSave = 0;
        }
        else if (warp)
        {
            // Some platforms report zero (unknown). A large heap alone isn't
            // evidence of garbage. Require growth across warps in the same
            // major cycle, and leave plenty of headroom to the runtime.
            if (heapFloor == 0 || collections != generation || heapBytes < heapFloor)
            {
                heapFloor = heapBytes;
                generation = collections;
                consecutiveWarps = 0;
            }
            // Repeated entry and exit can add a series of smaller batches
            // before the next major cycle. Keep the normal limit for isolated
            // warps and the shared cooldown for every collection request.
            if (now - lastWarp > 15_000) consecutiveWarps = 0;
            lastWarp = now;
            if (consecutiveWarps < 3) consecutiveWarps++;
            long threshold = consecutiveWarps >= 3 ? 64 * MiB : 96 * MiB;
            growing = heapBytes >= 768 * MiB && heapBytes - heapFloor >= threshold &&
                !(availableBytes > 1024 * MiB);
        }
        if (now < nextRequest || heapBytes < 256 * MiB ||
            (!warning && !Low(availableBytes) && !growing)) return false;
        heapFloor = 0;
        CancelRefresh();
        nextRequest = now + 30_000;
        return true;
    }
}
