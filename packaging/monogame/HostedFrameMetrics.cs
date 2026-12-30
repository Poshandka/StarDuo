using System;

namespace Microsoft.Xna.Framework
{
    // All publishers and readers run on the game thread. The recorder copies these
    // completed callback measurements before handing a window to its writer.
    public static class HostedFrameMetrics
    {
        public static Action Completed { get; set; }
        public static long Sequence { get; private set; }
        public static int RequestedHz { get; private set; }
        public static int NextHz { get; private set; }
        public static string Reason { get; private set; } = "startup";
        public static double CallbackMs { get; private set; }
        public static double UpdateMs { get; private set; }
        public static int Updates { get; private set; }
        public static double DrawMs { get; private set; }
        public static double DispatchMs { get; private set; }
        public static double PresentMs { get; private set; }
        public static bool Drew { get; private set; }
        public static int Thermal { get; set; } = -1;
        public static double ActiveWorkMs { get; private set; }
        public static double RadianceBudgetMs { get; private set; }
        public static float RadianceControllerScale { get; private set; }
        public static float RadianceActualScale { get; private set; }
        public static int RadianceWidth { get; private set; }
        public static int RadianceHeight { get; private set; }
        public static bool RadianceSoftLowered { get; private set; }
        public static string RadianceWhy { get; private set; } = "not-observed";
        public static bool WantsQualityTrial { get; internal set; }
        public static bool MissedDeadlineTrial() => ThermalCutRequested || WantsQualityTrial;
        public static string ProbeEvidence { get; private set; } = "none";
        private static long qualityFrame = -10, steeringFrame = -10, depthFrame = -10;
        private static int cadenceEpoch, probeEpoch = -1, heldScene = -1;
        private static int heldCadence = -1;
        private static bool probeAtForty;
        private static double activeSeconds, retryAfter, heldWork;
        public static bool RadianceVisible => Sequence - qualityFrame <= 1;
        internal static bool DualLightingVisible => RadianceVisible && Sequence - depthFrame <= 1 &&
            effectTargets[3].Y > 0 && effectTargets[5].Y > 0;
        internal static bool RadianceSteering => Sequence - steeringFrame <= 1;
        private static bool PacedDual => TargetHz == 60 && RequestedHz == 40 && NextHz == 40 &&
            Thermal == 0 && !warmHold && !Graphics.HostedWorldBudget.MemoryHold && DualLightingVisible;
        // An inconclusive probe keeps its existing scene-wide hold. A measured
        // work saving without a delivery gain is scoped to this 40 Hz cadence.
        private static bool HoldingProbe => heldScene == sceneEpoch &&
            (heldCadence < 0 || heldCadence == cadenceEpoch && PacedDual);

        // The supported SMAPI Mod binds these delegates once. Its original controller
        // still owns both the render scale and its optional low-resolution soft effects.
        public static double ReadRadianceWork(double budget)
        {
            steeringFrame = Sequence;
            QualityDecision = Thermal != 0 || warmHold ? "hold-temperature" :
                HoldingProbe && activeSeconds < retryAfter ? "hold-probe" :
                Math.Min(RequestedHz,NextHz) < TargetHz ? "recover-rate-first" : "observing";
            RadianceBudgetMs = budget;
            return ActiveWorkMs;
        }

        public static void SetRadianceQuality(float controller, float actual, int width, int height, bool soft, string why)
        {
            qualityFrame = Sequence;
            RadianceControllerScale = controller;
            RadianceActualScale = actual;
            SetEffectTarget(5,width,height);
            RadianceWidth = width;
            RadianceHeight = height;
            RadianceSoftLowered = soft;
            RadianceWhy = why;
        }

