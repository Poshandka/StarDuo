// Accessed only from UIApplication's main-thread warning and the draw loop.
// No map, texture or save reference is kept here.
internal sealed class MapMemoryPressure
{
    private long nextRequest;
    private bool transitioning;

    internal bool Entering(bool loading)
    {
        bool first = loading && !transitioning;
        transitioning = loading;
        return first;
    }

    internal bool ShouldCollect(long now, long heapBytes, long? availableBytes, bool warning)
    {
        // Devices can report zero when no headroom measurement is available.
        // Avoid collecting for normal fades, small heaps or bursts of warnings.
        if (now < nextRequest || heapBytes < (256L << 20) ||
            (!warning && !(availableBytes > 0 && availableBytes <= (512L << 20))))
            return false;
        nextRequest = now + 30_000;
        return true;
    }
}
