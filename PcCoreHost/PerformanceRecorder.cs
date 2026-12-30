using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;
using Foundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

internal sealed class PerformanceRecorder
{
    private readonly string path;
    private readonly LatestBackgroundWrite<Window> writer;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly bool enabled = NSUserDefaults.StandardUserDefaults.BoolForKey("DmPerformanceRecord") ||
        (LaunchSettings.IntegrationTest ||
            Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") is "mods" or "mods-missing") &&
        Environment.GetEnvironmentVariable("STARDUO_RECORD_TIMELINE") == "1";
    private readonly int[] gcBaseline = new int[3];
    private ForegroundWindow? foreground;
    private NSObject? activated, resigning;
    private string? sceneName;
    private int mineLevel, lastHeat = -2;
    private long lastDraw, lastWindow;
    private bool sceneChanged, protectedInterval;
    private readonly int[] lightingHits = new int[2];
    private double? lastTap;
    private Window? current;
    private bool headerWritten;

    internal PerformanceRecorder(string root)
    {
        path = Path.Combine(root,"performance","StarDuo-"+DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+".jsonl");
        writer = new(Write);
        if (enabled)
        {
            foreground = new ForegroundWindow(started,UIKit.UIApplication.SharedApplication.ApplicationState == UIKit.UIApplicationState.Active);
            var center = NSNotificationCenter.DefaultCenter;
            activated = center.AddObserver(UIKit.UIApplication.DidBecomeActiveNotification, _ => foreground.Changed(Stopwatch.GetTimestamp(),true));
            resigning = center.AddObserver(UIKit.UIApplication.WillResignActiveNotification, _ => foreground.Changed(Stopwatch.GetTimestamp(),false));
            HostedCompanionMetrics.Reset();
            Microsoft.Xna.Framework.Input.HostedInputDevices.TakeCounts();
            for(int g=0;g<3;g++) gcBaseline[g]=GC.CollectionCount(g);
            AppDomain.CurrentDomain.SetData("StarDuo.MineLightingHits",lightingHits);
            HostedTimeline.Enable();
            StarDuo.ModRuntime.DebrisCapacity.Recording=true;
            NativeSlotWork(1, out _, out _);
            HostedFrameMetrics.Completed += Complete;
        }
    }

    internal void Sample(double? lastTapToMoveMilliseconds = null) => lastTap = lastTapToMoveMilliseconds;

    internal void Scene(string? name, int level)
    {
        if (!enabled || (sceneName == name && mineLevel == level && lastHeat == HostedFrameMetrics.Thermal)) return;
        sceneChanged |= sceneName != name || mineLevel != level;
        sceneName = name; mineLevel = level; lastHeat = HostedFrameMetrics.Thermal;
        HostedTimeline.Add(HostedTimeline.Kind.Scene, HostedTimeline.NameId(name ?? ""), level, lastHeat);
    }

    [DllImport("__Internal", EntryPoint="starduo_take_slot_work")]
    private static extern void NativeSlotWork(int enabled, out int misses, out long microseconds);

    [DllImport("__Internal",EntryPoint="starduo_resident_bytes")]
    internal static extern long ResidentBytes();

    private sealed class Window
    {
        internal object? Targets, Debris, ImageDelivery;
        internal int ActiveSamples;
        internal double ActiveWallFraction;
        internal double? FirstFairSeconds, FirstSeriousSeconds;
        internal readonly int[] Collections = new int[3];
        internal long SyncReads, SyncUs;
        internal (int Keys, int Movement, int Buttons, int Scroll) Devices;
        internal Dictionary<string,HostedCompanionMetrics.Upload> Uploads = new();
        internal HostedCompanionMetrics.EventResult[] Interactions = [];

        internal readonly double[] Intervals = new double[2048];
        internal readonly byte[] Contexts = new byte[2048];
        internal int DynamicMine, RadianceMine;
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
        internal HostedTimeline.Entry[] Events = [];
        internal int LostEvents, EndingMineLevel;
        internal string? EndingLocation;
    }

    private void Complete()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(started,now).TotalSeconds;
        if (elapsed >= 65 * 60)
        {
            HostedFrameMetrics.Completed -= Complete;
            if(activated != null) NSNotificationCenter.DefaultCenter.RemoveObserver(activated);
            if(resigning != null) NSNotificationCenter.DefaultCenter.RemoveObserver(resigning);
            StarDuo.ModRuntime.DebrisCapacity.Recording=false;
            HostedTimeline.Disable();
            NativeSlotWork(0, out _, out _);
            if (current is { Callbacks: >0 }) Publish(now,elapsed);
            return;
        }
        if (lastWindow == 0) lastWindow = now;
        var w = current ??= new Window();
        NativeSlotWork(1, out int misses, out long slotUs);
        if (misses > 0) HostedTimeline.Add(HostedTimeline.Kind.NativeSlots, misses, slotUs);
        w.Callbacks++;
        if (UIKit.UIApplication.SharedApplication.ApplicationState == UIKit.UIApplicationState.Active) w.ActiveSamples++;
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
        if (heat == 1) w.FirstFairSeconds ??= elapsed;
        if (heat == 2) w.FirstSeriousSeconds ??= elapsed;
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
        // Attribute a delivered interval, including any intervening callbacks without a draw.
        // The last location of a ten-second window cannot describe earlier intervals.
        string phase = HostedFrameMetrics.ScenePhase;
        sceneChanged |= phase == "transition";
        protectedInterval |= heat >= 2 || reason is "thermal-fair" or "thermal-serious" or "thermal-critical";
        if (HostedFrameMetrics.Drew)
        {
            w.Draws++;
            if (lastDraw != 0)
            {
                double ms = Stopwatch.GetElapsedTime(lastDraw,now).TotalMilliseconds;
                HostedCompanionMetrics.Delivered(ms,rate);
                w.SumIntervals += ms;
                w.MaxInterval = Math.Max(w.MaxInterval,ms);
                if (ms > 1000d/30) w.Over33++;
                if (ms > 50) w.Over50++;
                if (ms > 33.34) HostedTimeline.Add(HostedTimeline.Kind.FrameGap, (long)(ms*1000), HostedFrameMetrics.Updates, rate);
                if (ms > 100) w.Over100++;
                if (w.Count < w.Intervals.Length)
                {
                    int kind = sceneChanged ? 2 : phase switch {
                        "outdoor-world" or "indoor-world" => 0, "menu" => 1, "event" => 3, _ => 4 };
                    w.Contexts[w.Count] = (byte)(kind | (protectedInterval ? 8 : 0));
                    w.Intervals[w.Count++] = ms;
                }
                else w.Overflow++;
            }
            lastDraw = now;
            sceneChanged = protectedInterval = false;
        }
        if (Stopwatch.GetElapsedTime(lastWindow,now).TotalSeconds >= 10) Publish(now,elapsed);
    }