        public static bool SoftEffective { get; private set; }
        public static string ThermalDecision { get; private set; } = "nominal";
        public static string QualityDecision { get; private set; } = "observing";
        public static bool ThermalCutRequested { get; private set; }
        public static string ScenePhase { get; private set; } = "loading";
        private static bool scaleSteers, softSteers, warmHold;
        private static int sceneEpoch, probeScene, probeHeat;
        internal static int SceneEpoch => sceneEpoch;
        internal static int LocationEpoch { get; private set; }
        private static object scene;
        private static double deliveryMs, missedFraction, stableFullSeconds, comparedSeconds, missedPeriods;
        private static double probeSeconds, priorDelivery, priorMissed;
        private static double lastCompletedAt, traceCompletedAt;
        // Completion-to-completion wall time. A callback without a game frame has no sample.
        public static double DeliveredIntervalMs { get; private set; }
        public static int TargetHz { get; internal set; } = 60;
        public static double StableFullSeconds => stableFullSeconds;
        private static void ResetDelivery()
        {
            lastCompletedAt = DeliveredIntervalMs = 0;
            deliveryMs = missedFraction = comparedSeconds = stableFullSeconds = missedPeriods = 0;
        }
        private static float probeActual, probeController, thermalStartScale;
        public static bool ThermalStepConfirmed { get; private set; }
        private static bool probeSoft, thermalStartSoft, priorWindowValid;
        private static int probeViewWidth, probeViewHeight, viewWidth, viewHeight;
        private static int thermalViewWidth, thermalViewHeight;
        private static double thermalAge, actuatorAge;
        private static long worldRequest, previousPixels;
        private static int worldViewWidth, worldViewHeight, thermalTier;
        private enum Actuator { None, Radiance, World }
        private static Actuator actuator;
        public static string ThermalActuator => actuator == Actuator.Radiance ? "radiance" : actuator == Actuator.World ? "world" : "none";
        internal static bool FairTrialPending => warmTrial == WarmTrial.AwaitWorld || warmTrial == WarmTrial.Request || warmTrial == WarmTrial.Observe;
        private enum WarmTrial { Idle, AwaitWorld, Request, Observe, Fallback }
        private static WarmTrial warmTrial;
        private static readonly Point[] effectTargets = new Point[6];
        public static Point EffectTarget(int kind) => effectTargets[kind];
        public static void SetEffectTarget(int kind,int width,int height)
        {
            // A cached size survives location changes and disabled effects.
            // The verified depth pass calls this even when it reuses its RT.
            if (kind == 3) depthFrame = Sequence;
            if (kind < 3 || kind > 5 || effectTargets[kind].X == width && effectTargets[kind].Y == height) return;
            effectTargets[kind] = new Point(width,height);
            HostedTimeline.Add(HostedTimeline.Kind.WorldTargets,width,height,kind);
        }

        public static void WorldBudgetChanged()
        {
            sceneEpoch++;
            priorWindowValid = false;
            probeEpoch = -1;
            heldScene = -1;
            if (FairTrialPending && warmTrial != WarmTrial.AwaitWorld)
            {
                // A change of zoom/orientation invalidates this experiment. Only the
                // requested lower target at the same logical viewport can acknowledge it.
                if (actuator == Actuator.World && worldRequest == Graphics.HostedWorldBudget.RequestId && worldRequest == Graphics.HostedWorldBudget.AppliedId &&
                    worldViewWidth == Graphics.HostedWorldBudget.LogicalWidth && worldViewHeight == Graphics.HostedWorldBudget.LogicalHeight &&
                    Graphics.HostedWorldBudget.Fit(worldViewWidth,worldViewHeight,thermalTier) ==
                        new Point(Graphics.HostedWorldBudget.PixelWidth,Graphics.HostedWorldBudget.PixelHeight) &&
                    (long)Graphics.HostedWorldBudget.PixelWidth * Graphics.HostedWorldBudget.PixelHeight < previousPixels)
                {
                    ThermalStepConfirmed = true;
                    warmTrial = WarmTrial.Observe;
                }
                else
                {
                    ThermalStepConfirmed = false;
                    FairFallback("fair-world-target-changed");
                }
            }
            ResetDelivery();
            ProbeEvidence = "inconclusive-world-target-changed";
        }

        public static void SetScene(object location, string phase)
        {
            if (!ReferenceEquals(scene, location) || ScenePhase != phase)
            {
                if (scene != null && location != null && !ReferenceEquals(scene, location))
                    LocationEpoch++;
                scene = location;
                ScenePhase = phase;
                sceneEpoch++;
                ResetDelivery();
            }
        }

