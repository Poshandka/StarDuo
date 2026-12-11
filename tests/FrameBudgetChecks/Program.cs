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
        if (args.Length != 1) throw new ArgumentException("Choose world, rotation, timeout, fixed, settling, radiance, recovery or memory.");
        HostedFrameMetrics.Reset();
        HostedFramePacing.GameplayActive = true;
        HostedFrameMetrics.Thermal = 1;
        HostedWorldBudget.Automatic = args[0] != "fixed";
        PublishGeometry();
        switch (args[0])
        {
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
            case "tablet":
                HostedWorldBudget.FullHdMinimum = true;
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
