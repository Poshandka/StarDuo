// One writer and one replaceable pending snapshot. Publishing never waits for I/O.
internal sealed class LatestBackgroundWrite<T>(Action<T> write) where T : class
{
    private readonly object gate = new();
    private T? pending;
    private bool running;
    private int coalesced;
    internal int Coalesced => Volatile.Read(ref coalesced);

    internal void Publish(T snapshot)
    {
        lock (gate)
        {
            if (pending is not null) Interlocked.Increment(ref coalesced);
            pending = snapshot;
            if (running) return;
            running = true;
        }
        _ = Task.Run(Drain);
    }

    private void Drain()
    {
        while (true)
        {
            T snapshot;
            lock (gate)
            {
                if (pending is null) { running = false; return; }
                snapshot = pending;
                pending = null;
            }
            try { write(snapshot); }
            catch (Exception error) { Console.Error.WriteLine($"[Stardew diagnostics] {error.Message}"); }
        }
    }
}
