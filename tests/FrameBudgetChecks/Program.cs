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
                PublishGeometry(2400,1800);
                foreach (int tier in new[]{1,0})
                {
                    Check(HostedWorldBudget.Request(false) && HostedWorldBudget.Tier==tier && HostedWorldBudget.Pending,"single step");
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
