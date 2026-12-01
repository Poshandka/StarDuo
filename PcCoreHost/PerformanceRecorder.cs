using System.Diagnostics;
using System.Text.Json;
using Foundation;

/// <summary>Optional foreground draw-interval reports exposed by the shared launcher.</summary>
internal sealed class PerformanceRecorder
{
    private readonly bool enabled = NSUserDefaults.StandardUserDefaults.BoolForKey("DmPerformanceRecord");
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly List<double> intervals = [];
    private long previous, written;
    private string? path;
    public void Sample(double? lastTapToMoveMilliseconds = null)
    {
        if (!enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(started, now).TotalMinutes > 30) return;
        if (previous != 0)
        {
            double milliseconds = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            if (milliseconds is > 0 and < 500 && intervals.Count < 12000) intervals.Add(milliseconds);
        }
        previous = now;
        if (written != 0 && Stopwatch.GetElapsedTime(written, now).TotalSeconds < 10) return;
        try
        {
            if (path is null)
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "performance");
                Directory.CreateDirectory(folder);
                path = Path.Combine(folder, "StarDuo-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + ".jsonl");
                File.AppendAllText(path, JsonSerializer.Serialize(new { format = 1, timing = "foreground-draw-interval",
                    runtime = typeof(PerformanceRecorder).Assembly.GetName().Version?.ToString() }) + "\n");
            }
            if (intervals.Count > 0)
            {
                var sorted = intervals.Order().ToArray();
                double Percentile(double n) => sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * n) - 1, 0, sorted.Length - 1)];
                long? resident = null;
                try { using var process = Process.GetCurrentProcess(); resident = process.WorkingSet64; } catch (PlatformNotSupportedException) { }
                File.AppendAllText(path, JsonSerializer.Serialize(new { timestampUtc = DateTime.UtcNow,
                    elapsedSeconds = Math.Round(Stopwatch.GetElapsedTime(started, now).TotalSeconds, 2), frames = intervals.Count,
                    fps = Math.Round(1000 / intervals.Average(), 2), p50Milliseconds = Percentile(.5),
                    p95Milliseconds = Percentile(.95), p99Milliseconds = Percentile(.99), lastTapToMoveMilliseconds, residentBytes = resident,
                    managedBytes = GC.GetTotalMemory(false), thermal = NSProcessInfo.ProcessInfo.ThermalState.ToString() }) + "\n");
            }
            intervals.Clear(); written = now;
        }
        catch (IOException) { written = now; intervals.Clear(); }
        catch (UnauthorizedAccessException) { written = now; intervals.Clear(); }
    }
}