        public static void SetRadianceControl(bool automaticScale, bool automaticSoft)
        {
            scaleSteers = automaticScale;
            softSteers = automaticSoft;
        }
        public static void SetRadianceTarget(int width, int height, bool soft)
        {
            viewWidth = width;
            viewHeight = height;
            SoftEffective = soft;
        }
        public static float RadianceWorldBasis { get; private set; } = 1;
        public static void SetRadianceWorldBasis(float value) => RadianceWorldBasis = value>0 && value<=1 ? value : 1;
        public static bool CanReduceQuality => RadianceSteering && RadianceVisible &&
            ((scaleSteers && Math.Max(.5f, RadianceControllerScale - .1f)*RadianceWorldBasis + .005f < RadianceActualScale) || (softSteers && !SoftEffective));

        internal static void SevereHeat(bool critical)
        {
            warmHold = true;
            ThermalStepConfirmed = false;
            actuator = Actuator.None;
            warmTrial = WarmTrial.Fallback;
            ThermalCutRequested = false;
            stableFullSeconds = 0;
            ThermalDecision = critical ? "thermal-critical" : "thermal-serious";
        }

        // Returns whether the existing Fair cadence ceiling must be applied. The
        // independent request is acknowledged only by an actual lower effect size
        // at a fixed viewport, or by the effective soft path switching.
        internal static void HoldHeatAtCap(bool warm)
        {
            if (!warm) { ObserveFair(false,0); return; }
            // During the nominal cooldown the physical sensor can already read zero.
            // Retain the quality hold without initiating a world-budget trial under a user cap.
            warmHold = true;
            ThermalCutRequested = false;
            ThermalDecision = "thermal-hold-at-cap";
        }

        internal static bool ObserveFair(bool warm, double elapsed)
        {
            warmHold = warm;
            ThermalCutRequested = false;
            if (!warm)
            {
                warmTrial = WarmTrial.Idle;
                actuator = Actuator.None;
                ThermalStepConfirmed = false;
                thermalAge = actuatorAge = 0;
                ThermalDecision = Thermal > 0 ? "thermal-not-yet-sustained" : "nominal";
                return false;
            }
            if (warmTrial == WarmTrial.Fallback) return true;
            if (Thermal == 0)
            {
                ThermalDecision = "cooling-hold-cadence";
                return false;
            }
            thermalAge += Math.Max(0, elapsed);
            actuatorAge += Math.Max(0, elapsed);
            if (thermalAge >= 25) return FairFallback("fair-window-expired");
            if (warmTrial == WarmTrial.Idle)
            {
                if (Graphics.HostedWorldBudget.Holding || !CanReduceQuality) return TryThermalWorld("fair-no-effective-quality-step");
                actuator = Actuator.Radiance;
                actuatorAge = 0;
                thermalStartScale = RadianceActualScale;
                thermalStartSoft = SoftEffective;
                thermalViewWidth = viewWidth;
                thermalViewHeight = viewHeight;
                warmTrial = WarmTrial.Request;
            }
            if (actuator == Actuator.World)
            {
                if (warmTrial == WarmTrial.AwaitWorld) return TryThermalWorld("fair-world-not-available");
                if (warmTrial == WarmTrial.Request && (!Graphics.HostedWorldBudget.Pending || actuatorAge >= 7.5))
                    return FairFallback("fair-world-step-not-applied");
                ThermalDecision = ThermalStepConfirmed ? "fair-world-applied-observe" : "fair-request-world-step";
                return false;
            }
            if (!RadianceSteering || !RadianceVisible || !(scaleSteers || softSteers))
                return TryThermalWorld("fair-controller-unavailable");
            bool effective = viewWidth == thermalViewWidth && viewHeight == thermalViewHeight &&
                (RadianceActualScale < thermalStartScale - .015f || (!thermalStartSoft && SoftEffective));
            if (warmTrial == WarmTrial.Observe && !effective)
                return TryThermalWorld("fair-step-no-longer-effective");
            if (effective)
            {
                warmTrial = WarmTrial.Observe;
                ThermalStepConfirmed = true;
            }
            else if (!CanReduceQuality || actuatorAge >= 7.5)
                return TryThermalWorld("fair-radiance-step-unavailable");
            ThermalCutRequested = warmTrial == WarmTrial.Request;
            ThermalDecision = ThermalCutRequested ? "fair-request-quality-step" : "fair-applied-observe";
            return false;
        }