    private void Publish(long now, double elapsed)
    {
        var w = current!;
#if PRECOMPILED_PC_CORE
        w.ImageDelivery = PcCompanion.TakeImageStats();
#endif
        w.DynamicMine = lightingHits[0]; w.RadianceMine = lightingHits[1];
        lightingHits[0] = lightingHits[1] = 0;
        w.Events = HostedTimeline.Take(out w.LostEvents);
        static int[] Size(Point p) => new[]{p.X,p.Y};
        var hud=StardewValley.Game1.game1?.uiScreen;
        w.Targets=new { worldPolicy=HostedWorldBudget.Selection, worldLogical=new[]{HostedWorldBudget.LogicalWidth,HostedWorldBudget.LogicalHeight},
            worldPixels=new[]{HostedWorldBudget.PixelWidth,HostedWorldBudget.PixelHeight},hudPixels=hud==null?null:new[]{hud.ActualWidth,hud.ActualHeight},
            thermalActuator=HostedFrameMetrics.ThermalActuator, thermalStepConfirmed=HostedFrameMetrics.ThermalStepConfirmed, memoryHold=HostedWorldBudget.MemoryHold,
            dsDepthLastSeen=Size(HostedFrameMetrics.EffectTarget(3)),dsWaterLastSeen=Size(HostedFrameMetrics.EffectTarget(4)),
            radianceLastSeen=Size(HostedFrameMetrics.EffectTarget(5)) };
        w.Debris=StarDuo.ModRuntime.DebrisCapacity.TakeWindow();
        w.EndingMineLevel = mineLevel;
        w.EndingLocation = sceneName;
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
                worldBasis = HostedFrameMetrics.RadianceWorldBasis, relativeToWorld = HostedFrameMetrics.RadianceActualScale/HostedFrameMetrics.RadianceWorldBasis,
                width = HostedFrameMetrics.RadianceWidth, height = HostedFrameMetrics.RadianceHeight,
                softAutoLowered = HostedFrameMetrics.RadianceSoftLowered, autoWhy = HostedFrameMetrics.RadianceWhy,
                effectiveSoft = HostedFrameMetrics.SoftEffective, canReduce = HostedFrameMetrics.CanReduceQuality,
                thermalRequest = HostedFrameMetrics.ThermalCutRequested, thermalStepConfirmed = HostedFrameMetrics.ThermalStepConfirmed, thermalDecision = HostedFrameMetrics.ThermalDecision,
                qualityDecision = HostedFrameMetrics.QualityDecision,
                screenSpace = AppDomain.CurrentDomain.GetData("StarDuo.Radiance.ScreenSpace") as string,
                comparison = HostedFrameMetrics.ProbeEvidence };
        for(int g=0;g<3;g++)
        {
            int end=GC.CollectionCount(g);
            w.Collections[g]=end-gcBaseline[g]; gcBaseline[g]=end;
        }
        w.ActiveWallFraction = foreground!.Take(now);
        w.Uploads = HostedCompanionMetrics.TakeIO(out w.SyncReads,out w.SyncUs);
        w.Interactions = HostedCompanionMetrics.TakeEvents();
        w.Devices = Microsoft.Xna.Framework.Input.HostedInputDevices.TakeCounts();
        current = null; lastWindow = now;
        writer.Publish(w);
    }

    private static object Patch(string[]? status) => status is { Length: >= 4 }
        ? new { version=status[0], mvid=status[1], rendering=status[2], pacing=status[3], screenSpaceHook=status.Length>4 ? status[4] : null,
            farWaterFill=status.Length>5 ? status[5] : null, mineLighting=status.Length>6 ? status[6] : null }
        : (object)new { rendering="entry-not-observed", pacing="entry-not-observed" };

    // Summarize the bounded window on the existing writer. A missing stream
    // sample is distinct from observing an empty OpenAL queue.
    private static object EventSummary(HostedTimeline.Entry[] events)
    {
        int cues=0, feeds=0, restarts=0, poolsFull=0, reads=0;
        long? minQueued=null, maxFeed=null, maxCue=null, maxCueLock=null, minFreeVoices=null;
        long mostSteps=0, slowestStep=0, nativeSlots=0, nativeUs=0, readUs=0, pixels=0;
        foreach(var e in events)
        {
            switch(e.Type)
            {
                case HostedTimeline.Kind.Update:
                    mostSteps=Math.Max(mostSteps,e.A);slowestStep=Math.Max(slowestStep,e.C);break;
                case HostedTimeline.Kind.StreamQueue: minQueued=Math.Min(minQueued??long.MaxValue,e.B);break;
                case HostedTimeline.Kind.AudioRefill: feeds++;maxFeed=Math.Max(maxFeed??0,e.B);break;
                case HostedTimeline.Kind.AudioRestart: restarts++;break;
                case HostedTimeline.Kind.CueStart: cues++;maxCue=Math.Max(maxCue??0,e.C);break;
                case HostedTimeline.Kind.CueLock: maxCueLock=Math.Max(maxCueLock??0,e.C);break;
                case HostedTimeline.Kind.AudioVoice:
                    minFreeVoices=Math.Min(minFreeVoices??long.MaxValue,e.B);
                    if(e.C<0)poolsFull++;
                    break;
                case HostedTimeline.Kind.AtlasRead: reads++;pixels+=e.A*e.B;readUs+=e.C;break;
                case HostedTimeline.Kind.NativeSlots: nativeSlots+=e.A;nativeUs+=e.B;break;
            }
        }
        return new { maxStepsPerCallback=mostSteps,maxSingleUpdateMs=slowestStep/1000d,
            inventory=new{atlasReads=reads,readPixels=pixels,getDataMs=readUs/1000d,nativeMisses=nativeSlots,nativeRefineMs=nativeUs/1000d},
            audio=new{cueStarts=cues,maxCueStartMs=maxCue/1000d,maxCueLockWaitMs=maxCueLock/1000d,refills=feeds,maxRefillGapMs=maxFeed/1000d,
                minQueuedMs=minQueued/1000d,sourceRestarts=restarts,minAvailableVoices=minFreeVoices,deniedVoices=poolsFull} };
    }

    // Only the background writer groups samples. Preserve actual maxima and exact
    // threshold counts before the 0.1 ms histogram rounds up.
    private static object SplitIntervals(Window w)
    {
        string[] names = ["control","menu","transition","event","loading"];
        return Enumerable.Range(0,w.Count).GroupBy(i=>w.Contexts[i]).Select(g=>
        {
            var times = g.Select(i=>w.Intervals[i]).ToArray();
            return new { phase=names[g.Key & 7], thermalProtection=(g.Key & 8)!=0,
                intervals=times.Length, intervalTotalMs=times.Sum(), rawMaxMs=times.Max(),
                longIntervals=new { over33_33=times.Count(t=>t>1000d/30), over50=times.Count(t=>t>50), over100=times.Count(t=>t>100) },
                intervalHistogram=times.GroupBy(ms=>(int)Math.Ceiling(ms*10)).ToDictionary(group=>group.Key,group=>group.Count()) };
        }).ToArray();
    }

    private void Write(Window w)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!headerWritten)
        {
            File.AppendAllText(path, JsonSerializer.Serialize(new { format=2, measurementRevision=11, runtimeStrategy=RuntimeProfile.Strategy, aotProfile=RuntimeProfile.Name, corlibProbeMs=RuntimeProfile.ProbeMilliseconds, timing="completed-foreground-draw",
                events="monotonic us from recording start; Update(step,callback,wallUs), FrameGap(us,updates,Hz), Scene(locationHash,mineLevel,thermal), AtlasDraw(slots,pixels,us), AtlasRead(width,height,us), CompanionBuild(surfaceBits,page,us), StatePublish(jsonChars,keys,us), NativeSlots(cacheMisses,totalUs), StreamQueue(source,estimatedQueuedUs,ageSinceRefillUs), AudioRefill(source,gapUs), AudioRestart(source), CueStart/CueSubmit(cueHash,0,wallUs), CueLock(cueHash,activeCues,acquireWallUs), AssetRead(assetHash,inputBytes,wallUs), WaveRead(source,bytes,wallUs), OggWait(source,submitted,wallUs), AudioVoice(source,available,1=reserve/0=recycle/-1=exhausted), WorldTargets(width,height,0=camera/1=world-pixels/2=HUD/3=DS-depth/4=DS-water/5=Radiance), WorldBudget(tier,reason,worldColorBytes), CompanionImages(count,0,wallUs), SyncReadback(width,height,wallUs), DefaultDepth(callerHash,depth,stencil), ReadbackIssue(width,height,cpuUs), ReadbackReady(pixels,token,copyCpuUs), ImageCompletion(publishedBytes,pendingStreams,wallUs), " +
                    "LateCallback(displayUs,completionUs,updatesOrNegativeOneMinusUpdatesIfSkipped), CallbackWork(updateUs,drawUs,dispatchAndPresentUs), " +
                    "ShaderCalls(slot,calls,timed), ShaderTime(slot,timed,sampledInclusiveUs), ZoomAllocation(logicalWidth,logicalHeight,physicalPixels), " +
                    "UpdateCarry(completed,carried,callback)",
                stages="main-thread wall milliseconds per display callback; present includes blocking; GPU time unavailable",
                qualitySignal="one update plus draw and dispatch; excludes present and time between callbacks",
                runtime=typeof(PerformanceRecorder).Assembly.GetName().Version?.ToString() })+"\n");
            headerWritten = true;
        }
        var intervalGroups = SplitIntervals(w);
        Array.Sort(w.Intervals,0,w.Count);
        double? P(double n) => w.Count==0 ? null : Math.Round(w.Intervals[(int)Math.Ceiling(n*w.Count)-1],2);
        double Avg(double total,int n) => Math.Round(total/Math.Max(1,n),3);
        long measuredResident = ResidentBytes();
        long? resident=measuredResident>=0?measuredResident:null;
        var record = new { timestampUtc=w.Timestamp, elapsedSeconds=Math.Round(w.Elapsed,2),
            firstFairSeconds=w.FirstFairSeconds, firstSeriousSeconds=w.FirstSeriousSeconds,
            activeSamples=w.ActiveSamples, activeFraction=(double)w.ActiveSamples/Math.Max(1,w.Callbacks),
            activeWallFraction=w.ActiveWallFraction, eligibleForSummary=100L*w.ActiveSamples>=95L*w.Callbacks && w.ActiveWallFraction>=.95, gcCollections=w.Collections,
            asyncReadback=w.ImageDelivery,
            syncReadback=new {count=w.SyncReads,milliseconds=w.SyncUs/1000d},
            deviceInput=new {keyEdges=w.Devices.Keys, pointerMoves=w.Devices.Movement,
                buttonEdges=w.Devices.Buttons, scrollEvents=w.Devices.Scroll},
            textureUploads=new { calls=w.Uploads.Values.Sum(u=>u.Calls), bytes=w.Uploads.Values.Sum(u=>u.Bytes),
                assemblies=w.Uploads.Select(e=>new {assembly=e.Key,calls=e.Value.Calls,bytes=e.Value.Bytes}),
                top5=w.Uploads.OrderByDescending(e=>e.Value.Bytes).ThenBy(e=>e.Key,StringComparer.Ordinal).Take(5)
                    .Select(e=>new {assembly=e.Key,calls=e.Value.Calls,bytes=e.Value.Bytes}) },
            userCapCallbacks=w.Reasons.GetValueOrDefault("user-cap"), menuCapCallbacks=w.Reasons.GetValueOrDefault("menu-cap"),
            afterTenDraws=w.Interactions.Select((e,i)=>new {interaction=((HostedCompanionMetrics.Interaction)i).ToString(),
                completed=e.Count,maxIntervalMs=e.LongestMs,missedVsync=e.Missed}),
            intervalHistogram=w.Intervals.Take(w.Count).GroupBy(ms=>(int)Math.Ceiling(ms*10)).ToDictionary(group=>group.Key,group=>group.Count()),
            intervalGroups, rawMaxMs=w.Count+w.Overflow>0 ? w.MaxInterval : (double?)null,
            mineLightingSkips=new { dynamicShader=w.DynamicMine, radiance=w.RadianceMine },
            frames=w.Draws, intervals=w.Count+w.Overflow, intervalTotalMs=w.SumIntervals, callbacks=w.Callbacks, callbacksWithoutDraw=w.Callbacks-w.Draws,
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
            timeline=w.Events.Select(e=>new {us=e.At,kind=e.Type.ToString(),a=e.A,b=e.B,c=e.C}),
            observedEvents=EventSummary(w.Events),timelineOverwritten=w.LostEvents,endingLocation=w.EndingLocation,endingMineLevel=w.EndingMineLevel,
            debris=w.Debris,targets=w.Targets,coalescedWindows=w.Coalesced,residentBytes=resident,managedBytes=GC.GetTotalMemory(false) };
        File.AppendAllText(path,JsonSerializer.Serialize(record)+"\n");
    }
}
