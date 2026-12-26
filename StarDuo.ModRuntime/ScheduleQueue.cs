namespace StarDuo.ModRuntime;

public static class ScheduleQueueMetrics
{
    private static long searches;
    internal static volatile bool Patched;
    public static bool Enabled => !Patched;
    public static long Searches => Interlocked.Read(ref searches);
    internal static void CountSearch() => Interlocked.Increment(ref searches);
}

// Each search owns its buckets. Only nonempty buckets enter the heap, exactly
// once per priority. Equal-priority nodes keep the game's FIFO and equality.
public sealed class ScheduleQueue<T> where T : class
{
    private readonly Dictionary<int, Queue<T>> buckets = new();
    private readonly PriorityQueue<Queue<T>, int> active = new();

    public ScheduleQueue() => ScheduleQueueMetrics.CountSearch();

    public bool IsEmpty() => active.Count == 0;

    public bool Contains(T node, int priority) =>
        buckets.TryGetValue(priority, out var bucket) && bucket.Contains(node);

    public void Enqueue(T node, int priority)
    {
        if (!buckets.TryGetValue(priority, out var bucket))
            buckets.Add(priority, bucket = new Queue<T>());
        bucket.Enqueue(node);
        if (bucket.Count == 1)
            active.Enqueue(bucket, priority);
    }

    public object? Peek() => active.TryPeek(out var bucket, out _) ? bucket.Peek() : null;

    public T? Dequeue()
    {
        if (!active.TryPeek(out var bucket, out _)) return null;
        var node = bucket.Dequeue();
        if (bucket.Count == 0)
            active.Dequeue();
        return node;
    }
}
