// Main thread only. Keep numbers here, never references to game or Mod objects.
internal sealed class MapMemoryPressure
{
    private const long MiB = 1L << 20;
    private static readonly bool KeepOvernightChecks =
        System.Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_TIGHT_NIGHTS") != "1";

    // Large single-player saves can still have a season's worth of new map
    // data to process. A normal split here must not consume the OS warning
    // cooldown or erase the pending post-edit sample. Never opt in when the
    // headroom is unknown or in the emergency band.
    private bool TightNight(long heap, long? available) =>
        KeepOvernightChecks && sampleMorning && RefreshPending &&
        heap >= 2304 * MiB && available is > 512 * MiB and <= 1024 * MiB;

    private long nextRequest, nextTrim, nextSample, nextTravel;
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

    // One opportunity per solo load, once the maps have finished loading.
    // A missing headroom reading should never trigger this optional work.
    // Respect the pressure cooldown without deferring an actual OS warning.
    internal bool PreloadCollection(long now, long heapBytes, long availableBytes) =>
        now >= nextRequest && heapBytes > 1280 * MiB && availableBytes is > 0 and <= 2560 * MiB;

    // The first outdoor map can load hundreds of patches before its second
    // draw. Compare to the settled house, not to the start of save loading.
    private bool sampleHouse, sampleMorning;
    private long houseTime, houseHeap, houseAllocated;
    private int houseGeneration;
    internal bool ExitPending => houseHeap > 0;
    internal static bool CanDelayExit(long availableBytes) => availableBytes > 1664 * MiB;

    internal bool FirstExitCollection(long now, long heapBytes, int collections, long allocatedBytes, long availableBytes)
    {
        long baseline = houseHeap;
        houseHeap = 0;
        return baseline > 0 && now >= nextRequest && now - houseTime is >= 0 and <= 60_000 &&
            collections == houseGeneration && heapBytes >= 1536 * MiB &&
            heapBytes - baseline >= 160 * MiB && allocatedBytes - houseAllocated >= 192 * MiB &&
            availableBytes is > 0 and <= 2048 * MiB;
    }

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
    private long allocatedAtRefresh, allocatedAtEdit;

    internal bool CanCheckEdits(long now) => RefreshPending && now >= nextRequest;

    // An edit can finish the second collection since the save while the rest
    // of the day's assets have yet to load. Remember only this exact case.
    internal void CompletedEdit(long allocated, int collections)
    {
        if (sampleMorning && RefreshPending && collections - refreshGeneration == 2)
            allocatedAtEdit = allocated;
    }

    internal bool RefreshPending => beforeRefresh != 0;

    internal void Refreshing(long heapBytes, int collections, long allocatedBytes,
        bool ordinaryLoad = false, bool afterSave = false)
    {
        houseHeap = 0;
        sampleHouse = ordinaryLoad;
        sampleMorning = afterSave && !ordinaryLoad;
        beforeRefresh = heapBytes;
        refreshGeneration = collections;
        allocatedAtRefresh = allocatedBytes;
        allocatedAtEdit = 0;
    }

    internal void CancelRefresh()
    {
        beforeRefresh = houseHeap = 0;
        sampleHouse = sampleMorning = false;
    }

    internal void Saving(long heapBytes, int collections)
    {
        CancelRefresh();
        beforeSave = heapBytes;
        saveGeneration = collections;
    }

    internal bool ShouldCollect(long now, long heapBytes, long? availableBytes, bool warning,
        bool warp = false, int collections = 0, bool saved = false, long? refreshAllocated = null,
        bool soloTravel = false, bool splitSave = false, int saveReservation = 0)
    {
        bool growing = false;
        if (refreshAllocated is long allocated)
        {
            // A major collection in the middle of a large edit cannot free
            // objects still held by the editor or by the old map bindings.
            // Only revisit that case after substantial *net* growth as well.
            long growth = heapBytes - beforeRefresh;
            bool burst = collections - refreshGeneration == 1 &&
                allocated - allocatedAtRefresh >= 512 * MiB && growth >= 128 * MiB;
            growing = RefreshPending && heapBytes >= 768 * MiB && !(availableBytes > 1024 * MiB) &&
                (burst || (collections == refreshGeneration && growth >= 96 * MiB));
            // The save worker has returned and the first frames of this day
            // have drawn. In the lower band require a very large measured heap
            // and the same fresh allocation evidence. Keep emergency handling.
            bool tail = collections - refreshGeneration == 2 && allocatedAtEdit > 0 &&
                allocated - allocatedAtEdit >= 512 * MiB;
            bool morning = sampleMorning && RefreshPending && now >= nextRequest &&
                ((availableBytes is > 1024 * MiB and <= 1792 * MiB && heapBytes >= 1920 * MiB) ||
                    (!warning && TightNight(heapBytes, availableBytes))) &&
                (collections - refreshGeneration is 0 or 1 || tail) && allocated - allocatedAtRefresh >= 512 * MiB;
            if (sampleHouse && RefreshPending)
            {
                houseTime = now;
                houseHeap = heapBytes;
                houseAllocated = allocated;
                houseGeneration = collections;
            }
            beforeRefresh = 0;
            sampleHouse = sampleMorning = false;
            if (morning)
            {
                heapFloor = 0;
                return true;
            }
        }
        else if (saved)
        {
            // One opportunity after the save worker has finished, before Mods
            // rebuild assets. A collection during serialization cancels it.
            long growth = heapBytes - beforeSave;
            bool sameSave = beforeSave > 0 && collections == saveGeneration;
            beforeSave = 0;
            growing = sameSave && heapBytes >= 768 * MiB && growth >= 64 * MiB &&
                !(availableBytes > 1024 * MiB);
            // Let the refresh reuse the serializer's temporary space before
            // large map edits start. Keep the original refresh snapshot so a
            // subsequent runtime collection also suppresses the morning pass.
            // For a large pre-sized stream, allow for the missing intermediate
            // arrays without changing headroom, cooldown or collection count.
            long credit = saveReservation >= 16 * MiB ? 32 * MiB : 0;
            bool ordinarySplit = heapBytes >= 1920 * MiB - credit && growth >= 128 * MiB - credit &&
                availableBytes is > 1024 * MiB and <= 2176 * MiB;
            if (splitSave && !warning && sameSave && sampleMorning && RefreshPending &&
                now >= nextRequest && (ordinarySplit || (growing && TightNight(heapBytes, availableBytes))))
            {
                heapFloor = 0;
                return true;
            }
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
            // Leave room for the next map's edits during sustained travel.
            // Only the optional work uses this timer. An OS warning or the
            // original low-memory path must remain eligible immediately.
            if (soloTravel && consecutiveWarps >= 3 && now >= nextRequest && now >= nextTravel &&
                availableBytes is > 1024 * MiB and <= 1664 * MiB && heapBytes >= 2048 * MiB &&
                heapBytes - heapFloor >= 192 * MiB)
            {
                nextTravel = now + 18_000;
                heapFloor = 0;
                return true;
            }
        }
        if (now < nextRequest || heapBytes < 256 * MiB ||
            (!warning && !Low(availableBytes) && !growing)) return false;
        heapFloor = 0;
        CancelRefresh();
        nextRequest = now + 30_000;
        return true;
    }
}
