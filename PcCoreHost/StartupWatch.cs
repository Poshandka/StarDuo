using System.Diagnostics;
using System.Runtime.InteropServices;
using StarDuo.ModLibrary;

// A timer can still publish a checkpoint while a synchronous Mod callback
// owns the UIKit thread. It never invokes UIKit, SMAPI or the Mod itself.
internal sealed class StartupWatch : IDisposable
{
    private readonly ModDiagnostics diagnostics;
    private readonly string run;
    private readonly System.Threading.Timer timer;
    private sealed record Step(LaunchWork? Work, long Start);
    private Step? step;
    private readonly IntPtr main;

    internal StartupWatch(ModDiagnostics diagnostics)
    {
        this.diagnostics = diagnostics;
        run = diagnostics.Current!.RunID;
#if STARDUO_NATIVE_UI
        main = MainThread();
#endif
        timer = new System.Threading.Timer(Sample);
        Advance(null);
    }

    internal void Advance(LaunchWork? work)
    {
        Volatile.Write(ref step, new Step(work, Stopwatch.GetTimestamp()));
        timer.Change(TimeSpan.FromMilliseconds(ModDiagnostics.StartupWaitSeconds * 1000 + 50), TimeSpan.FromSeconds(30));
    }

    private unsafe void Sample(object? _)
    {
        try
        {
            var pending = Volatile.Read(ref step);
            if (pending == null || diagnostics.Current is not { Healthy: false, Phase: not "failed" }) return;
            long elapsed = (long)Stopwatch.GetElapsedTime(pending.Start).TotalMilliseconds;
            if (elapsed < ModDiagnostics.StartupWaitSeconds * 1000) return;
            ulong[] frames = [];
#if STARDUO_NATIVE_UI
            ulong* sample = stackalloc ulong[16];
            int count = Capture(main, sample, 16);
            if (count is > 0 and <= 16) frames = new ReadOnlySpan<ulong>(sample, count).ToArray();
#endif
            if (ReferenceEquals(pending, Volatile.Read(ref step)))
                diagnostics.NoteStall(run, pending.Work, (long)Stopwatch.GetElapsedTime(pending.Start).TotalMilliseconds, frames);
        }
        catch { } // A failed sample must never terminate startup.
    }

    public void Dispose()
    {
        Volatile.Write(ref step, null);
        timer.Dispose();
    }

#if STARDUO_NATIVE_UI
    [DllImport("__Internal", EntryPoint = "sd_startup_main")]
    private static extern IntPtr MainThread();
    [DllImport("__Internal", EntryPoint = "sd_startup_frames")]
    private static extern unsafe int Capture(IntPtr thread, ulong* frames, int capacity);
#endif
}