        private static bool TryThermalWorld(string unavailableReason)
        {
            ThermalStepConfirmed = false;
            if (Graphics.HostedWorldBudget.Holding)
            {
                if (warmTrial != WarmTrial.AwaitWorld) actuatorAge = 0;
                if (actuatorAge >= 7.5) return FairFallback("fair-prior-world-step-timeout");
                actuator = Actuator.World;
                warmTrial = WarmTrial.AwaitWorld;
                ThermalDecision = "fair-wait-prior-world-step";
                return false;
            }
            if (!Graphics.HostedWorldBudget.Request(false)) return FairFallback(unavailableReason);
            actuator = Actuator.World;
            worldRequest = Graphics.HostedWorldBudget.RequestId;
            thermalTier = Graphics.HostedWorldBudget.Tier;
            worldViewWidth = Graphics.HostedWorldBudget.LogicalWidth;
            worldViewHeight = Graphics.HostedWorldBudget.LogicalHeight;
            previousPixels = (long)Graphics.HostedWorldBudget.PixelWidth * Graphics.HostedWorldBudget.PixelHeight;
            actuatorAge = 0;
            warmTrial = WarmTrial.Request;
            ThermalDecision = "fair-request-world-step";
            return false;
        }
        private static bool FairFallback(string reason)
        {
            ThermalCutRequested = false;
            warmTrial = WarmTrial.Fallback;
            ThermalDecision = reason;
            return true;
        }

        public static bool AllowRadianceRaise()
        {
            if (Thermal != 0 || warmHold) QualityDecision = "hold-temperature";
            else if (HoldingProbe && activeSeconds < retryAfter) QualityDecision = "hold-probe";
            else if (Graphics.HostedWorldBudget.DeferEffectRaise && (TargetHz >= 60 || Graphics.HostedWorldBudget.Holding || Graphics.HostedWorldBudget.MemoryHold)) QualityDecision = "recover-world-budget-first";
            else if (RequestedHz != TargetHz || NextHz != TargetHz || stableFullSeconds < 4) QualityDecision = "recover-rate-first";
            else { QualityDecision = "allow-one-quality-step"; return true; }
            return false;
        }

        public static bool AllowRadianceCut(double work)
        {
            if (ThermalCutRequested) { QualityDecision = "thermal-step"; return true; }
            if (Graphics.HostedWorldBudget.Holding || actuator == Actuator.World && FairTrialPending) { QualityDecision = "observe-world-budget"; return false; }
            if (warmTrial == WarmTrial.Observe || warmTrial == WarmTrial.Fallback)
            { QualityDecision = "hold-after-thermal-decision"; return false; }
            if (Reason == HostedFramePacing.CheckingSixty && Thermal == 0 && !warmHold && !Graphics.HostedWorldBudget.MemoryHold)
            { QualityDecision = "observe-rate-trial"; return false; }
            // Radiance targets 16.7 ms even after the host deliberately
            // requested 30/40 Hz. Give the new cadence time to settle, then
            // only spend another quality step if delivery actually falls short.
            // During the host's initial Fair observation, a steady 40/30 Hz
            // dual-lighting scene still meets its deadline. Don't spend load
            // steps against 16.7 ms before the explicit thermal request above.
            bool awaitingFair = Thermal == 1 && warmTrial == WarmTrial.Idle && TargetHz == 60 &&
                RequestedHz == NextHz && comparedSeconds >= 1.5 && HostedFramePacing.GameplayActive && DualLightingVisible;
            if ((NextHz == 30 || NextHz == 40) && (Thermal == 0 || awaitingFair) && !warmHold && !Graphics.HostedWorldBudget.MemoryHold &&
                (RequestedHz != NextHz || comparedSeconds < 1.5 || missedPeriods < 2 ||
                 deliveryMs <= 1080d / NextHz && missedFraction < .10))
            { QualityDecision = awaitingFair ? "hold-paced-before-fair" : "hold-delivered-cadence"; return false; }
            if (HoldingProbe && (activeSeconds < retryAfter || RequestedHz <= 0 ||
                work <= Math.Max(heldWork * 1.15, 1050d / RequestedHz)))
            { QualityDecision = "hold-probe"; return false; }
            QualityDecision = "load-step";
            return true;
        }

