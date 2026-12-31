using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

internal static class Program
{
    static void Check(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
    }
    static void PublishGeometry(int width = 2400, int height = 1350)
    {
        var pixels = HostedWorldBudget.Fit(width,height,HostedWorldBudget.Tier);
        HostedWorldBudget.SetGeometry(width,height,pixels.X,pixels.Y);
        HostedFrameMetrics.WorldBudgetChanged();
    }
    static void CheckZoomAllocation()
    {
        Check(!WorldTargetPlan.KeepZoomSpare(2868,1320,2868,1320,false), "no extra target on indoor budget changes");
        Check(!WorldTargetPlan.KeepZoomSpare(2868,1320,2868,1320,true), "same logical size during zoom");
        Check(!WorldTargetPlan.KeepZoomSpare(2868,1320,1320,2868,false), "no spare across rotation");
        Check(WorldTargetPlan.KeepZoomSpare(2868,1320,2295,1056,true), "preserve reverse pinch reuse");
        Point view=new(2420,1668), small=new(1467,1011), hd=new(1567,1080);
        HostedWorldBudget.Configure("1080");
        foreach (var canvas in new[] { view, new Point(3227,2224), new Point(2224,3227), new Point(2862,1320) })
        {
            var pixels = HostedWorldBudget.Fit(canvas.X,canvas.Y,2);
            var shadow = new Point(canvas.X+256,canvas.Y+320);
            HostedWorldBudget.SetGeometry(small.X,small.Y,small.X,small.Y); // preceding frame
            var mask = HostedWorldBudget.FitShadow("Shadow",shadow.X,shadow.Y,canvas.X,canvas.Y);
            Check(mask.X < shadow.X && mask.Y < shadow.Y &&
                (long)mask.X*canvas.X >= (long)shadow.X*pixels.X &&
                (long)mask.Y*canvas.Y >= (long)shadow.Y*pixels.Y,"shadow covers all world pixels");
            Check(HostedWorldBudget.FitShadow("BelowBuildingsShadow",shadow.X,shadow.Y,canvas.X,canvas.Y)==mask &&
                HostedWorldBudget.FitShadow("StackedMask",shadow.X,shadow.Y,canvas.X,canvas.Y)==shadow,"only paired RGBA shadows");
            Check(HostedWorldBudget.FitShadow("Shadow",shadow.X+1,shadow.Y,canvas.X,canvas.Y).X==shadow.X+1,"mismatched logical size");
            HostedWorldBudget.SetGeometry(canvas.X,canvas.Y,pixels.X,pixels.Y);
            Check(HostedWorldBudget.FitShadow("Shadow",shadow.X,shadow.Y,canvas.X,canvas.Y)==mask,"zoom allocation matches published geometry");
        }
        Check(HostedWorldBudget.FitShadow("Shadow",1723,1331,1467,1011)==new Point(1723,1331),"native viewport never enlarged");
        Check(HostedWorldBudget.FitShadow("Shadow",3483,2544,2420,1668)==new Point(3483,2544),"stale pool rejected");
        HostedWorldBudget.SetGeometry(view.X,view.Y,hd.X,hd.Y);
        foreach (var mode in new[] { "original", "auto", "720", "900" })
        {
            HostedWorldBudget.Configure(mode);
            Check(HostedWorldBudget.FitShadow("Shadow",2676,1988,view.X,view.Y)==new Point(2676,1988),"other policies unchanged");
        }
        HostedWorldBudget.Configure("1080");
        HostedWorldBudget.SetGeometry(small.X,small.Y,small.X,small.Y);
        Check(WorldTargetPlan.CanFitZoom(view,view,small,small,2420,1668,1,hd),"small world to 100%");
        HostedWorldBudget.SetGeometry(2420,1668,hd.X,hd.Y);
        Check(WorldTargetPlan.CanFitZoom(view,view,view,hd,3227,2224,.75f,hd),"100% to 75%");
        Check(!WorldTargetPlan.CanFitZoom(view,view,view,hd,3226,2224,.75f,hd),"rounding mismatch");
        Check(!WorldTargetPlan.CanFitZoom(view,view,view,view,3227,2224,.75f,hd),"stale physical geometry");
        Check(!WorldTargetPlan.CanFitZoom(small,view,view,hd,3227,2224,.75f,hd),"resized drawable");
        Check(!WorldTargetPlan.CanFitZoom(view,new(1668,2420),view,hd,2224,3227,.75f,new(1080,1567)),"rotation");
        Check(!WorldTargetPlan.CanFitZoom(view,view,view,hd,2420,1668,1,hd),"same-size path unchanged");
        Check(!WorldTargetPlan.CanFitZoom(view,view,view,hd,3227,2224,.75f,new(3227,2224)),"stock pixels");
        foreach(float z in new[]{0,-1,float.NaN,float.PositiveInfinity})
            Check(!WorldTargetPlan.CanFitZoom(view,view,view,hd,3227,2224,z,hd),"unknown zoom");
        foreach(var name in new[]{"720","900","1080","hd","auto","original"})
        foreach(Point window in new Point[]{new(2420,1668),new(1668,2420),new(2622,1206),new(1792,828)})
        {
            int tier=HostedWorldBudget.Configure(name);
            if(tier==-1) tier=HostedWorldBudget.Tier;
            var pixels=HostedWorldBudget.Fit(window.X,window.Y,tier);
            HostedWorldBudget.SetGeometry(window.X,window.Y,pixels.X,pixels.Y);
            foreach(float z in new[]{.75f,.80f,.9f,1.25f,1.5f})
            {
                int w=(int)Math.Ceiling(window.X*(1f/z)), h=(int)Math.Ceiling(window.Y*(1f/z));
                var fit=HostedWorldBudget.Fit(w,h,tier);
                Check(WorldTargetPlan.CanFitZoom(window,window,window,pixels,w,h,z,fit)==(fit.X<w && fit.Y<h),
                    "same physical target as normal budget, no upsampling");
            }
        }
    }
    static void CheckShortCarry()
    {
        var step=TimeSpan.FromTicks(166667);
        long heavy=System.Diagnostics.Stopwatch.Frequency/50;
        var drain=new HostedWarpCatchUp();
        HostedFrameMetrics.SetScene(new object(),"outdoor-world");
        HostedFramePacing.AllowWorldSlices=true;
        HostedFrameMetrics.Thermal=0;
        drain.Reset();
        void Frame(int hz=30, double draw=.027, int steps=2) =>
            HostedFrameMetrics.End(hz,hz,"load",true,.033,steps,.006*steps,draw,0,0,0,10);
        TimeSpan remaining=step*4;
        Frame(60);
        Check(!drain.Begin(ref remaining,true,step),"do not change full rate");
        Frame(30,.016);
        Check(!drain.Begin(ref remaining,true,step),"fast draw");
        Frame();
        HostedFrameMetrics.Thermal=2;
        Check(!drain.Begin(ref remaining,true,step),"serious protection");
        HostedFrameMetrics.Thermal=0;
        Check(!drain.Begin(ref remaining,false,step),"no variable step");
        Check(drain.Begin(ref remaining,true,step),"heavy four-step callback");
        remaining-=step*3;
        Check(!drain.Yield(ref remaining,step,3,heavy/2),"fast update should finish");
        HostedFramePacing.AllowWorldSlices=false;
        Check(!drain.Yield(ref remaining,step,3,heavy),"interrupted by menu");
        HostedFramePacing.AllowWorldSlices=true;
        for(int next=0; next<=7; next++)
        {
            var fraction=TimeSpan.FromTicks(8123);
            remaining=step*4+fraction;
            Check(drain.Begin(ref remaining,true,step),"eligible");
            remaining-=step*2;
            Check(!drain.Yield(ref remaining,step,2,heavy),"cannot hold two steps");
            remaining-=step;
            Check(drain.Yield(ref remaining,step,3,heavy) && remaining==fraction,"whole tick only");
            remaining+=step*next;
            HostedFramePacing.AllowWorldSlices=next!=1;
            bool split=drain.Begin(ref remaining,true,step);
            Check(split==(next==7) && remaining==step*(next+1)+fraction,"repay immediately including menu or new stall");
            HostedFramePacing.AllowWorldSlices=true;
        }
        drain.Reset();
        long elapsed=0,stepsDone=0;
        remaining=TimeSpan.Zero;
        for(int i=0;i<=10000;i++)
        {
            var incoming=i==10000 ? 0 : (i%3==1 ? 2 : 4)*step.Ticks+i%41;
            remaining+=TimeSpan.FromTicks(incoming);
            elapsed+=incoming;
            bool split=drain.Begin(ref remaining,true,step);
            int count=0;
            while(remaining>=step)
            {
                remaining-=step; stepsDone++; count++;
                if(split && drain.Yield(ref remaining,step,count,heavy))break;
            }
            long debt=elapsed-stepsDone*step.Ticks-remaining.Ticks;
            Check(debt==0 || debt==step.Ticks,"debt outside one tick");
        }
        Check(stepsDone*step.Ticks+remaining.Ticks==elapsed,"short cadence changed elapsed time");
        Frame(60);
        HostedFramePacing.AllowWorldSlices=false;
    }

