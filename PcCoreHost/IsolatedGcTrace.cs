#if PRECOMPILED_PC_CORE && STARDUO_NATIVE_UI
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

// The private test observer opens and closes one bounded measurement. No
// callbacks, file writes or buffers are installed in a normal launch.
internal sealed class IsolatedGcTrace
{
    const int FrameWords = 14, EventWords = 5;
    readonly long[] frames = new long[FrameWords * 18000];
    // A busy four-minute test can collect the 512 KiB nursery nearly
    // once per frame. Reserve 7.5 MiB only for the isolated recording.
    readonly long[] events = new long[EventWords * 196608];
    readonly string output;
    int frameCount, eventCount;
    bool active, truncated;
    long start, lastDraw;

    [DllImport("__Internal", EntryPoint = "starduo_gc_trace_copy")]
    static extern unsafe int ReadEvents(long* buffer, int records);

    private IsolatedGcTrace(string output) => this.output = output;

    internal static void Prepare(string reports)
    {
        if (Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") != "mods-missing"
            || Environment.GetEnvironmentVariable("STARDUO_GC_TRACE") != "1"
            || Stopwatch.Frequency != 1_000_000_000) return;
        string? name = Environment.GetEnvironmentVariable("STARDUO_QA_RUN");
        if (string.IsNullOrEmpty(name) || name.Length > 24 || name.Any(c => c < 'a' || c > 'z')) return;
        var trace = new IsolatedGcTrace(Path.Combine(reports, name + ".gc.bin"));
        AppContext.SetData("StarDuo.MeasureGc", (Action<bool>)trace.Measure);
        AppContext.SetData("StarDuo.MarkRendered", (Action<long>)trace.MarkRendered);
    }

    void MarkRendered(long timestamp) => lastDraw = timestamp;

    unsafe int Drain()
    {
        int remaining = events.Length / EventWords - eventCount;
        if (remaining == 0) { truncated = true; return 0; }
        fixed (long* p = events)
        {
            int n = ReadEvents(p + eventCount * EventWords, Math.Min(remaining, 512));
            if (n < 0 || n > remaining) throw new InvalidOperationException("GC trace unavailable");
            eventCount += n;
            return n;
        }
    }

    static long Us(double ms) => (long)Math.Round(ms * 1000);

    void RecordFrame()
    {
        long at = Stopwatch.GetTimestamp();
        if (frameCount == frames.Length / FrameWords) { truncated = true; return; }
        int i = frameCount++ * FrameWords;
        frames[i++] = at;
        frames[i++] = lastDraw;
        frames[i++] = unchecked((long)Game1.ticks);
        frames[i++] = Game1.timeOfDay;
        frames[i++] = HostedFrameMetrics.Updates;
        frames[i++] = Us(HostedFrameMetrics.UpdateMs);
        frames[i++] = Us(HostedFrameMetrics.DrawMs);
        frames[i++] = Us(HostedFrameMetrics.PresentMs);
        frames[i++] = Us(HostedFrameMetrics.DispatchMs);
        frames[i++] = GC.CollectionCount(0);
        frames[i++] = GC.CollectionCount(1);
        frames[i++] = HostedWorldBudget.MemoryHold ? 1 : 0;
        frames[i++] = HostedFrameMetrics.Thermal;
        Drain();
        frames[i] = Stopwatch.GetTimestamp() - at;
    }

    void Measure(bool begin)
    {
        if (begin)
        {
            if (active || start != 0) throw new InvalidOperationException("Repeated GC trace");
            // Ignore startup traffic. Sequence gaps inside the measurement
            // remain visible; never pair stop/start events across a gap.
            for (int i = 0; i < 32; ++i)
            {
                int n = Drain();
                eventCount = 0;
                if (n == 0) break;
            }
            lastDraw = 0;
            start = Stopwatch.GetTimestamp();
            HostedFrameMetrics.Completed += RecordFrame;
            active = true;
            return;
        }
        if (!active) return;
        long end = Stopwatch.GetTimestamp();
        HostedFrameMetrics.Completed -= RecordFrame;
        active = false;
        while (Drain() > 0) { }
        // Export only after timing ends. All times refer to the device's
        // monotonic clock. No item names, user paths, screenshots or save data.
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        long[] header = [1, start, end, FrameWords, frameCount, EventWords, eventCount, truncated ? 1 : 0];
        file.Write(MemoryMarshal.AsBytes(header.AsSpan()));
        file.Write(MemoryMarshal.AsBytes(frames.AsSpan(0, frameCount * FrameWords)));
        file.Write(MemoryMarshal.AsBytes(events.AsSpan(0, eventCount * EventWords)));
    }
}
#endif
