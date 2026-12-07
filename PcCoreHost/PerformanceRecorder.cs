using System.Diagnostics;
using System.Text.Json;
using Foundation;
using Microsoft.Xna.Framework;

internal sealed class PerformanceRecorder
{
    private readonly string path;
    private readonly LatestBackgroundWrite<Window> writer;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly bool enabled = NSUserDefaults.StandardUserDefaults.BoolForKey("DmPerformanceRecord");
    private long lastDraw, lastWindow;
    private double? lastTap;
    private Window? current;
    private bool headerWritten;

    internal PerformanceRecorder(string root)
    {
        path = Path.Combine(root,"performance","StarDuo-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+".jsonl");
        writer = new(Write);
        if (enabled) HostedFrameMetrics.Completed = Complete;
    }

    internal void Sample(double? lastTapToMoveMilliseconds = null) => lastTap = lastTapToMoveMilliseconds;

    private sealed class Window
    {
        internal readonly double[] Intervals = new double[2048];
        internal int Count, Overflow, Draws, Callbacks, Updates;
        internal double SumIntervals, Update, Draw, Dispatch, Present, Cadence, Work, MaxDraw, MaxPresent;
        internal double MaxStableSeconds;
        internal int WorkSamples, CallbackGaps, Over33, Over50, Over100;
        internal double MaxInterval;
        internal readonly Dictionary<string,int> Scenes = [], HeatDecisions = [], QualityDecisions = [], ProbeDecisions = [];
        internal long[]? BatchSubmissions;
        internal long? DeferredWorldReleases;
        internal readonly Dictionary<int,int> Requests = [], Thermals = [];
        internal readonly Dictionary<string,int> Reasons = [];
        internal DateTime Timestamp;
        internal double Elapsed;
        internal double? Tap;
        internal int Coalesced, RequestedHz, NextHz;
        internal string LastReason = "startup";
        internal float MinScale = float.MaxValue, MaxScale;
        internal object? Radiance;
        internal string[]? DynamicPatch, RadiancePatch;
    }

    private void Complete()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(started,now).TotalSeconds;
        if (elapsed >= 1800)
        {
            HostedFrameMetrics.Completed = null;
            if (current is { Callbacks: >0 }) Publish(now,elapsed);
            return;
        }
        if (lastWindow == 0) lastWindow = now;
        var w = current ??= new Window();
        w.Callbacks++;
        w.MaxStableSeconds = Math.Max(w.MaxStableSeconds, HostedFrameMetrics.StableFullSeconds);
        w.Updates += HostedFrameMetrics.Updates;
        w.Update += HostedFrameMetrics.UpdateMs;
        w.Draw += HostedFrameMetrics.DrawMs;
        w.Dispatch += HostedFrameMetrics.DispatchMs;
        w.Present += HostedFrameMetrics.PresentMs;
        w.MaxDraw = Math.Max(w.MaxDraw,HostedFrameMetrics.DrawMs);
        w.MaxPresent = Math.Max(w.MaxPresent,HostedFrameMetrics.PresentMs);
        if (HostedFrameMetrics.CallbackMs > 0) { w.Cadence += HostedFrameMetrics.CallbackMs; w.CallbackGaps++; }
        else lastDraw = 0;
        if (HostedFrameMetrics.ActiveWorkMs > 0) { w.Work += HostedFrameMetrics.ActiveWorkMs; w.WorkSamples++; }
        int rate = HostedFrameMetrics.RequestedHz, heat = HostedFrameMetrics.Thermal;
        string reason = HostedFrameMetrics.Reason;
        w.RequestedHz = rate; w.NextHz = HostedFrameMetrics.NextHz; w.LastReason = reason;
        w.Requests[rate] = w.Requests.GetValueOrDefault(rate)+1;
        w.Thermals[heat] = w.Thermals.GetValueOrDefault(heat)+1;
        w.Reasons[reason] = w.Reasons.GetValueOrDefault(reason)+1;
        static void Count(Dictionary<string,int> values, string key) => values[key] = values.GetValueOrDefault(key)+1;
        Count(w.Scenes,HostedFrameMetrics.ScenePhase);
        Count(w.HeatDecisions,HostedFrameMetrics.ThermalDecision);
        if (HostedFrameMetrics.RadianceVisible)
        {
            Count(w.QualityDecisions,HostedFrameMetrics.QualityDecision);
            Count(w.ProbeDecisions,HostedFrameMetrics.ProbeEvidence);
            w.MinScale = Math.Min(w.MinScale,HostedFrameMetrics.RadianceActualScale);
            w.MaxScale = Math.Max(w.MaxScale,HostedFrameMetrics.RadianceActualScale);
        }
        if (HostedFrameMetrics.Drew)
        {
            w.Draws++;
            if (lastDraw != 0)
            {
                double ms = Stopwatch.GetElapsedTime(lastDraw,now).TotalMilliseconds;
                w.SumIntervals += ms;
                w.MaxInterval = Math.Max(w.MaxInterval,ms);
                if (ms > 1000d/30) w.Over33++;
                if (ms > 50) w.Over50++;
                if (ms > 100) w.Over100++;
                if (w.Count < w.Intervals.Length) w.Intervals[w.Count++] = ms;
                else w.Overflow++;
            }
            lastDraw = now;
        }
        if (Stopwatch.GetElapsedTime(lastWindow,now).TotalSeconds >= 10) Publish(now,elapsed);
    }