    static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Choose a frame budget check (e.g. stable, tablet, world or recovery).");
        HostedFrameMetrics.Reset();
        HostedFramePacing.GameplayActive = true;
        HostedFrameMetrics.Thermal = 1;
        HostedWorldBudget.Automatic = args[0] != "fixed";
        PublishGeometry();
        switch (args[0])
        {
            case "voices":
                VoiceChecks.CheckPool();
                break;
            case "dual-middle":
            case "single-middle":
            {
                bool dual = args[0] == "dual-middle";
                HostedFrameMetrics.Thermal = 0;
                HostedFrameMetrics.SetEffectTarget(3, 800, 450);
                if (dual) HostedFrameMetrics.SetRadianceQuality(.8f, .5f, 720, 405, false, "test");
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                for (int i = 0; i < 240 && !HostedWorldBudget.Pending; ++i)
                    rate = link.Observe(60, true, 0, .029, .028, .003, true);
                Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 1, "first step did not request 900");
                PublishGeometry();
                for (int i = 0; i < 285 && !HostedWorldBudget.Pending && rate == 60; ++i)
                    rate = link.Observe(60, true, 0, .029, .028, .003, true);
                if (!dual)
                {
                    Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 0, "unrelated path blocked");
                    break;
                }
                Check(rate == 30 && !HostedWorldBudget.Pending && HostedWorldBudget.Tier == 1, "waterfall to 720");
                for (int i = 0; i < 360; i++)
                    rate = link.Observe(60, true, 0, 1d / 30, .030, .005, true);
                Check(rate == 30 && HostedWorldBudget.Tier == 1, "unnecessary second cut");
                for (int i = 0; i < 100 && !HostedWorldBudget.Pending; i++)
                    rate = link.Observe(60, true, 0, .051, .048, .010, true);
                Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 0, "missed slower cadence without fallback");
                break;
            }
            case "return-middle":
            case "return-middle-slow":
            case "return-middle-memory":
            case "return-middle-small-slip":
            case "middle-intermittent":
            case "middle-continuous":
            case "middle-continuous-memory":
            case "middle-continuous-hot":
            case "middle-continuous-no-forty":
            case "middle-continuous-gpu-unknown":
            {
                // Recover in the lighter scene, then walk into a busier one
                // with both effects and a settled, automatic middle target.
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                Check(HostedWorldBudget.Request(false), "no middle target");
                PublishGeometry();
                HostedWorldBudget.Elapse(2);
                HostedWorldBudget.Elapse(2);
                HostedFrameMetrics.SetRadianceControl(true, false);
                int rate = 60;
                double now = 0;
                void Draw(double gap, double work, double extra = 0, bool drew = true)
                {
                    int requested = rate;
                    HostedFrameMetrics.SetEffectTarget(3, 800, 450);
                    HostedFrameMetrics.ReadRadianceWork(16.67);
                    HostedFrameMetrics.SetRadianceQuality(.9f, .9f, 1440, 810, false, "test");
                    rate = link.Observe(60, true, 0, gap, work + extra, extra, drew);
                    HostedFrameMetrics.End(requested, rate, link.Reason, drew, gap, extra > 0 ? 2 : 1,
                        .005 + extra, work - .005, 0, 0, extra, now += gap);
                }
                for (int i = 0; i < 400 && rate == 60; i++) Draw(.026, .022);
                Check(rate == 40 && HostedWorldBudget.Tier == 1, "no initial forty");
                HostedFrameMetrics.SetScene(new object(), "world");
                Draw(.8, .8);
                for (int i = 0; i < 1000 && rate == 40; i++) Draw(.025, .0154, i % 2 == 0 ? .005 : 0);
                for (int i = 0; i < 240; i++) Draw(1d / 60, .0154);
                Check(rate == 60 && link.Reason == "full-rate", "no successful recovery");
                HostedFrameMetrics.SetScene(new object(), "world");
                Draw(1.8, 1.8);
                if (args[0].StartsWith("middle-", StringComparison.Ordinal))
                {
                    // Reproduce delivery on the edge of the overload threshold.
                    // A 120 Hz display alternates two and three refresh gaps.
                    // Preserve the ordinary lighting trial on a small miss.
                    bool pulse = args[0] == "middle-intermittent";
                    bool memory = args[0] == "middle-continuous-memory";
                    bool hot = args[0] == "middle-continuous-hot";
                    bool noForty = args[0] == "middle-continuous-no-forty";
                    bool unknown = args[0] == "middle-continuous-gpu-unknown";
                    if (memory) HostedWorldBudget.MemoryWarning();
                    if (hot) HostedFrameMetrics.Thermal = 1;
                    if (noForty) link.SupportsForty = false;
                    bool sawTrial = false;
                    for (int block = 0; block < 80 && rate == 60 && !HostedWorldBudget.Pending; block++)
                    {
                        // About 51 FPS under pressure, then 54 FPS. The latter
                        // clears overload but is not enough to raise quality.
                        bool busy = !pulse || block % 5 < 3;
                        int count = busy ? 31 : 33;
                        for (int i = 0; i < count && rate == 60 && !HostedWorldBudget.Pending; i++)
                        {
                            bool slow = i % (busy ? 3 : 5) == 0;
                            Draw(slow ? .0251 : .0167, unknown ? .012 : .0173, i % 6 == 2 ? .004 : 0);
                            sawTrial |= HostedFrameMetrics.WantsQualityTrial;
                        }
                    }
                    Check(sawTrial, "lost effect trial");
                    if (memory || hot || noForty || unknown)
                        Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 0, "blocked ordinary world fallback");
                    else if (pulse)
                        Check(rate == 60 && !HostedWorldBudget.Pending && HostedWorldBudget.Tier == 1,
                            "combined unrelated pressure pulses into one world cut");
                    else
                    {
                        Check(rate == 40 && link.Reason == "protect-middle-at-forty" && !HostedWorldBudget.Pending &&
                            HostedWorldBudget.Tier == 1, "lost middle target after sustained small misses");
                        for (int i = 0; i < 500; i++) Draw(.025, .0173, i % 2 == 0 ? .004 : 0);
                        Check(rate == 40 && HostedWorldBudget.Tier == 1, "unstable after small-miss recovery");
                        Check(link.Observe(60, true, 35, .025, .020, 0, true) == 30, "serious thermal ceiling lost");
                    }
                    break;
                }
                if (args[0] == "return-middle-memory") HostedWorldBudget.MemoryWarning();
                bool smaller = args[0] == "return-middle-small-slip";
                for (int i = 0; i < 450 && rate == 60 && !HostedWorldBudget.Pending; i++)
                {
                    double gap = smaller ? ((i & 1) == 0 ? .024 : .016) : .025;
                    Draw(gap, .0186, (i & 1) == 0 ? .005 : 0, i % 48 != 7);
                    if (smaller || HostedWorldBudget.MemoryHold) continue;
                    Check(!HostedFrameMetrics.WantsQualityTrial, "spent lighting before trying a sustainable middle cadence");
                }
                if (smaller || HostedWorldBudget.MemoryHold)
                {
                    Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 0, "blocked normal trial or memory fallback");
                    break;
                }
                Check(rate == 40 && link.Reason == "protect-middle-at-forty" && !HostedWorldBudget.Pending && HostedWorldBudget.Tier == 1,
                    "recovery spent the last resolution step");
                for (int i = 0; i < 800; i++) Draw(.025, .0186, (i & 1) == 0 ? .005 : 0);
                Check(rate == 40 && HostedWorldBudget.Tier == 1, "unstable middle cadence");
                if (args[0] == "return-middle-slow")
                {
                    for (int i = 0; i < 180 && !HostedWorldBudget.Pending; i++) Draw(.052, .036, .011);
                    Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier == 0, "loss of emergency resolution fallback");
                }
                else Check(link.Observe(60, true, 47, .033, .001, 0, true) == 20, "loss of critical protection");
                break;
            }
            case "forty-pulse":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                void Callback(double gap, double work, double extra = 0, bool drew = true)
                    => rate = link.Observe(60, true, 0, gap, work, extra, drew);
                for (int i = 0; i < 100 && rate == 60; ++i) Callback(.026, .0215);
                Check(rate == 40, "no initial forty");
                // One short hitch and the following catch-up updates. Costs on
                // ordinary two-step callbacks can exceed 25 ms even at 40 Hz.
                Callback(.044, .043, .020);
                Callback(.037, .028, .009);
                Callback(.044, .038, .010);
                Callback(.092, .092);
                Callback(.058, .052, .030);
                Callback(.036, .028, .0053);
                for (int i = 0; i < 96; ++i)
                {
                    bool twice = i % 2 == 0;
                    Callback(.025, twice ? .0269 : .0216, twice ? .0053 : 0);
                    Check(rate == 40, "one burst demoted a recoverable 40 Hz stream");
                }
                for (int i = 0; i < 60 && rate == 40; ++i) Callback(.0335, .0268, .0053);
                Check(rate == 30, "sustained missed delivery needs a lower rate");
                break;
            }
            case "forty-emergency":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                for (int i = 0; i < 100 && rate == 60; ++i)
                    rate = link.Observe(60, true, 0, .026, .0215, 0, true);
                Check(rate == 40, "no initial forty");
                for (int i = 0; i < 14; i++) rate = link.Observe(60, true, 0, .047, .045, .012, true);
                Check(rate == 30, "severely late frames should fall back in a single window");
                Check(link.Observe(60, true, 47, .033, .001, 0, true) == 20, "thermal protection");
                break;
            }
            case "lighting-pulse":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                double now = 10;
                void Deliver(double interval)
                {
                    now += interval;
                    HostedFrameMetrics.End(40, 40, "sustained-load", true, interval, 2, .010, .016, 0, 0, .005, now);
                }
                for (int i = 0; i < 100; i++) Deliver(.025);
                Deliver(.096);
                Deliver(.057);
                Check(!HostedFrameMetrics.AllowRadianceCut(22), "one pulse cut lighting");
                for (int i = 0; i < 150; i++) Deliver(.025);
                Check(!HostedFrameMetrics.AllowRadianceCut(22), "recovered cadence still cut lighting");
                for (int i = 0; i < 80; i++) Deliver(.034);
                Check(HostedFrameMetrics.AllowRadianceCut(22), "ignored persistent misses");
                HostedFrameMetrics.SetScene(new object(), "outdoor-world");
                Check(!HostedFrameMetrics.AllowRadianceCut(22), "carried misses across a warp");
                HostedFrameMetrics.Thermal = 1;
                Check(HostedFrameMetrics.AllowRadianceCut(22), "blocked warm intervention");
                break;
            }
            case "lighting-alternating-steps":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                double deliveredAt = 1;
                // A 60 Hz simulation at a 40 Hz display cadence can alternate
                // 33.4 / 16.6 ms completion gaps for many seconds.
                for (int i = 0; i < 1200; i++)
                {
                    bool two = (i & 1) == 0;
                    double gap = two ? .03344 : .01656;
                    deliveredAt += gap;
                    HostedFrameMetrics.End(40, 40, "sustained-load", true, .025, two ? 2 : 1,
                        two ? .010 : .005, .0134, 0, 0, two ? .005 : 0, deliveredAt);
                    Check(!HostedFrameMetrics.AllowRadianceCut(20), "on-time alternating delivery triggered a quality cut");
                }
                for (int i = 0; i < 240; i++)
                    HostedFrameMetrics.End(40, 40, "sustained-load", true, .030, 2, .012, .016, 0, 0, .006, deliveredAt += .030);
                Check(HostedFrameMetrics.AllowRadianceCut(22), "sustained deficit did not release the quality hold");
                break;
            }
            case "pre-fair-forty":
            case "pre-fair-thirty":
            case "pre-fair-alternating":
            case "pre-fair-overload":
            case "pre-fair-memory":
            case "pre-fair-user":
            case "pre-fair-single":
            case "pre-fair-scene":
            case "pre-fair-full":
            {
                // Replay the interval between the first Fair sample in town
                // and the existing sustained-heat request. No simulated heat
                // is injected into the app or the device.
                string test = args[0];
                int hz = test == "pre-fair-thirty" ? 30 : test == "pre-fair-full" ? 60 : 40;
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.TargetHz = test == "pre-fair-user" ? hz : 60;
                HostedFrameMetrics.Thermal = 0;
                HostedFrameMetrics.SetRadianceControl(true, false);
                HostedFrameMetrics.SetRadianceWorldBasis(.4f);
                HostedFrameMetrics.SetScene(new object(), "outdoor-world");
                double now = 10;
                void Simulate(int i, float scale, double gap)
                {
                    if (test != "pre-fair-single") HostedFrameMetrics.SetEffectTarget(3, 653, 450);
                    HostedFrameMetrics.SetRadianceTarget(1306, 900, false);
                    HostedFrameMetrics.ReadRadianceWork(16.67);
                    HostedFrameMetrics.SetRadianceQuality(scale, scale * .4f,
                        (int)Math.Round(1306 * scale), (int)Math.Round(900 * scale), false, "auto");
                    double delivered = test == "pre-fair-alternating" ? ((i & 1) == 0 ? .03344 : .01656) : gap;
                    HostedFrameMetrics.End(hz, hz, "sustained-load", true, gap, 1,
                        .004, .018, 0, 0, 0, now += delivered);
                }
                for (int i = 0; i < hz * 5; ++i) Simulate(i, .9f, 1d / hz);
                HostedFrameMetrics.Thermal = 1;
                HostedFrameMetrics.ObserveFair(false, 1d / hz);
                if (test == "pre-fair-overload")
                    for (int i = 0; i < hz * 3; i++) Simulate(i, .9f, .034);
                if (test == "pre-fair-memory")
                {
                    HostedWorldBudget.MemoryWarning();
                    HostedWorldBudget.Elapse(.02);
                }
                if (test == "pre-fair-scene") HostedFrameMetrics.SetScene(new object(), "outdoor-world");
                if (test != "pre-fair-forty" && test != "pre-fair-thirty" && test != "pre-fair-alternating")
                {
                    Check(HostedFrameMetrics.AllowRadianceCut(22), "blocked independent load or invalid sample");
                    break;
                }
                for (int i = 0; i < hz * 20; i++)
                {
                    Check(!HostedFrameMetrics.AllowRadianceCut(22), "normal load controller cut on-time frames before Fair request");
                    Check(HostedFrameMetrics.QualityDecision == "hold-paced-before-fair", "missing pre-Fair reason");
                    Check(!HostedFrameMetrics.AllowRadianceRaise(), "premature raise");
                    Simulate(i, .9f, 1d / hz);
                    HostedFrameMetrics.ObserveFair(false, 1d / hz);
                }
                Check(!HostedFrameMetrics.ObserveFair(true, .025) && HostedFrameMetrics.ThermalCutRequested &&
                    HostedFrameMetrics.AllowRadianceCut(22), "explicit thermal request blocked");
                Simulate(0, .8f, 1d / hz);
                Check(!HostedFrameMetrics.ObserveFair(true, 2) && HostedFrameMetrics.ThermalStepConfirmed &&
                    !HostedFrameMetrics.AllowRadianceCut(22), "thermal observation lost");
                Check(HostedFrameMetrics.ObserveFair(true, 24), "sustained heat no longer bounded");
                break;
            }
            case "paced-work":
            case "paced-delivery":
            case "paced-full":
            case "paced-user":
            case "paced-single":
            case "paced-recovery":
            case "paced-heat":
            case "paced-inconclusive":
            case "paced-memory":
            {
                // A small change in smoothed work at 40 Hz did not improve
                // delivery on the second town visit. Preserve the saving, but
                // don't use it to immediately pay for another resolution cut.
                bool gain = args[0] == "paced-delivery";
                bool single = args[0] == "paced-single";
                bool capped = args[0] == "paced-user";
                int hz = args[0] == "paced-full" ? 60 : 40;
                HostedFrameMetrics.Thermal = 0;
                HostedFrameMetrics.TargetHz = capped ? 40 : 60;
                HostedFrameMetrics.SetRadianceControl(true, false);
                HostedFrameMetrics.SetRadianceWorldBasis(.4f);
                HostedFrameMetrics.SetScene(new object(), "world");
                double now = 0;
                void Simulate(int n, double gap, float scale)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!single) HostedFrameMetrics.SetEffectTarget(3, 653, 450);
                        HostedFrameMetrics.SetRadianceTarget(1306, 900, false);
                        HostedFrameMetrics.ReadRadianceWork(16.67);
                        HostedFrameMetrics.SetRadianceQuality(scale, scale * .4f,
                            (int)Math.Round(1306 * scale), (int)Math.Round(900 * scale), false, "auto");
                        HostedFrameMetrics.End(hz, hz, "sustained-load", true, gap, 1,
                            .004, .020, 0, 0, 0, now += gap);
                    }
                }
                Simulate(120, gain ? .034 : .028, .8f);
                Check(HostedFrameMetrics.AllowRadianceCut(25), "initial trial blocked");
                HostedFrameMetrics.BeginRadianceProbe();
                Simulate(110, .028, .7f);
                if (args[0] == "paced-inconclusive")
                {
                    Check(HostedFrameMetrics.JudgeRadianceProbe(25, 25) < 0, "flat CPU ruled out GPU savings");
                    hz = 60;
                    Simulate(100, .020, .7f);
                    Check(!HostedFrameMetrics.AllowRadianceCut(25), "discarded existing inconclusive hold on a rate change");
                    break;
                }
                Check(HostedFrameMetrics.JudgeRadianceProbe(25, 24.4) == 1, "lost measured work benefit");
                if (single || capped || hz == 60 || gain)
                {
                    Check(HostedFrameMetrics.AllowRadianceCut(24.4), "blocked a distinct quality path");
                    break;
                }
                Check(!HostedFrameMetrics.AllowRadianceCut(24.4), "spent two steps for unchanged pacing");
                if (args[0] == "paced-memory")
                {
                    HostedWorldBudget.MemoryWarning();
                    HostedWorldBudget.Elapse(.02);
                    Check(HostedFrameMetrics.AllowRadianceCut(26), "paced hold blocked memory response");
                    break;
                }
                if (args[0] == "paced-heat")
                {
                    HostedFrameMetrics.Thermal = 1;
                    HostedFrameMetrics.ObserveFair(true, .1);
                    Check(HostedFrameMetrics.ThermalCutRequested && HostedFrameMetrics.AllowRadianceCut(26),
                        "quality hold blocked thermal request");
                    break;
                }
                if (args[0] == "paced-recovery")
                {
                    hz = 60;
                    Simulate(100, .020, .7f);
                    Check(HostedFrameMetrics.AllowRadianceCut(21), "carried a paced success hold to 60");
                    break;
                }
                Simulate(480, .028, .7f);
                Check(!HostedFrameMetrics.AllowRadianceCut(25.1), "repeated cut under unchanged load");
                Check(HostedFrameMetrics.AllowRadianceCut(31), "could not respond to a new load");
                HostedFrameMetrics.SetScene(new object(), "world");
                Simulate(100, .028, .7f);
                Check(HostedFrameMetrics.AllowRadianceCut(24.4), "carried settled cut to new map");
                break;
            }
            case "probe-hit":
            case "probe-reject":
            case "probe-pressure":
            case "probe-rotation":
            case "probe-stale":
            case "probe-dropped":
            case "probe-retry":
            case "probe-retry-double":
            case "probe-retry-memory":
            case "probe-retry-once":
            case "probe-retry-hot":
            case "probe-retry-gap":
            case "probe-retry-gap-once":
            case "probe-retry-gap-pair":
            case "probe-retry-gap-load":
            case "probe-retry-gap-boundary":
            case "probe-retry-gap-early":
            case "probe-retry-gap-hot":
            case "probe-heat":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                double now = 0;
                void Draw(double gap, double work, double extra = 0, bool depth = true, bool drew = true)
                {
                    int requested = rate;
                    now += gap;
                    if (depth) HostedFrameMetrics.SetEffectTarget(3, 653, 450);
                    HostedFrameMetrics.SetRadianceQuality(1, .9f, 1175, 810, false, "test");
                    rate = link.Observe(60, true, 0, gap, work + extra, extra, drew);
                    HostedFrameMetrics.End(requested, rate, link.Reason, drew, gap, extra > 0 ? 2 : 1,
                        .005 + extra, work - .005, 0, 0, extra, now);
                }
                for (int i = 0; i < 100 && rate == 60; ++i) Draw(.026, .0215);
                Check(rate == 40, "initial drop");
                bool stale = args[0] == "probe-stale";
                for (int i = 0; i < 2200 && rate == 40; i++)
                {
                    Draw(.025, .0154, i % 2 == 0 ? .005 : 0, !stale);
                    if (i < 400) Check(rate == 40, "premature high rate trial");
                }
                if (stale)
                {
                    Check(rate == 40, "stale depth target enabled a dual-lighting trial");
                    break;
                }
                Check(rate == 60 && link.Reason == "checking-sixty", "never tested the measured headroom");
                Check(!HostedFrameMetrics.AllowRadianceCut(25), "probe started by lowering effect quality");
                if (args[0] == "probe-heat")
                {
                    Check(link.Observe(60, true, 47, .025, .001, 0, true) == 20, "thermal protection during trial");
                    break;
                }
                if (args[0] == "probe-rotation")
                {
                    HostedFrameMetrics.WorldBudgetChanged();
                    Draw(1d / 60, .0154);
                    Check(rate == 40, "reused headroom after a render target change");
                    break;
                }
                if (args[0] == "probe-pressure")
                {
                    HostedWorldBudget.MemoryWarning();
                    Draw(1d / 60, .0154);
                    Check(rate == 40, "memory pressure left higher draw rate active");
                    break;
                }
                if (args[0] == "probe-hit")
                {
                    for (int i = 0; i < 230; i++) Draw(1d / 60, .0154);
                    Check(rate == 60 && link.Reason == "full-rate" && HostedFrameMetrics.AllowRadianceCut(25),
                        "stable trial did not release the quality hold");
                    break;
                }
                if (args[0].StartsWith("probe-retry", StringComparison.Ordinal))
                {
                    bool two = args[0] == "probe-retry-double";
                    bool memory = args[0] == "probe-retry-memory";
                    bool hot = args[0] == "probe-retry-hot" || args[0] == "probe-retry-gap-hot";
                    bool gap = args[0].StartsWith("probe-retry-gap", StringComparison.Ordinal);
                    bool pair = args[0] == "probe-retry-gap-pair";
                    bool load = args[0] == "probe-retry-gap-load";
                    bool discontinuity = args[0] == "probe-retry-gap-boundary";
                    bool early = args[0] == "probe-retry-gap-early";
                    void FailOnce()
                    {
                        int spike = early ? 8 : 120;
                        for (int i = 0; i < 160 && rate == 60; i++)
                        {
                            if (!gap) Draw(1d / 60, .0146, drew: i != 47 && (!two || i != 54));
                            else
                            {
                                // A long completed draw delays the following display
                                // callback. Charge the catch-up steps to that callback.
                                bool delayed = i == spike + 1 || pair && i == spike + 7;
                                double seconds = delayed ? (discontinuity ? .121 : .102) : 1d / 60;
                                double work = i == spike || pair && i == spike + 6 ? .101
                                    : load && i >= spike ? .020 : .0146;
                                Draw(seconds, work, delayed ? .015 : 0);
                            }
                        }
                        Check(rate == 40 && link.Reason == "resume-forty", "miss counted as a success");
                    }
                    FailOnce();
                    if (memory) HostedWorldBudget.MemoryWarning();
                    for (int i = 0; i < 5200 && rate == 40; i++)
                    {
                        HostedFrameMetrics.Thermal = hot && i < 120 ? 1 : 0;
                        Draw(.025, .0154, i % 2 == 0 ? .005 : 0);
                        if (i < 2350) Check(rate == 40, "uncertain retry too early");
                    }
                    if (memory || hot || two || pair || load || discontinuity || early)
                    {
                        Check(rate == 40, "retried despite pressure or repeated misses");
                        break;
                    }
                    Check(rate == 60 && link.Reason == "checking-sixty", "one isolated miss latched 40 for the entire map");
                    if (args[0] == "probe-retry-once" || args[0] == "probe-retry-gap-once")
                    {
                        FailOnce();
                        for (int i = 0; i < 6000; i++)
                            Draw(.025, .0154, i % 2 == 0 ? .005 : 0);
                        Check(rate == 40, "repeated a failed second chance");
                    }
                    else
                    {
                        for (int i = 0; i < 200; i++) Draw(1d / 60, .0146);
                        Check(rate == 60 && link.Reason == "full-rate", "did not require a fresh complete test");
                    }
                    break;
                }
                bool drop = args[0] == "probe-dropped";
                for (int i = 0; i < 60 && rate == 60; i++)
                    Draw(drop ? 1d / 60 : .021, .0154, drew: !drop || i != 5);
                Check(rate == 40 && link.Reason == "resume-forty", "a failed test spent quality or stayed at 60");
                for (int i = 0; i < 2200; i++) Draw(.025, .0154, i % 2 == 0 ? .005 : 0);
                Check(rate == 40, "oscillated in the same scene");
                HostedFrameMetrics.SetScene(new object(), "world");
                for (int i = 0; i < 650 && rate == 40; i++) Draw(.025, .0154, i % 2 == 0 ? .005 : 0);
                Check(rate == 60, "did not re-evaluate a new scene");
                break;
            }
            case "lighting-timeline":
            {
                HostedTimeline.Enable();
                for (int i = 0; i < 2048; ++i)
                {
                    var stamp = HostedTimeline.BeginShaderSample(24);
                    HostedTimeline.EndShaderSample(stamp,24);
                }
                HostedTimeline.EndShaderSample(HostedTimeline.BeginShaderSample(3),3);
                Check(HostedTimeline.BeginShaderSample(-1)==0 && HostedTimeline.BeginShaderSample(48)==0,"shader slot bounds");
                HostedFrameMetrics.End(60,60,"nominal",true,.016,1,.004,.01,0,0,0,1);
                HostedFrameMetrics.End(60,30,"overload",true,.5,29,.14,.02,.001,.002,.13,1.648);
                var events=HostedTimeline.Take(out var dropped);
                Check(dropped==0 && events.Length==6,"unexpected timeline entries");
                Check(Array.Exists(events, e=>e.Type==HostedTimeline.Kind.ShaderCalls && e.A==24 && e.B==2048 &&
                    e.C>10 && e.C<200),"tile sample count");
                Check(Array.Exists(events,e=>e.Type==HostedTimeline.Kind.ShaderCalls && e.A==3 && e.B==1 && e.C==1),"batch count");
                Check(Array.Exists(events,e=>e.Type==HostedTimeline.Kind.LateCallback && e.A==500000 &&
                    Math.Abs(e.B-648000)<=1 && e.C==29),"long interval discarded");
                Check(Array.Exists(events,e=>e.Type==HostedTimeline.Kind.CallbackWork && e.A==140000 && e.B==20000 && e.C==3000),"stage separation");
                Check(HostedTimeline.Take(out dropped).Length==0,"repeated samples");
                HostedTimeline.Disable();
                Check(HostedTimeline.BeginShaderSample(1)==0,"inactive recording");
                break;
            }
            case "world-burst":
            case "world-exit":
            case "world-pressure":
            {
                if(args[0]=="world-burst")CheckShortCarry();
                var drain = new HostedWarpCatchUp();
                var step = TimeSpan.FromTicks(166667);
                HostedFrameMetrics.SetScene(new object(),"outdoor-world");
                drain.Reset();
                var dt = TimeSpan.FromMilliseconds(500);
                Check(!drain.Begin(ref dt,true,step),"inactive world");
                HostedFramePacing.AllowWorldSlices = true;
                Check(!drain.Begin(ref dt,false,step) && !drain.Begin(ref dt,true,step*2),"wrong clock");
                for (int i=1; i<=7; i++)
                {
                    dt=step*i;
                    Check(!drain.Begin(ref dt,true,step),"ordinary display cadence");
                }
                dt=TimeSpan.FromMilliseconds(500);
                long accepted=dt.Ticks, done=0;
                int frames=0;
                bool pressure=args[0]=="world-pressure";
                for (;frames<200;frames++)
                {
                    bool sliced=drain.Begin(ref dt,true,step);
                    int steps=0;
                    while (dt>=step)
                    {
                        dt-=step;
                        done++;
                        steps++;
                        if (args[0]=="world-exit" && frames==1 && steps==1)
                            HostedFramePacing.AllowWorldSlices=false;
                        if (sliced && drain.Yield(ref dt,step,steps,
                            steps * System.Diagnostics.Stopwatch.Frequency*(pressure ? 25 : 6)/1000))break;
                    }
                    Check(dt<step,"fractional remainder");
                    if (frames==0)Check(sliced && steps==(pressure ? 1 : 4),"first burst remained unbounded");
                    if (frames==1 && args[0]=="world-exit")Check(steps>5,"new menu did not release remaining debt");
                    if (accepted==done*step.Ticks+dt.Ticks)break;
                    long incoming = step.Ticks * (1+frames%3);
                    accepted+=incoming;
                    dt+=TimeSpan.FromTicks(incoming);
                }
                Check(frames<160 && accepted==done*step.Ticks+dt.Ticks,"accepted simulation time changed");
                break;
            }
            case "warp-slices":
            case "warp-light":
            case "warp-reset":
            case "warp-replace":
            case "warp-overload":
            case "warp-pressure":
            case "warp-nonfixed":
            case "warp-renew":
            {
                string route = args[0];
                var drain = new HostedWarpCatchUp();
                var step = TimeSpan.FromTicks(166667);
                long one = step.Ticks;
                object farm = new object(), forest = new object();
                HostedFrameMetrics.SetScene(farm, "outdoor-world");
                drain.Reset();
                HostedFrameMetrics.SetScene(farm, "menu");
                TimeSpan duration = TimeSpan.FromMilliseconds(500);
                Check(!drain.Begin(ref duration, true, step), "menu is not a location change");
                HostedFrameMetrics.SetScene(forest, "transition");
                if (route == "warp-light")
                {
                    duration = step * 7;
                    Check(!drain.Begin(ref duration, true, step) && duration == step * 7, "ordinary catch-up changed");
                    duration = step * 12;
                    HostedFrameMetrics.SetScene(forest, "outdoor-world");
                    Check(!drain.Begin(ref duration, true, step), "armed on fade or later spike");
                    break;
                }
                if (route == "warp-nonfixed")
                {
                    Check(!drain.Begin(ref duration, false, step), "variable clock changed");
                    HostedFrameMetrics.SetScene(farm, "outdoor-world");
                    Check(!drain.Begin(ref duration, true, step * 2), "other step changed");
                    break;
                }
                Check(drain.Begin(ref duration, true, step), "new location not recognized");
                long total = duration.Ticks;
                duration -= step;
                long frequency = System.Diagnostics.Stopwatch.Frequency;
                Check(drain.Yield(ref duration, step, 1, frequency / 4) && duration.Ticks == total % one,
                    "expensive first update should yield without losing fraction");
                if (route == "warp-reset")
                {
                    drain.Reset();
                    duration = step;
                    Check(!drain.Begin(ref duration, true, step) && duration == step, "clock reset left stale debt");
                    break;
                }
                HostedFrameMetrics.SetScene(route == "warp-replace" ? farm : forest, "outdoor-world");
                int done = 1, frames = 0;
                while (++frames < 180)
                {
                    int incoming = route switch
                    {
                        "warp-pressure" => 4,
                        "warp-overload" => 29,
                        "warp-renew" when frames == 1 => 28,
                        _ => 2
                    };
                    long elapsed = one * incoming;
                    total += elapsed;
                    duration += TimeSpan.FromTicks(elapsed);
                    bool split = drain.Begin(ref duration, true, step);
                    if (!split) break;
                    int count = 0;
                    while (duration >= step)
                    {
                        done++; count++;
                        duration -= step;
                        long busy = frequency * (route is "warp-pressure" or "warp-overload" ? 30 : 7) * count / 1000;
                        if (drain.Yield(ref duration, step, count, busy)) break;
                    }
                    Check(count <= (route == "warp-overload" ? 30 : route == "warp-pressure" ? 7 : 5)
                        && duration < step, "slice exceeded its step bound");
                    if (route == "warp-replace" && frames == 1)
                        Check(count == 5, "replacement must repay debt gradually");
                }
                Check(frames < 160 && done * one + duration.Ticks == total, "debt leaked or became unbounded");
                Check(duration < 31 * step, "residual backlog after drain");
                break;
            }
            case "exit-forty":
            case "exit-declined":
            case "exit-heavy":
            case "exit-skips":
            case "exit-auto":
            case "exit-memory":
            case "exit-warm":
            case "exit-user":
            case "exit-sixty":
            case "exit-no-menu":
            case "exit-transition":
            case "exit-interrupted":
            case "exit-expired":
            case "exit-thermal":
            {
                string mode = args[0];
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                object location = new object();
                HostedFrameMetrics.SetScene(location, "menu");
                var link = new HostedFramePacing { SupportsForty = mode != "exit-sixty" };
                int rate = 60;
                double now = 0;
                void Draw(double gap, double cost, double extra, bool drew = true, int thermal = 0)
                {
                    int requested = rate;
                    now += gap;
                    HostedFrameMetrics.SetEffectTarget(3, 734, 506);
                    HostedFrameMetrics.SetRadianceQuality(1, .8f, 1174, 809, false, "test");
                    rate = link.Observe(60, true, thermal, gap, cost + extra, extra, drew);
                    HostedFrameMetrics.End(requested, rate, link.Reason, drew, gap, extra > 0 ? 2 : 1,
                        .005 + extra, cost - .005, 0, 0, extra, now);
                }
                if (mode != "exit-no-menu")
                {
                    HostedFramePacing.GameplayActive = false;
                    HostedFramePacing.ObserveMenu(true, 0);
                    HostedFramePacing.ObserveMenu(true, 300);
                    Draw(.033, .015, .004);
                    Check(rate == 30 && link.Reason == "menu-cap", "missing menu cap");
                }
                HostedFramePacing.ObserveMenu(false, 301);
                HostedFramePacing.GameplayActive = true;
                HostedFrameMetrics.SetScene(location, "outdoor-world");
                Draw(.033, .020, .008);
                Check(rate == 60, "menu cap survived exit");
                for (int i = 0; i < 90 && rate == 60; ++i) Draw(.033, .023, .008);
                Check(rate == 30, "missing sustained overload");
                if (mode == "exit-auto") HostedWorldBudget.Automatic = true;
                if (mode == "exit-memory") HostedWorldBudget.MemoryWarning();
                if (mode == "exit-warm") HostedFrameMetrics.Thermal = 1;
                if (mode == "exit-user") HostedFramePacing.UserFrameCap = 30;
                if (mode == "exit-transition") HostedFrameMetrics.SetScene(new object(), "outdoor-world");
                if (mode == "exit-expired")
                    for (int i=0; i<400; i++) Draw(1d/30, .0228, .009);
                for (int i = 0; i < 220 && rate == 30; ++i)
                {
                    Draw(1d/30, mode == "exit-heavy" ? .023 : .0209, .0082, mode != "exit-skips" || i%12 != 0);
                    if (i < 50) Check(rate == 30, "probe started before three complete windows");
                }
                if (mode != "exit-forty" && mode != "exit-declined" && mode != "exit-interrupted" && mode != "exit-thermal")
                {
                    Check(rate == 30, "unqualified trial " + mode);
                    break;
                }
                Check(rate == 40 && link.Reason == "menu-exit-forty", "missing menu recovery trial");
                if (mode == "exit-interrupted" || mode == "exit-thermal")
                {
                    if (mode == "exit-interrupted") HostedWorldBudget.MemoryWarning();
                    Draw(.025, .0209, 0, true, mode == "exit-thermal" ? 45 : 0);
                    Check(rate == (mode == "exit-thermal" ? 20 : 30), "protection failed during trial");
                    break;
                }
                if (mode == "exit-declined")
                {
                    for (int i = 0; i < 650; ++i)
                    {
                        Draw(1d/30, .0209, .0082);
                        if (i >= 19) Check(rate == 30, "declined request retried");
                    }
                    break;
                }
                for (int i=0; i<140; ++i) Draw(.026, .0209, i%2 == 0 ? 0 : .0082);
                Check(rate == 40 && link.Reason == "menu-exit-confirmed", "failed to verify actual delivery");
                break;
            }
            case "paired-lighting":
            case "paired-hot":
            case "paired-memory":
            case "paired-underwater":
            case "paired-skips":
            case "paired-no-depth":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                double now = 0;
                void Draw(double gap, double work, double extra, bool drew = true)
                {
                    int requested = rate;
                    now += gap;
                    if (args[0] != "paired-no-depth") HostedFrameMetrics.SetEffectTarget(3, 653, 450);
                    HostedFrameMetrics.SetRadianceQuality(1, .9f, 1175, 810, false, "test");
                    rate = link.Observe(60, true, 0, gap, work + extra, extra, drew);
                    HostedFrameMetrics.End(requested, rate, link.Reason, drew, gap, extra > 0 ? 2 : 1,
                        .005 + extra, work - .005, 0, 0, extra, now);
                }
                for (int i = 0; i < 60; ++i) Draw(.04, .030, .006);
                Check(rate == 30, "overload did not reach 30 Hz");
                if (args[0] == "paired-memory") { HostedWorldBudget.MemoryWarning(); HostedWorldBudget.Elapse(.1); }
                if (args[0] == "paired-hot") HostedFrameMetrics.Thermal = 1;
                for (int i = 0; i < 360 && rate == 30; ++i)
                {
                    // A third of projected halves are >25 ms. The average fits.
                    Draw(1d/30, args[0] == "paired-underwater" ? .023 : i%3 == 0 ? .0201 : .0186,
                        .0105, args[0] != "paired-skips" || i%9 != 0);
                    if (i < 88) Check(rate == 30, "paired trial started too early");
                }
                if (args[0] != "paired-lighting")
                {
                    Check(rate == 30, "invalid paired trial");
                    break;
                }
                Check(rate == 40, "low-overhead alternating pair rejected");
                for (int i=0; i<140; ++i) Draw(.025, .0188, i%2 == 0 ? 0 : .0105);
                Check(rate == 40, "timely alternating update cadence rejected");
                for (int i=0; i<90; ++i) Draw(1d/30, .019, .0105);
                Check(rate == 30, "declined paired trial not revoked");
                for (int i=0; i<680; ++i)
                {
                    Draw(1d/30, .019, .0105);
                    Check(rate == 30, "retried a declined trial without lower cost");
                }
                break;
            }
            case "near-forty":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                for (int i = 0; i < 60; i++)
                    rate = link.Observe(60, true, 0, .04, .036, .006, true);
                Check(rate == 30, "no initial overload");
                for (int i = 0; i < 120; i++)
                    Check(link.Observe(60, true, 0, 1d / 30, .0266, .005, true) == 30, "premature 40");
                for (int i = 0; i < 130 && rate == 30; i++)
                    rate = link.Observe(60, true, 0, 1d / 30, .0266, .005, true);
                Check(rate == 40, "long stable borderline case failed to recover");
                for (int i = 0; i < 100; i++)
                    rate = link.Observe(60, true, 0, 1d / 30, .0266, .005, true);
                Check(rate == 30, "declined trial not revoked");
                for (int i = 0; i < 800; i++)
                    Check(link.Observe(60, true, 0, 1d / 30, .0266, .005, true) == 30, "repeated failed borderline trial");
                break;
            }
            case "cadence":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing { SupportsForty = true };
                int rate = 60;
                void Deliver(int count, double gap, double work, double extra, bool drew = true)
                {
                    for (int i = 0; i < count; i++)
                        rate = link.Observe(60, true, 0, gap, work, extra, drew);
                }
                Deliver(60, .04, .036, .006);
                Check(rate == 30, "sustained overload should step down");
                // 19 ms for a single step and draw. 26 ms with two steps
                // exceeds 25 ms, but alternating 1/2 is 22.5 ms per frame.
                Deliver(30, 1d / 30, .026, .007);
                Check(rate == 30, "too early for a recovery trial");
                for (int i = 0; i < 75 && rate == 30; i++) Deliver(1, 1d / 30, .026, .007);
                Check(rate == 40 && link.Reason == "headroom-recovery", "two-step work stranded at 30");
                for (int i = 0; i < 480; i++)
                    Deliver(1, .025, i % 2 == 0 ? .019 : .026, i % 2 == 0 ? 0 : .007);
                Check(rate == 40, "alternating steps caused oscillation");
                Deliver(70, 1d / 30, .026, .007);
                Check(rate == 30, "display declined 40");
                Deliver(600, 1d / 30, .026, .007);
                Check(rate == 30, "repeated trial with no new headroom");
                HostedFrameMetrics.SetScene(new object(), "outdoor-world");
                for (int i = 0; i < 100 && rate == 30; i++) Deliver(1, 1d / 30, .026, .007);
                Check(rate == 40, "the previous scene vetoed recovery");
                Deliver(120, .025, .0188, .004);
                Check(rate == 40, "raised on short, marginal headroom");
                for (int i = 0; i < 180 && rate == 40; i++) Deliver(1, .025, .0188, .004);
                Check(rate == 60, "sustained single-step headroom ignored");
                Check(link.Observe(60, true, 31, .025, .001, 0, true) == 30, "serious");
                Check(link.Observe(60, true, 47, .025, .001, 0, true) == 20, "critical");
                break;
            }
            case "no-false-recovery":
            {
                HostedWorldBudget.Automatic = false;
                HostedFrameMetrics.Thermal = 0;
                var link = new HostedFramePacing();
                int rate = 60;
                for (int i = 0; i < 60; i++) rate = link.Observe(60, true, 0, .04, .036, .006, true);
                Check(rate == 30, "load floor");
                for (int i = 0; i < 500; i++)
                    Check(link.Observe(60, true, 0, 1d / 30, .026, .007, true) == 30, "unsupported 40");
                link.SupportsForty = true;
                for (int i = 0; i < 400; i++)
                    Check(link.Observe(60, true, 0, 1d / 30, .009, .002, i % 9 != 0) == 30, "skipped draws counted as headroom");
                for (int i = 0; i < 400; i++)
                    Check(link.Observe(60, true, 0, 1d / 30, .029, .005, true) == 30, "insufficient 40 Hz budget");
                break;
            }
            case "hold-effects":
            {
                HostedFrameMetrics.Thermal = 0;
                double now = 12;
                void Frame(int rate, double gap)
                {
                    now += gap;
                    HostedFrameMetrics.End(rate, rate, "sustained-load", true, gap, 2, .012, .015, 0, 0, .006, now);
                }
                for (int i = 0; i < 80; i++) Frame(30, 1d / 30);
                Check(!HostedFrameMetrics.AllowRadianceCut(21) && HostedFrameMetrics.QualityDecision == "hold-delivered-cadence",
                    "a delivered 30 Hz target spent another effect step");
                for (int i = 0; i < 80; i++) Frame(40, .025);
                Check(!HostedFrameMetrics.AllowRadianceCut(21), "delivered 40 Hz");
                for (int i = 0; i < 80; i++) Frame(40, .04);
                Check(HostedFrameMetrics.AllowRadianceCut(21), "real misses ignored");
                Frame(60, .03);
                Check(HostedFrameMetrics.AllowRadianceCut(21), "full-rate trial blocked");
                break;
            }
            case "images":
            {
                long start = System.Diagnostics.Stopwatch.Frequency;
                int limit = ImageCompletionBudget.ByteLimit;
                var budget = new ImageCompletionBudget(start);
                Check(budget.CanSpend(4*limit,start),"large calendar must progress");
                budget.Copied = 4*limit;
                Check(!budget.CanSpend(4,start),"large map split before upload");
                var lease = new ImageLease();
                lease.Begin(12,3);
                bool rejected = false;
                try { lease.Begin(12,1); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected && lease.Busy,"in-flight cannot overwrite");
                lease.Copied = true;
                lease.Advance();
                Check(lease.Busy && lease.Index == 1 && lease.Valid(12),"unconsumed slices retain reader");
                Check(!lease.Valid(13),"changed epoch rejects remaining labels");
                var image = new int[4];
                ImageLease.Slice(new[]{1,2,3,4,5,6,7,8,9},3,1,1,2,2,image);
                Check(image[0]==5 && image[1]==6 && image[2]==8 && image[3]==9,"strided pixels");
                budget = new ImageCompletionBudget(start);
                budget.Published = 12;
                Check(!budget.CanSpend(16,start+start/500),"elapsed time bound");
                Check(budget.CanSpend(limit-12,start) && !budget.CanSpend(limit-11,start),"payload bound");
                lease.Advance(); lease.Advance(); lease.Begin(13,1);
                Check(lease.Index == 0 && !lease.Copied,"reusable only after delivery");
                break;
            }
            case "transfer":
            {
                var preview = new TransferPreview();
                Check(preview.NeedsCheck(0,0,0,false), "first empty destination");
                Check(!preview.NeedsCheck(0,0,49,false), "unchanged target");
                Check(preview.NeedsCheck(0,0,50,false), "bounded preview");
                Check(preview.NeedsCheck(1,0,51,false), "moved to another slot");
                Check(preview.NeedsCheck(1,1,52,false), "inventory resized");
                Check(!preview.NeedsCheck(-1,1,53,false), "outside");
                Check(preview.NeedsCheck(1,1,54,false), "reentry");
                Check(preview.NeedsCheck(1,1,54,true), "release must observe stack changes");
                Check(!preview.NeedsCheck(-1,1,54,true), "release outside");
                break;
            }
            case "tokens":
            {
                var split = new System.Text.RegularExpressions.Regex(@"[a-z]+|.");
                var different = new System.Text.RegularExpressions.Regex(@".");
                const string text = "石头 + axe 斧头\n铜 2";
                void Verify(System.Text.RegularExpressions.Regex regex, string input)
                {
                    var expected = regex.Matches(input).GetEnumerator();
                    var actual = StarDuo.ModRuntime.MenuText.Enumerate(regex, input);
                    while (expected.MoveNext())
                        Check(actual.MoveNext() && expected.Current.ToString() == actual.Current.ToString(), "token order");
                    Check(!actual.MoveNext(), "unexpected menu text");
                }
                Verify(split, text);
                StarDuo.ModRuntime.MenuText.SetActive(true);
                Verify(split, text);
                var first = StarDuo.ModRuntime.MenuText.Enumerate(split, text);
                Check(first.MoveNext() && first.Current is string, "using cached token values");
                Verify(split, new string(text.AsSpan()));
                Verify(different, text);
                Verify(split, "");
                Verify(split, new string('木', 513));
                for (int n = 0; n < 25; n++) Verify(split, text+n);
                Check(first.MoveNext() && first.Current.ToString()=="头", "independent enumerators survive eviction");
                StarDuo.ModRuntime.MenuText.SetActive(false);
                var stock = StarDuo.ModRuntime.MenuText.Enumerate(split, text);
                Check(stock.MoveNext() && stock.Current is System.Text.RegularExpressions.Match, "menu released");
                // Repeated scans of a mine's objects, interleaved callbacks, edited text,
                // changed tokenizers and location changes. Only immutable tokens are reused.
                var cjk = new System.Text.RegularExpressions.Regex(@"\s|[a-z]+|.", System.Text.RegularExpressions.RegexOptions.ECMAScript);
                var timeout = new System.Text.RegularExpressions.Regex(@".", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
                for (int visit = 0; visit < 2; visit++)
                {
                    StarDuo.ModRuntime.MenuText.SetActive(true);
                    var pending = StarDuo.ModRuntime.MenuText.Enumerate(cjk, "矿石");
                    Check(pending.MoveNext() && pending.Current.ToString() == "矿", "first token");
                    for (int i = 0; i < 360; ++i)
                    {
                        if (i % 30 == 0) StarDuo.ModRuntime.MenuText.SetActive(true);
                        string description = (i % 2 == 0 ? "铜矿 copper。" : "石头……") + (i % 19);
                        Verify(cjk, description);
                        Verify(cjk, new string(description.AsSpan()));
                    }
                    var limited = StarDuo.ModRuntime.MenuText.Enumerate(timeout, "矿石");
                    Check(limited.MoveNext() && limited.Current is System.Text.RegularExpressions.Match, "timeout remains live");
                    StarDuo.ModRuntime.MenuText.SetActive(false);
                    Check(pending.MoveNext() && pending.Current.ToString() == "石" && !pending.MoveNext(), "pending scan remains valid");
                    var leftMine = StarDuo.ModRuntime.MenuText.Enumerate(cjk, "矿石");
                    Check(leftMine.MoveNext() && leftMine.Current is System.Text.RegularExpressions.Match, "mine released");
                }
                break;
            }
            case "wake":
            {
                var menu = new HostedFramePacing();
                HostedFramePacing.GameplayActive=false;
                HostedFrameMetrics.Thermal=0;
                HostedFramePacing.ObserveMenu(true,100);
                Check(menu.WakeMenu(60,0,200)==0, "initially at full rate");
                HostedFramePacing.ObserveMenu(true,350);
                Check(menu.WakeMenu(60,31,356)==0 && menu.WakeMenu(60,47,360)==0,"thermal limit");
                HostedFrameMetrics.Thermal=2;
                Check(menu.WakeMenu(60,0,361)==0,"serious on previous sample");
                HostedFrameMetrics.Thermal=1;
                HostedDynamicShader.WarmFrameLimit=true;
                Check(menu.WakeMenu(60,0,362)==0,"warm guard");
                HostedDynamicShader.WarmFrameLimit=false;
                HostedFramePacing.UserFrameCap=30;
                Check(menu.WakeMenu(60,0,363)==0,"user limit");
                HostedFramePacing.UserFrameCap=40;
                Check(menu.WakeMenu(60,0,364)==0,"unsupported 40");
                menu.SupportsForty=true;
                Check(menu.WakeMenu(60,0,365)==40 && !HostedFramePacing.MenuCapActive,"wake at 40");
                Check(menu.WakeMenu(60,0,366)==0,"one wake");
                HostedFramePacing.ObserveMenu(true,1365);
                HostedFramePacing.UserFrameCap=60;
                Check(menu.WakeMenu(60,0,1370)==60,"wake at 60");
                HostedFramePacing.ObserveMenu(false,1400);
                Check(menu.WakeMenu(60,0,1600)==0,"closed");
                break;
            }
            case "idle":
            {
                var menu = new HostedFramePacing();
                HostedFramePacing.GameplayActive=false;
                int Rate(long now, bool quiet=true, bool activity=false, int heat=0)
                {
                    HostedFramePacing.ObserveMenu(true,now,activity,quiet);
                    return menu.Observe(60,true,heat,1d/60,.005,0,true);
                }
                Check(Rate(0)==60 && Rate(9999)==30 && Rate(10000)==20,"long idle");
                Check(menu.Reason=="menu-cap" && menu.WakeMenu(60,0,10001)==60,"wake from deep idle");
                Check(Rate(11001)==30 && Rate(21001)==20,"restart idle delay");
                Check(Rate(21002,false)==30 && Rate(40100,false)==30,"child, key or new page");
                Check(Rate(40101)==30 && Rate(50200)==20 && Rate(50201,true,true)==60,"input ends idle");
                HostedFramePacing.UserFrameCap=30;
                Check(Rate(52000)==30 && Rate(62000)==20 && menu.WakeMenu(60,0,62001)==30,"user ceiling");
                Check(Rate(63000,true,false,47)==20 && menu.WakeMenu(60,47,63500)==0,"critical");
                HostedFramePacing.ReduceMenuRate=false;
                HostedFramePacing.UserFrameCap=60;
                Check(Rate(75100)==60 && Rate(90000)==60,"disabled");
                break;
            }
            case "menu":
            {
                var menu = new HostedFramePacing();
                HostedFramePacing.GameplayActive=false;
                int Rate(long now, bool pointer=false, int heat=0)
                {
                    HostedFramePacing.ObserveMenu(true,now,pointer);
                    return menu.Observe(60,true,heat,1d/60,.006,0,true);
                }
                Check(Rate(100)==60 && Rate(350)==30,"static menu");
                Check(Rate(400,true)==60 && menu.Reason=="menu-input","wake immediately");
                Check(Rate(1320,true)==60 && Rate(2319)==60 && Rate(2320)==30,"one second from last input");
                Check(Rate(2350,true,31)==30 && Rate(2400,true,47)==20,"serious and critical");
                HostedDynamicShader.WarmFrameLimit=true;
                Check(Rate(2500,true)==30,"warm menu cannot bypass thermal limit");
                HostedDynamicShader.WarmFrameLimit=false;
                HostedFramePacing.UserFrameCap=40;
                Check(Rate(2600,true)==30,"40 fallback");
                menu.SupportsForty=true;
                Check(Rate(2700,true)==40 && Rate(3700)==30,"40 on compatible display");
                HostedFramePacing.UserFrameCap=30;
                Check(Rate(3800,true)==30,"user cap");
                HostedFramePacing.UserFrameCap=60;
                HostedFramePacing.ObserveMenu(false,3900);
                Check(Rate(3950)==60 && Rate(4200)==30,"do not carry old activity to another menu");
                HostedFramePacing.ReduceMenuRate=false;
                Check(Rate(4300)==60 && Rate(6000)==60,"menu reduction disabled");
                break;
            }
            case "caps":
            {
                var limited = new HostedFramePacing();
                HostedFramePacing.UserFrameCap = 40;
                int Observe(int interval=0) => limited.Observe(60,true,interval,1d/40,.006,0,true);
                Check(Observe() == 30 && limited.Reason == "user-cap","40 on a 60 Hz panel");
                limited.SupportsForty = true;
                Check(Observe() == 40 && HostedFrameMetrics.TargetHz == 40,"120 Hz panel");
                HostedFramePacing.ObserveMenu(true,1000);
                HostedFramePacing.ObserveMenu(true,1249);
                Check(Observe() == 40,"menu debounce");
                HostedFramePacing.ObserveMenu(true,1250);
                Check(Observe() == 30 && limited.Reason == "menu-cap","menu draw cap");
                HostedFramePacing.ObserveMenu(false,1251);
                Check(Observe() == 40,"exit menu must restore immediately");
                Check(Observe(45)==20 && Observe(30)==30,"thermal supersedes user preference");
                HostedDynamicShader.WarmFrameLimit=true;
                Check(Observe()==30,"fair under cap");
                HostedFramePacing.UserFrameCap=30;
                HostedFrameMetrics.Thermal=0;
                for(int i=0;i<180;i++)
                {
                    Observe();
                    HostedFrameMetrics.End(30,30,limited.Reason,true,1d/30,2,.003,.004,0,0,0,1+i/30d);
                }
                Check(!HostedFrameMetrics.AllowRadianceRaise(),"quality was raised during nominal cooldown");
                HostedFramePacing.UserFrameCap=40;
                HostedDynamicShader.WarmFrameLimit=false;
                HostedFrameMetrics.Thermal=0;
                for(int i=0;i<300;i++)
                {
                    int next=Observe();
                    HostedFrameMetrics.End(40,next,limited.Reason,true,.025,i%2+1,.003,.004,0,0,0,10+i*.025);
                }
                Check(HostedFrameMetrics.AllowRadianceRaise(),"quality never restored at healthy capped cadence");
                break;
            }
            case "foreground":
            {
                var clock=new ForegroundWindow(0,true);
                clock.Changed(900,false);clock.Changed(1100,true);
                Check(Math.Abs(clock.Take(2000)-.9)<.00001,"suspended link lost inactive time");
                Check(clock.Take(2400)==1,"window failed to reset");
                clock.Changed(2500,false);
                Check(Math.Abs(clock.Take(2600)-.5)<.00001 && clock.Take(2700)==0,"continued inactive");
                break;
            }
            case "interaction":
            {
                HostedTimeline.Enable();
                HostedCompanionMetrics.Reset();
                HostedCompanionMetrics.Mark(HostedCompanionMetrics.Interaction.Tool);
                for(int i=0;i<9;i++) HostedCompanionMetrics.Delivered(25,40);
                Check(HostedCompanionMetrics.TakeEvents()[0].Count==0,"incomplete horizon published");
                HostedCompanionMetrics.Delivered(50,40);
                var e=HostedCompanionMetrics.TakeEvents()[0];
                Check(e.Count==1 && e.LongestMs==50 && e.Missed==1,"ten-draw event across windows");
                HostedCompanionMetrics.RecordUpload(typeof(Program).Assembly,128);
                HostedCompanionMetrics.Sync(100);
                var u=HostedCompanionMetrics.TakeIO(out var reads,out var us);
                Check(reads==1 && us==100 && u[typeof(Program).Assembly.GetName().Name!].Bytes==128,"IO counters");
                Check(HostedCompanionMetrics.TakeIO(out reads,out us).Count==0 && reads==0,"window reset");
                break;
            }
            case "stable":
                CheckZoomAllocation();
                foreach (var (name, tier, shortEdge) in new[] { ("720",0,720), ("900",1,900), ("1080",2,1080) })
                {
                    Check(HostedWorldBudget.Configure(name)==tier && !HostedWorldBudget.Automatic,"fixed selection");
                    Check(HostedWorldBudget.Fit(2400,1800,tier)==new Point(shortEdge*4/3,shortEdge),"4:3 budget");
                    Check(HostedWorldBudget.Fit(1800,2400,tier)==new Point(shortEdge,shortEdge*4/3),"portrait");
                    Check(HostedWorldBudget.Fit(2560,1080,tier).X<=shortEdge*16/9,"phone long edge");
                    Check(!HostedWorldBudget.Request(false),"changed fixed budget");
                }
                Check(HostedWorldBudget.Configure("original")==-3 && HostedWorldBudget.Fit(800,600,-3)==new Point(800,600),"native");
                foreach (var name in new[] { "auto","unrecognized",null })
                    Check(HostedWorldBudget.Configure(name)==-1 && HostedWorldBudget.Automatic && !HostedWorldBudget.FullHdMinimum,"adaptive selection");
                HostedWorldBudget.SetGeometry(3227,2224,1567,1080);
                Point same=HostedWorldBudget.Fit(3227,2224,2);
                Check(WorldTargetPlan.CanCarryTarget(3227,2224,1567,1080,same,false),"unchanged menu resize");
                Check(!WorldTargetPlan.CanCarryTarget(2224,3227,1567,1080,same,false),"rotation");
                Check(!WorldTargetPlan.CanCarryTarget(3227,2224,3227,2224,same,false),"unconfirmed buffer");
                Check(!WorldTargetPlan.CanCarryTarget(3227,2224,1567,1080,HostedWorldBudget.Fit(3227,2224,1),false),"tier change");
                PublishGeometry(2400,1800);
                foreach (int tier in new[]{1,0})
                {
                    Check(HostedWorldBudget.Request(false) && HostedWorldBudget.Tier==tier && HostedWorldBudget.Pending,"single step");
                    Check(!WorldTargetPlan.CanFitZoom(new(2400,1800),new(2400,1800),new(2400,1800),
                        new(HostedWorldBudget.PixelWidth,HostedWorldBudget.PixelHeight),3200,2400,.75f,
                        HostedWorldBudget.Fit(3200,2400,tier)), "zoom cannot confirm pending quality");
                    Check(!WorldTargetPlan.CanCarryTarget(2400,1800,HostedWorldBudget.PixelWidth,HostedWorldBudget.PixelHeight,
                        new Point(HostedWorldBudget.PixelWidth,HostedWorldBudget.PixelHeight),HostedWorldBudget.Holding),"pending tier retained");
                    PublishGeometry(2400,1800);
                    Check(!HostedWorldBudget.Pending && HostedWorldBudget.Holding && !HostedWorldBudget.Request(true),"confirmed hold");
                    HostedWorldBudget.Elapse(2); HostedWorldBudget.Elapse(2);
                }
                Check(!HostedWorldBudget.Request(false) && !HostedWorldBudget.Request(true),"floor or cooldown");
                break;
            case "tablet":
                Check(HostedWorldBudget.Configure("hd")==2 && !HostedWorldBudget.Automatic && HostedWorldBudget.FullHdMinimum,"HD selection");
                foreach (int tier in new[] { 0, 1, 2 })
                {
                    Check(HostedWorldBudget.Fit(3227,2224,tier)==new Point(1567,1080),"landscape floor");
                    Check(HostedWorldBudget.Fit(1120,840,tier)==new Point(1440,1080),"zoomed logical camera");
                    Check(HostedWorldBudget.Fit(840,1120,tier)==new Point(1080,1440),"portrait floor");
                    Check(HostedWorldBudget.Fit(2560,1080,tier)==new Point(2560,1080),"wide window cropped");
                }
                Check(HostedWorldBudget.Fit(2400,1800,-3)==new Point(2400,1800),"original reduced");
                Check(HostedWorldBudget.Fit(840,1120,-3)==new Point(1080,1440),"original below floor");
                Check(!HostedWorldBudget.Request(false),"load lowered tablet world resolution");
                HostedWorldBudget.MemoryWarning();HostedWorldBudget.Elapse(.1);
                Check(HostedWorldBudget.MemoryHold && !HostedWorldBudget.Request(false),"memory lowered world resolution");
                Check(HostedFrameMetrics.ObserveFair(true,.1) && !HostedWorldBudget.Pending,"thermal trial below floor");
                break;
            case "world":
                Check(!HostedFrameMetrics.ObserveFair(true,.02) && HostedFrameMetrics.ThermalActuator=="world","missing world trial");
                Check(!HostedFrameMetrics.ThermalStepConfirmed && !HostedFrameMetrics.ThermalCutRequested,"requested-only pixels");
                PublishGeometry();
                Check(HostedFrameMetrics.ThermalStepConfirmed && !HostedFrameMetrics.ObserveFair(true,5),"actual RT unacknowledged");
                Check(!HostedFrameMetrics.AllowRadianceCut(100),"two simultaneous controls");
                Check(HostedFrameMetrics.ObserveFair(true,21),"persistent heat escaped fallback");
                break;
            case "rotation":
                HostedFrameMetrics.ObserveFair(true,.02);
                PublishGeometry(1350,2400);
                Check(!HostedFrameMetrics.ThermalStepConfirmed && HostedFrameMetrics.ObserveFair(true,.01),"different viewport acknowledged");
                break;
            case "timeout":
                HostedFrameMetrics.ObserveFair(true,.02);
                HostedWorldBudget.Elapse(2);
                Check(HostedWorldBudget.Tier==2 && HostedFrameMetrics.ObserveFair(true,.02),"no RT application or timeout");
                break;
            case "settling":
                Check(HostedWorldBudget.Request(false),"initial load step");
                Check(!HostedFrameMetrics.ObserveFair(true,.02),"pre-existing resize forced cadence down");
                PublishGeometry();
                Check(!HostedFrameMetrics.ThermalStepConfirmed,"credited an unrelated resize");
                for (int i=0;i<5;i++) { HostedWorldBudget.Elapse(1); HostedFrameMetrics.ObserveFair(true,1); }
                Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier==0,"no thermal step after settling");
                PublishGeometry();
                Check(HostedFrameMetrics.ThermalStepConfirmed,"own resized target not recognised");
                break;
            case "fixed":
                Check(HostedFrameMetrics.ObserveFair(true,.02) && !HostedWorldBudget.Pending,"fixed tier changed");
                break;
            case "radiance":
                HostedFrameMetrics.ReadRadianceWork(12);
                HostedFrameMetrics.SetRadianceControl(true,false);
                HostedFrameMetrics.SetRadianceQuality(.6f,.6f,960,540,false,"automatic");
                HostedFrameMetrics.SetRadianceTarget(1600,900,false);
                Check(!HostedFrameMetrics.ObserveFair(true,.02) && HostedFrameMetrics.ThermalCutRequested,"available effect not selected");
                HostedFrameMetrics.SetRadianceQuality(.5f,.5f,800,450,false,"automatic");
                Check(!HostedFrameMetrics.ObserveFair(true,2) && HostedFrameMetrics.ThermalStepConfirmed,"effective last rung lost");
                HostedFrameMetrics.Thermal=0;
                Check(!HostedFrameMetrics.ObserveFair(true,2) && !HostedFrameMetrics.AllowRadianceRaise(),"raised during cooling latch");
                HostedFrameMetrics.SevereHeat(true);
                Check(HostedFrameMetrics.ThermalDecision=="thermal-critical" && HostedFrameMetrics.ObserveFair(true,.02),"critical protection lost");
                break;
            case "memory":
                HostedWorldBudget.MemoryWarning();
                HostedWorldBudget.Elapse(.01);
                Check(HostedWorldBudget.MemoryHold && HostedWorldBudget.Request(false),"pressure blocked a lower tier");
                PublishGeometry();
                for (int i=0;i<40;i++) HostedWorldBudget.Elapse(1);
                Check(!HostedWorldBudget.Request(true),"premature memory recovery");
                for (int i=0;i<21;i++) HostedWorldBudget.Elapse(1);
                Check(HostedWorldBudget.Request(true),"memory hold never released");
                break;
            case "recovery":
                Check(HostedWorldBudget.Request(false),"initial lower tier");PublishGeometry();
                HostedFrameMetrics.Thermal=0;
                var pacing=new HostedFramePacing();double time=10;
                void Tick(double gap,bool drew)
                {
                    time+=gap;
                    int next=pacing.Observe(60,true,0,gap,.006,0,drew);
                    HostedFrameMetrics.End(60,next,pacing.Reason,drew,gap,1,.003,.003,0,0,0,time);
                }
                for (int i=0;i<2100;i++) Tick(1d/60,true);
                Check(HostedWorldBudget.Tier==1,"short headroom raised world target");
                Tick(.15,true);
                for (int i=0;i<2100;i++) Tick(1d/60,true);
                Check(HostedWorldBudget.Tier==1,"long gap ignored when restoring pixels");
                for (int i=0;i<900 && !HostedWorldBudget.Pending;i++) Tick(1d/60,true);
                Check(HostedWorldBudget.Pending && HostedWorldBudget.Tier==2,"sustained headroom never raises tier");
                break;
            default: throw new ArgumentException(args[0]);
        }
        Console.WriteLine("PASS "+args[0]);
    }
}
namespace Microsoft.Xna.Framework
{
    public readonly record struct Point(int X,int Y);
}
namespace Microsoft.Xna.Framework.Graphics
{
    public static class HostedDynamicShader { public static bool WarmFrameLimit { get; set; } }
}