        public static void BeginRadianceProbe()
        {
            priorWindowValid = comparedSeconds >= 1 && RequestedHz > 0 && RadianceVisible;
            probeEpoch = cadenceEpoch;
            probeAtForty = PacedDual;
            probeScene = sceneEpoch;
            probeHeat = Thermal;
            probeSeconds = activeSeconds;
            priorDelivery = deliveryMs;
            priorMissed = missedFraction;
            probeActual = RadianceActualScale;
            probeController = RadianceControllerScale;
            probeSoft = SoftEffective;
            probeViewWidth = viewWidth;
            probeViewHeight = viewHeight;
            ProbeEvidence = "measuring-applied-step";
        }

        private static void HoldProbe(double before, double after, int cadence)
        {
            heldScene = sceneEpoch;
            heldCadence = cadence;
            heldWork = Math.Max(before, after);
            retryAfter = activeSeconds + 12;
        }

        // -1 = insufficient evidence, 0 = a requested step changed no effective
        // setting, 1 = observed benefit. Flat CPU or capped FPS cannot disprove
        // a GPU saving; this host has no continuous GPU completion measurement.
        public static int JudgeRadianceProbe(double before, double after)
        {
            bool comparable = priorWindowValid && probeEpoch == cadenceEpoch && probeScene == sceneEpoch && probeHeat == Thermal &&
                activeSeconds - probeSeconds >= 1.5 && comparedSeconds >= 1.5 && ActiveWorkMs > 0 && before > 0 && after > 0 &&
                probeViewWidth > 0 && probeViewWidth == viewWidth && probeViewHeight == viewHeight && probeActual > 0;
            bool changed = RadianceActualScale < probeActual - .01f || (!probeSoft && SoftEffective);
            if (comparable && changed)
            {
                bool deliveryGain = priorMissed - missedFraction >= .10 && priorDelivery - deliveryMs >= 1;
                if (before - after >= Math.Max(.4, before * .02))
                {
                    // Keep the measured improvement and the Mod's success
                    // bookkeeping. Small shifts in CPU work at an already
                    // reduced rate must not authorize a cascade of cuts.
                    bool hold = !deliveryGain && probeAtForty && PacedDual;
                    if (hold) HoldProbe(before, after, cadenceEpoch);
                    ProbeEvidence = hold ? "improved-work-hold-at-forty" : "improved-active-work";
                    return 1;
                }
                if (deliveryGain)
                { ProbeEvidence = "improved-frame-delivery"; return 1; }
            }
            // Display-rate changes invalidate the comparison, but the trial still spent
            // a quality step in this scene. Preserve its retry deadline across tier changes.
            if (probeScene == sceneEpoch) HoldProbe(before, after, -1);
            if (comparable && !changed && probeController > RadianceControllerScale + .01f)
            {
                bool canUndo = Thermal == 0 && !warmHold && RequestedHz == TargetHz && NextHz == TargetHz && stableFullSeconds >= 4;
                ProbeEvidence = canUndo ? "no-improvement-effective-target-unchanged" : "no-improvement-effective-target-held";
                return canUndo ? 0 : -1;
            }
            ProbeEvidence = !comparable ? "inconclusive-context" : changed ? "inconclusive-gpu-unmeasured" : "inconclusive-quality";
            return -1;
        }

        // Older adapters use a boolean before the Mod's CPU-only comparison.
        // Let that branch run only when it will keep a proven improvement.
        public static bool CanJudgeRadianceProbe(double before, double after) =>
            JudgeRadianceProbe(before,after) == 1 && after <= before * .98;

        internal static void Reset()
        {
            traceCompletedAt = 0;
            cadenceEpoch++;
            heldScene = -1;
            WantsQualityTrial = false;
            ActiveWorkMs = RadianceBudgetMs = 0;
            depthFrame = qualityFrame = steeringFrame = -10;
            ProbeEvidence = "none";
            ThermalCutRequested = warmHold = scaleSteers = softSteers = ThermalStepConfirmed = false;
            scene = null; ScenePhase = "loading"; sceneEpoch++;
            warmTrial = WarmTrial.Idle;
            thermalAge = actuatorAge = 0;
            actuator = Actuator.None;
            ResetDelivery();
            RadianceWorldBasis = 1;
            Thermal = -1; probeEpoch = -1;
            ThermalDecision = "awaiting-thermal-sample";
            QualityDecision = "observing";
        }