    private void Publish(long now, double elapsed)
    {
        var w = current!;
        w.BatchSubmissions = (AppDomain.CurrentDomain.GetData("StarDuo.Radiance.BatchCounts") as Func<long[]>)?.Invoke();
        w.DeferredWorldReleases = (AppDomain.CurrentDomain.GetData("StarDuo.Radiance.DeferredReleases") as Func<long>)?.Invoke();
        w.Timestamp = DateTime.UtcNow;
        w.Elapsed = elapsed;
        w.Tap = lastTap;
        w.Coalesced = writer.Coalesced;
        w.DynamicPatch = AppDomain.CurrentDomain.GetData("StarDuo.Optimization.Nook.DynamicShader") as string[];
        w.RadiancePatch = AppDomain.CurrentDomain.GetData("StarDuo.Optimization.phuicmt.SDVRadiance") as string[];
        if (HostedFrameMetrics.RadianceVisible)
            w.Radiance = new { budgetMs = HostedFrameMetrics.RadianceBudgetMs,
                controllerScale = HostedFrameMetrics.RadianceControllerScale, actualScale = HostedFrameMetrics.RadianceActualScale,
                width = HostedFrameMetrics.RadianceWidth, height = HostedFrameMetrics.RadianceHeight,
                softAutoLowered = HostedFrameMetrics.RadianceSoftLowered, autoWhy = HostedFrameMetrics.RadianceWhy,
                effectiveSoft = HostedFrameMetrics.SoftEffective, canReduce = HostedFrameMetrics.CanReduceQuality,
                thermalRequest = HostedFrameMetrics.ThermalCutRequested, thermalStepConfirmed = HostedFrameMetrics.ThermalStepConfirmed, thermalDecision = HostedFrameMetrics.ThermalDecision,
                qualityDecision = HostedFrameMetrics.QualityDecision,
                screenSpace = AppDomain.CurrentDomain.GetData("StarDuo.Radiance.ScreenSpace") as string,
                comparison = HostedFrameMetrics.ProbeEvidence };
        current = null; lastWindow = now;
        writer.Publish(w);
    }

    private static object Patch(string[]? status) => status is { Length: >= 4 }
        ? new { version=status[0], mvid=status[1], rendering=status[2], pacing=status[3], screenSpaceHook=status.Length>4 ? status[4] : null }
        : (object)new { rendering="entry-not-observed", pacing="entry-not-observed" };

    private void Write(Window w)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!headerWritten)
        {
            File.AppendAllText(path, JsonSerializer.Serialize(new { format=2, measurementRevision=4, timing="completed-foreground-draw",
                stages="main-thread wall milliseconds per display callback; present includes blocking; GPU time unavailable",
                qualitySignal="one update plus draw and dispatch; excludes present and time between callbacks",
                runtime=typeof(PerformanceRecorder).Assembly.GetName().Version?.ToString() })+"\n");
            headerWritten = true;
        }
        Array.Sort(w.Intervals,0,w.Count);
        double? P(double n) => w.Count==0 ? null : Math.Round(w.Intervals[(int)Math.Ceiling(n*w.Count)-1],2);
        double Avg(double total,int n) => Math.Round(total/Math.Max(1,n),3);
        long? resident = null;
        try { using var process = Process.GetCurrentProcess(); resident = process.WorkingSet64; } catch (PlatformNotSupportedException) { }
        var record = new { timestampUtc=w.Timestamp, elapsedSeconds=Math.Round(w.Elapsed,2),
            frames=w.Draws, callbacks=w.Callbacks, callbacksWithoutDraw=w.Callbacks-w.Draws,
            maxStableFullSeconds=Math.Round(w.MaxStableSeconds,3), updates=w.Updates, intervalOverflow=w.Overflow,
            fps=w.SumIntervals>0 ? Math.Round((w.Count+w.Overflow)*1000/w.SumIntervals,2) : (double?)null,
            p50Milliseconds=P(.5),p95Milliseconds=P(.95),p99Milliseconds=P(.99), lastTapToMoveMilliseconds=w.Tap,
            maxIntervalMilliseconds=Math.Round(w.MaxInterval,2), longIntervals=new { over33_33=w.Over33, over50=w.Over50, over100=w.Over100 },
            scenePhaseCallbacks=w.Scenes, thermalDecisionCallbacks=w.HeatDecisions, qualityDecisionCallbacks=w.QualityDecisions,
            probeEvidenceCallbacks=w.ProbeDecisions, deferredWorldReleases=w.DeferredWorldReleases, matchedBatchSubmissions=w.BatchSubmissions is { Length: 5 } batch
                ? new { world=batch[1], screen=batch[2], mirrorMap=batch[3], mirrorCopy=batch[4] } : null,
            requestedHz=w.Requests, nextDecisionReasons=w.Reasons, lastRequestedHz=w.RequestedHz, nextRequestedHz=w.NextHz, lastReason=w.LastReason, thermalCallbacks=w.Thermals,
            stages=new { callbackIntervalMs=Avg(w.Cadence,w.CallbackGaps), updateMs=Avg(w.Update,w.Callbacks),
                drawMs=Avg(w.Draw,w.Callbacks), dispatchMs=Avg(w.Dispatch,w.Callbacks), presentMs=Avg(w.Present,w.Callbacks),
                maxDrawMs=Math.Round(w.MaxDraw,2), maxPresentMs=Math.Round(w.MaxPresent,2), gpuMs=(double?)null,
                smoothedActiveWorkMs=Avg(w.Work,w.WorkSamples) },
            radiance=w.Radiance, minActualScale=w.MinScale==float.MaxValue ? (float?)null : w.MinScale, maxActualScale=w.MinScale==float.MaxValue ? (float?)null : w.MaxScale,
            optimizations=new { dynamicShader=Patch(w.DynamicPatch), radiance=Patch(w.RadiancePatch) },
            coalescedWindows=w.Coalesced,residentBytes=resident,managedBytes=GC.GetTotalMemory(false) };
        File.AppendAllText(path,JsonSerializer.Serialize(record)+"\n");
    }
}
