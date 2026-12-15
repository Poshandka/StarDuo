using System.Diagnostics;
using StardewModdingAPI;

namespace StarDuo.Tests.Matrix;

// Invoked after the probe validates its private slot and run token. Do not
// register even a Rendered handler in ordinary compatibility runs.
internal sealed class IsolatedPauseSample
{
    private readonly Action<bool> measure;
    private readonly Action<long> rendered;
    private long warmup, start;
    private bool finished;

    internal static IsolatedPauseSample? Create(IModHelper helper)
    {
        if (Environment.GetEnvironmentVariable("STARDUO_GC_TRACE") != "1") return null;
        var sample = new IsolatedPauseSample();
        helper.Events.Display.Rendered += (_, _) => sample.Mark();
        return sample;
    }

    private IsolatedPauseSample()
    {
        measure = AppContext.GetData("StarDuo.MeasureGc") as Action<bool>
            ?? throw new InvalidOperationException("Missing isolated GC observer");
        rendered = AppContext.GetData("StarDuo.MarkRendered") as Action<long>
            ?? throw new InvalidOperationException("Missing isolated frame observer");
    }

    private void Mark()
    {
        if (start != 0 && !finished) rendered(Stopwatch.GetTimestamp());
    }

    internal bool Waiting()
    {
        if (finished) return false;
        long now = Stopwatch.GetTimestamp();
        if (warmup == 0) warmup = now;
        if (now - warmup < 3 * Stopwatch.Frequency) return true;
        if (start == 0)
        {
            measure(true);
            start = now;
        }
        if (now - start < 240 * Stopwatch.Frequency) return true;
        finished = true;
        measure(false);
        return false;
    }
}