        internal static void End(int requested, int next, string reason, bool drew, double gap,
            int updates, double update, double draw, double dispatch, double present, double extraUpdate, double completedAt)
        {
            Sequence++;
            // The display timestamp, completion-to-completion interval and
            // active stages are different clocks. Keep stalls beyond the
            // quality controller's 120 ms window, including missed draws.
            if (HostedTimeline.Enabled)
            {
                double wall = traceCompletedAt > 0 && gap > 0 ? completedAt - traceCompletedAt : 0;
                traceCompletedAt = completedAt;
                if (gap >= .05 || wall >= .05 || update + draw + dispatch + present >= .05)
                {
                    HostedTimeline.Add(HostedTimeline.Kind.LateCallback, (long)(gap * 1e6),
                        (long)(wall * 1e6), drew ? updates : -1L - updates);
                    HostedTimeline.Add(HostedTimeline.Kind.CallbackWork, (long)(update * 1e6),
                        (long)(draw * 1e6), (long)((dispatch + present) * 1e6));
                }
            }
            else traceCompletedAt = 0;
            bool active = (HostedFramePacing.GameplayActive || HostedFramePacing.MenuCapActive) && gap > 0 && gap <= .12;
            if (active) activeSeconds += gap;
            bool changed = requested != next || (NextHz != 0 && requested != NextHz);
            if (changed) cadenceEpoch++;
            DeliveredIntervalMs = 0;
            if (!active || changed || requested <= 0)
            {
                priorWindowValid = false;
                ResetDelivery();
            }
            else if (!drew)
                stableFullSeconds = 0;
            else
            {
                double interval = completedAt - lastCompletedAt;
                bool primed = lastCompletedAt > 0 && interval > 0;
                lastCompletedAt = completedAt;
                if (primed)
                {
                    double ms = DeliveredIntervalMs = interval * 1000;
                    double weight = 1 - Math.Exp(-interval / .75);
                    deliveryMs = comparedSeconds == 0 ? ms : deliveryMs + weight * (ms - deliveryMs);
                    bool missed = ms > 1250d / requested;
                    missedFraction += weight * ((missed ? 1 : 0) - missedFraction);
                    comparedSeconds += interval;
                    // A one-off stall biases the time-weighted mean even after
                    // delivery recovers. Require a net shortfall of two display
                    // periods, counting at most half a period per late callback.
                    // On-time delivery pays this down. Thermal cuts bypass it.
                    if (requested == 30 || requested == 40)
                        missedPeriods = Math.Clamp(missedPeriods + Math.Min(.5, interval * requested - 1.05), 0, 3);
                    if (!missed && requested == TargetHz && deliveryMs < 1080d / TargetHz && missedFraction < .08 && Thermal == 0 && !warmHold)
                        stableFullSeconds += interval;
                    else stableFullSeconds = 0;
                }
                else stableFullSeconds = 0;
            }
            RequestedHz = requested;
            NextHz = next;
            Reason = reason;
            Drew = drew;
            CallbackMs = gap * 1000;
            Updates = updates;
            UpdateMs = update * 1000;
            DrawMs = draw * 1000;
            DispatchMs = dispatch * 1000;
            PresentMs = present * 1000;
            if (!HostedFramePacing.GameplayActive || gap <= 0 || gap > .12)
            {
                ActiveWorkMs = 0;
            }
            else if (drew && updates != 0)
            {
                // Time inside update/draw/dispatch, normalized to a single simulation
                // update. Present (which can block) and time between callbacks are separate.
                double work = (Math.Max(0, update - extraUpdate) + draw + dispatch) * 1000;
                double weight = 1 - Math.Exp(-gap / .45);
                ActiveWorkMs = ActiveWorkMs <= 0 ? work : ActiveWorkMs + weight * (work - ActiveWorkMs);
            }
            Completed?.Invoke();
        }
    }
}
