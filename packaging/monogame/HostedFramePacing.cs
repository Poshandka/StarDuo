using System;

namespace Microsoft.Xna.Framework
{
    // Fixed-step debt after a warp or a long interruption during solo gameplay.
    // Preserve every step accepted by Game.Tick. Keep only whole deferred
    // steps here, so the ordinary per-callback elapsed clamp and fractional
    // remainder are unchanged. No timer reads on the normal frame path.
    internal struct HostedWarpCatchUp
    {
        private static readonly bool Disabled =
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_WARP_UPDATES") == "1";
        private static readonly bool OriginalWorldUpdates =
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_WORLD_UPDATES") == "1";
        private static readonly bool OriginalShortUpdates =
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SHORT_UPDATES") == "1";
        private static readonly long Budget = System.Diagnostics.Stopwatch.Frequency * 24 / 1000;
        private int location, slices, drainLimit;
        private long deferred;
        private bool worldBurst, shortBurst;

        internal void Reset()
        {
            location = HostedFrameMetrics.LocationEpoch;
            deferred = slices = drainLimit = 0;
            worldBurst = shortBurst = false;
        }

        internal bool Begin(ref TimeSpan accumulated, bool fixedStep, TimeSpan target)
        {
            int next = HostedFrameMetrics.LocationEpoch;
            bool changed = location != next;
            location = next;
            // A 4/2 sequence at 30 Hz can deliver as 3/3. The held step must
            // be paid on the very next tick, even if another short miss follows.
            // A new long interruption still goes through normal burst recovery.
            if (shortBurst)
            {
                shortBurst = false;
                if (deferred != 0)
                {
                    accumulated += TimeSpan.FromTicks(deferred);
                    deferred = 0;
                    if (accumulated.Ticks < 8 * target.Ticks) return false;
                }
            }
            if (!changed && deferred == 0)
            {
                if (accumulated.Ticks < 4 * target.Ticks || OriginalWorldUpdates ||
                    !HostedFramePacing.AllowWorldSlices) return false;
                if (accumulated.Ticks < 8 * target.Ticks)
                {
                    if (accumulated.Ticks >= 5 * target.Ticks || Disabled || OriginalShortUpdates ||
                        !fixedStep || Math.Abs(target.Ticks - TimeSpan.TicksPerSecond / 60) > 1 ||
                        HostedFrameMetrics.RequestedHz != 30 || HostedFrameMetrics.NextHz != 30 ||
                        !HostedFrameMetrics.Drew || HostedFrameMetrics.Thermal >= 2 ||
                        HostedFrameMetrics.Updates < 1 || HostedFrameMetrics.Updates > 3 ||
                        HostedFrameMetrics.DrawMs >= 1000d/30 ||
                        HostedFrameMetrics.DrawMs + 2 * HostedFrameMetrics.UpdateMs / HostedFrameMetrics.Updates <= 1000d/30)
                        return false;
                    worldBurst = shortBurst = true;
                    return true;
                }
            }
            long prior = deferred;
            deferred = 0;
            accumulated += TimeSpan.FromTicks(prior);
            if (Disabled || !fixedStep || Math.Abs(target.Ticks - TimeSpan.TicksPerSecond / 60) > 1)
                return false;
            if (prior == 0)
            {
                worldBurst = !changed;
                slices = drainLimit = 0;
                if (accumulated.Ticks < target.Ticks * 8) return false;
            }
            else if (changed || slices >= 72 || accumulated.TotalSeconds > 1.25 || drainLimit != 0)
            {
                // Overload: never collapse the whole backlog into one draw.
                // The normal 500 ms clamp admits at most 30 new steps. Pay
                // those plus 1–3 owed steps so even sustained pressure drains.
                int incoming = (int)((accumulated.Ticks - prior) / target.Ticks);
                drainLimit = Math.Max(incoming + 1, Math.Min(30, incoming + 3));
            }
            slices++;
            return true;
        }

        internal bool Yield(ref TimeSpan remaining, TimeSpan target, int completed, long busyTicks)
        {
            // The game can start a minigame or conversation during a slice.
            // Leave the remaining time in the fixed-step loop in that case.
            if (remaining < target || (worldBurst && !HostedFramePacing.AllowWorldSlices)) return false;
            if (shortBurst)
            {
                // Three measured steps plus the projected fourth and last draw
                // must threaten a 50 ms frame. Never defer multiple steps here.
                if (completed != 3 || remaining.Ticks >= target.Ticks * 2 ||
                    location != HostedFrameMetrics.LocationEpoch ||
                    HostedFrameMetrics.DrawMs + busyTicks * (4000d / (3d * System.Diagnostics.Stopwatch.Frequency)) < 50)
                    return false;
                HostedTimeline.Add(HostedTimeline.Kind.UpdateCarry, completed, 1, HostedFrameMetrics.Sequence + 1);
            }
            else if (drainLimit != 0 ? completed < drainLimit : completed < 5 && busyTicks < Budget)
                return false;
            deferred = remaining.Ticks / target.Ticks * target.Ticks;
            remaining -= TimeSpan.FromTicks(deferred);
            return true;
        }
    }

    /// <summary>Matches the display cadence to the fixed-step game clock during sustained load.</summary>
    public sealed class HostedFramePacing
    {
        public static bool GameplayActive { get; set; }
        public static bool AllowWorldSlices { get; set; }
        public static int UserFrameCap { get; set; } = 60;
        public static bool ReduceMenuRate { get; set; } = true;
        private static long menuSince = -1, pointerUntil;
        private static bool menuPointerActive, resting;
        private static long quietSince = -1;
        internal static bool MenuCapActive { get; private set; }

        public static void ObserveMenu(bool eligible, long milliseconds, bool pointerActivity = false, bool canRest = false)
        {
            if (!eligible || !ReduceMenuRate || !canRest || pointerActivity)
                quietSince = -1;
            else if (quietSince < 0)
                quietSince = milliseconds;
            resting = quietSince >= 0 && milliseconds - quietSince >= 10000;
            if (!eligible || !ReduceMenuRate)
            {
                menuSince = -1;
                pointerUntil = 0;
                MenuCapActive = menuPointerActive = false;
                return;
            }
            if (menuSince < 0) menuSince = milliseconds;
            if (pointerActivity) pointerUntil = milliseconds + 1000;
            menuPointerActive = milliseconds < pointerUntil;
            MenuCapActive = !menuPointerActive && milliseconds - menuSince >= 250;
        }

        internal bool SupportsForty { get; set; }

        private int UserLimit => UserFrameCap == 40 ? (SupportsForty ? 40 : 30) : UserFrameCap == 30 ? 30 : 60;

        // Called on the UIKit queue after filtering/coalescing. Ask for the
        // higher cadence now, without ticking the game from an input callback.
        internal int WakeMenu(int fullRate, int thermalInterval, long milliseconds)
        {
            if (!MenuCapActive || !ReduceMenuRate || GameplayActive ||
                thermalInterval > 0 || Graphics.HostedDynamicShader.WarmFrameLimit ||
                HostedFrameMetrics.Thermal >= 2) return 0;
            int target = Math.Min(fullRate, UserLimit);
            if (target <= (resting ? 20 : 30)) return 0;
            ObserveMenu(true, milliseconds, true);
            return target;
        }

        private double window, extraBusy, singleUpdateBusy;
        private int frames, draws, late, extraFrames, overSixtyBudget, overFortyBudget, pressure, headroom, fullHeadroom;
        private int rate, steadyHeadroom, nearForty, cleanMiddleWindows, scene;
        private const double FortyRecoveryBudget = .0235;
        private double retryFortyBudget, retryFortyAfter, retrySixtyAfter;
        private int longGaps, unevenWindows;
        internal const string CheckingSixty = "checking-sixty";
        private double candidateSeconds, retryCredit = -1, peakTestCost;
        private int testWindows, testedScene = -1, singleMissScene = -1;
        private bool temperatureLimited;
        private bool leavingMenu;
        private double menuRecoverySeconds;
        private int exitPairs, checkExitForty;
        private double qualityWindow, worldRaiseHeadroom;
        private bool worldWindowSpike;
        internal string Reason { get; private set; } = "full-rate";

        internal void Reset()
        {
            rate = 60;
            leavingMenu = false;
            menuRecoverySeconds = exitPairs = checkExitForty = 0;
            candidateSeconds = testWindows = 0;
            retryCredit = -1;
            qualityWindow = worldRaiseHeadroom = 0;
            HostedFrameMetrics.WantsQualityTrial = false;
            Reason = "full-rate";
            temperatureLimited = false;
            scene = HostedFrameMetrics.SceneEpoch;
            retryFortyBudget = FortyRecoveryBudget;
            retryFortyAfter = retrySixtyAfter = 0;
            unevenWindows = 0;
            pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = cleanMiddleWindows = 0;
            ClearWindow();
        }

        private void ClearWindow()
        {
            window = extraBusy = singleUpdateBusy = peakTestCost = 0;
            worldWindowSpike = false;
            frames = draws = late = extraFrames = longGaps = overSixtyBudget = overFortyBudget = 0;
        }

        internal int Observe(int fullRate, bool fixedStep, int thermalInterval, double elapsed, double work,
            double additionalUpdateSeconds, bool drew)
        {
            Graphics.HostedWorldBudget.Elapse(elapsed);
            bool warm = Graphics.HostedDynamicShader.WarmFrameLimit;
            int userCap = UserLimit;
            int menuLimit = resting ? 20 : 30;
            int cap = Math.Min(fullRate, MenuCapActive ? menuLimit : userCap);
            HostedFrameMetrics.TargetHz = cap;
            // An interactive menu still uses the capped-menu thermal path.
            // Passing through the outside-world return would bypass the warm limit.
            if (cap < fullRate || menuPointerActive)
            {
                Reset();
                leavingMenu = !GameplayActive && (MenuCapActive || menuPointerActive) &&
                    fullRate == 60 && userCap == 60 && fixedStep && SupportsForty && !warm && thermalInterval == 0;
                if (thermalInterval > 0) HostedFrameMetrics.SevereHeat(thermalInterval >= 45);
                else HostedFrameMetrics.HoldHeatAtCap(warm);
                int thermalCap = thermalInterval >= 45 ? 20 : thermalInterval > 0 || warm ? 30 : fullRate;
                temperatureLimited = thermalInterval > 0 || warm;
                Reason = menuPointerActive && thermalInterval > 0 ? (thermalInterval >= 45 ? "thermal-critical" : "thermal-serious")
                    : menuPointerActive && warm && cap > 30 ? "thermal-fair"
                    : MenuCapActive && userCap > menuLimit ? "menu-cap"
                    : menuPointerActive && cap == fullRate ? "menu-input" : "user-cap";
                return Math.Min(cap, thermalCap);
            }
            if (thermalInterval > 0 || !GameplayActive || !fixedStep || fullRate != 60)
            {
                Reset();
                temperatureLimited = thermalInterval > 0 || warm;
                if (thermalInterval > 0) HostedFrameMetrics.SevereHeat(thermalInterval >= 45);
                Reason = thermalInterval > 0 ? (thermalInterval >= 45 ? "thermal-critical" : "thermal-serious")
                    : !GameplayActive ? "outside-world" : !fixedStep ? "variable-step" : "game-target";
                return thermalInterval > 0 ? Math.Min(fullRate, thermalInterval >= 45 ? 20 : 30) : fullRate;
            }

            // The thermal policy already requires 30 seconds at nominal before
            // releasing its ceiling. Re-evaluate the full rate once on release.
            // A frame at 40 Hz can contain two simulation steps and its cost is
            // not the cost of drawing at 60. Ordinary overload still steps down.
            if (rate == 0 || temperatureLimited && !warm) Reset();
            temperatureLimited = warm;
            // The measured single-update cost only estimates the higher cadence.
            // If the scene or a safety condition changes, end the test immediately.
            bool safe = !warm && HostedFrameMetrics.Thermal == 0 && !Graphics.HostedWorldBudget.MemoryHold &&
                !Graphics.HostedWorldBudget.Holding;
            // A real menu -> world transition changes SceneEpoch itself. Allow one
            // short recovery interval, never carry it across another scene or pause.
            bool exitSafe = safe && SupportsForty && !Graphics.HostedWorldBudget.Automatic &&
                elapsed > 0 && elapsed <= .12;
            if (leavingMenu)
            {
                leavingMenu = false;
                if (HostedFrameMetrics.ScenePhase == "outdoor-world" || HostedFrameMetrics.ScenePhase == "indoor-world")
                    menuRecoverySeconds = 12;
            }
            else if (scene != HostedFrameMetrics.SceneEpoch || elapsed <= 0 || elapsed > .12)
                menuRecoverySeconds = 0;
            else if (menuRecoverySeconds > 0)
                menuRecoverySeconds -= elapsed;
            if (!exitSafe || menuRecoverySeconds <= 0) exitPairs = 0;
            if (checkExitForty > 0 && (!exitSafe || scene != HostedFrameMetrics.SceneEpoch ||
                !HostedFrameMetrics.DualLightingVisible))
            {
                checkExitForty = 0;
                rate = 30;
                Reason = "menu-exit-interrupted";
                retryFortyAfter = 12;
                pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = 0;
                ClearWindow();
            }
            if (!safe || !SupportsForty || scene != HostedFrameMetrics.SceneEpoch || elapsed <= 0 || elapsed > .12)
            {
                candidateSeconds = 0;
                retryCredit = -1;
                if (testWindows != 0)
                {
                    testWindows = 0;
                    rate = SupportsForty ? 40 : 30;
                    Reason = "resume-forty";
                    retrySixtyAfter = 12;
                    ClearWindow();
                }
            }
            if (scene != HostedFrameMetrics.SceneEpoch)
            {
                // A rejected 40 Hz trial belongs to the old scene. Keep the
                // cooldown and current Hz, but require new delivery evidence.
                scene = HostedFrameMetrics.SceneEpoch;
                retryFortyBudget = FortyRecoveryBudget;
                pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = unevenWindows = 0;
                qualityWindow = worldRaiseHeadroom = 0;
                cleanMiddleWindows = 0;
                ClearWindow();
            }
            // Forty is an even cadence on a 120 Hz panel. Keep the simulation
            // ticking at 60 and let the existing workload checks fall back to 30.
            bool fairCeiling = HostedFrameMetrics.ObserveFair(warm, elapsed);
            bool qualityAvailable = !warm && HostedFrameMetrics.CanReduceQuality;
            int ceiling = fairCeiling ? (SupportsForty ? 40 : 30) : fullRate;
            if (rate > ceiling)
            {
                rate = ceiling;
                Reason = "thermal-fair";
                pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = 0;
                ClearWindow();
            }
            const double step = 1.0 / 60;
            const double middle = 1.0 / 40;
            if (elapsed > 0 && elapsed <= .12)
            {
                retrySixtyAfter = Math.Max(0, retrySixtyAfter - elapsed);
                retryFortyAfter = Math.Max(0, retryFortyAfter - elapsed);
                window += elapsed;
                // The simulation keeps running at 60 Hz. A slower display callback
                // can contain extra updates. A 60 Hz frame would only pay for one.
                double extra = Math.Clamp(additionalUpdateSeconds, 0, work);
                double oneUpdateCost = work - extra;
                singleUpdateBusy += oneUpdateCost;
                if (testWindows > 0 && oneUpdateCost > peakTestCost) peakTestCost = oneUpdateCost;
                if (extra > 0) { extraBusy += extra; extraFrames++; }
                frames++;
                if (drew) draws++;
                if (!drew || elapsed > (rate == 40 ? 1.25 : 1.40) / rate) late++;
                worldWindowSpike |= !drew || elapsed > step * 2;
                if (elapsed > step * 2.5) longGaps++;
                if (oneUpdateCost > step) overSixtyBudget++;
                if ((rate == 40 ? work : oneUpdateCost + extra * .5) > middle) overFortyBudget++;
                if (window >= .60)
                {
                    // Callbacks can update the simulation without delivering a frame.
                    // Account for the time spent on those callbacks in the delivery window.
                    double delivered = draws > 0 ? window / draws : double.PositiveInfinity;
                    double sixtyCost = draws > 0 ? singleUpdateBusy / draws : double.PositiveInfinity;
                    // At 40 Hz the 60 Hz simulation alternates between one and
                    // two updates. Charge half the mean observed extra work.
                    // Bursts of three or more steps still count conservatively.
                    double fortyCost = sixtyCost + .5 * extraBusy / Math.Max(1, extraFrames);
                    // A two-step 40 Hz callback can exceed 25 ms even while
                    // alternating with a short one-step callback on time.
                    // One slow window is not sufficient to reject that cadence.
                    bool behindForty = rate == 40 && delivered >= .0315 && overFortyBudget * 2 >= frames;
                    bool overloaded = delivered > 1.13 / rate && late * 5 >= frames || behindForty;
                    pressure = overloaded ? pressure + 1 : 0;
                    bool regular = delivered <= 1.08 / rate && late * 10 <= frames;
                    bool complete = regular && draws == frames;
                    // At 40 measure actual delivery, not predicted single-step CPU
                    // time. A panel declining 40 can still deliver a very even 30.
                    if (checkExitForty > 0)
                    {
                        if (draws != frames || delivered > .028 || longGaps > 1)
                        {
                            rate = 30;
                            Reason = "menu-exit-load";
                            retryFortyBudget = Math.Min(FortyRecoveryBudget, fortyCost * .90);
                            retryFortyAfter = 12;
                            pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = checkExitForty = 0;
                            ClearWindow();
                            return rate;
                        }
                        if (--checkExitForty == 0) Reason = "menu-exit-confirmed";
                    }
                    bool canDrawSixty = complete && sixtyCost < step * .84 && overSixtyBudget * 10 <= frames;
                    // After sustained clean 40 Hz delivery, test borderline
                    // dual-lighting scenes with both budgets fixed. Judge
                    // real draws, including skips, rather than trusting CPU time.
                    if (testWindows > 0)
                    {
                        if (!complete || delivered > step * 1.045 || late * 12 > frames || !HostedFrameMetrics.DualLightingVisible)
                        {
                            // Always fail this trial. A single missed draw or a single
                            // late delivery after a clean window can earn ONE new trial
                            // after another minute of headroom. Discount the peak only
                            // for retry eligibility, never for delivery or load metrics.
                            bool skippedOnce = frames - draws == 1 && longGaps == 0 &&
                                delivered <= step * 1.10 && late <= 3 && sixtyCost < step;
                            bool stalledOnce = draws == frames && longGaps == 1 && late == 1 &&
                                delivered <= step * 1.25 && singleUpdateBusy - peakTestCost < step * (draws - 1);
                            if (testWindows < 4 && (skippedOnce || stalledOnce) &&
                                overSixtyBudget * 6 <= frames && HostedFrameMetrics.DualLightingVisible &&
                                scene != singleMissScene)
                            {
                                singleMissScene = scene;
                                retryCredit = 0;
                            }
                            rate = 40;
                            retrySixtyAfter = 12;
                            Reason = "resume-forty";
                            testWindows = 0;
                        }
                        else if (--testWindows == 0) Reason = "full-rate";
                        pressure = 0;
                        ClearWindow();
                        return rate;
                    }
                    bool canProbe = rate == 40 && safe && SupportsForty && (scene != testedScene || retryCredit >= 0) &&
                        HostedFrameMetrics.DualLightingVisible && complete && late == 0 &&
                        sixtyCost < step * .95 && overSixtyBudget * 6 <= frames;
                    if (canProbe && retryCredit >= 0) retryCredit += window;
                    candidateSeconds = canProbe ? candidateSeconds + window : 0;
                    // Reserve headroom for bursts of pickups, explosives and uploads before buying more pixels.
                    worldRaiseHeadroom = rate == fullRate && !warm && HostedFrameMetrics.Thermal == 0 &&
                        regular && !worldWindowSpike && singleUpdateBusy / Math.Max(1,draws) < step * .70
                        ? worldRaiseHeadroom + window : 0;
                    fullHeadroom = canDrawSixty ? fullHeadroom + 1 : 0;
                    // A near-budget scene needs longer, steadier evidence than
                    // the normal recovery path. Do not lift thermal limits.
                    steadyHeadroom = rate < fullRate && !warm && HostedFrameMetrics.Thermal == 0 &&
                        complete && late == 0 && sixtyCost < step * .90 && overSixtyBudget * 20 <= frames
                        ? steadyHeadroom + 1 : 0;
                    // At 30 Hz a late callback can cost an entire extra refresh. If that
                    // cadence is already uneven, use a bounded trial to measure headroom.
                    bool unevenThirty = rate == 30 && ceiling == fullRate && late * 8 >= frames
                        && draws == frames && singleUpdateBusy / draws < middle * .82;
                    unevenWindows = unevenThirty ? unevenWindows + 1 : 0;
                    int next = rate;
                    // Once a real middle-tier target has settled, try a lower
                    // cadence before also spending the last resolution step.
                    // Only do this for active dual lighting well over budget.
                    // Persistent misses at the lower rate can still use 720.
                    bool dualMiddle = Graphics.HostedWorldBudget.Automatic && Graphics.HostedWorldBudget.Tier == 1 &&
                        Graphics.HostedWorldBudget.AppliedId > 0 &&
                        Graphics.HostedWorldBudget.AppliedId == Graphics.HostedWorldBudget.RequestId &&
                        HostedFrameMetrics.DualLightingVisible;
                    bool keepMiddle = dualMiddle && rate == 60 && !warm && HostedFrameMetrics.Thermal == 0 &&
                        !Graphics.HostedWorldBudget.MemoryHold &&
                        draws == frames && sixtyCost >= .021 && delivered >= .022;
                    bool canUseForty = SupportsForty && retryFortyAfter <= 0 &&
                        fortyCost < middle && overFortyBudget * 4 <= frames;
                    // Near the 60 Hz threshold a window can stop being overloaded
                    // before it is regular enough to raise quality. Do not pool
                    // isolated short misses into one six-second lighting trial.
                    bool middleDelivery = dualMiddle && safe && rate == 60 && canUseForty &&
                        draws == frames && longGaps == 0 && delivered < .022;
                    if (rate == fullRate && qualityAvailable && overloaded)
                        qualityWindow += window;
                    else if (regular || middleDelivery && !overloaded) qualityWindow = 0;
                    bool tryEffects = rate == 60 && qualityAvailable && !Graphics.HostedWorldBudget.Holding &&
                        pressure >= 2 && qualityWindow < 6;
                    // Let the existing effect controller try a small deficit first.
                    // Only protect 900 after three consecutive, fully drawn windows
                    // show both a single-step overrun and a viable 40 Hz cadence.
                    cleanMiddleWindows = middleDelivery && overloaded && sixtyCost >= step
                        ? Math.Min(3, Math.Min(pressure, cleanMiddleWindows + 1)) : 0;
                    // A lighter location can restore 60 Hz. On the way back,
                    // don't spend both lighting and world resolution for the
                    // same 40 Hz we can already deliver at the middle target.
                    // Require sustained misses, single-step work over budget
                    // and credible 40 Hz delivery, including skipped draws.
                    bool protectMiddle = dualMiddle && safe && rate == 60 && pressure >= 2 && canUseForty &&
                        (delivered >= .022 || cleanMiddleWindows == 3 && !tryEffects) &&
                        sixtyCost >= step && draws * 10 >= frames * 9;
                    HostedFrameMetrics.WantsQualityTrial = !protectMiddle && tryEffects;
                    if (warm && HostedFrameMetrics.FairTrialPending && rate == fullRate && pressure >= 2 && late * 2 < frames)
                        Reason = "observing-thermal-step";
                    else if (protectMiddle)
                        next = 40;
                    else if (HostedFrameMetrics.WantsQualityTrial)
                        Reason = "quality-trial";
                    else if (rate == 60 && pressure >= 2 && !warm && Graphics.HostedWorldBudget.Holding)
                        Reason = "observing-world-budget";
                    else if (pressure >= 3 && !warm && (rate == 60 ? !keepMiddle : dualMiddle) &&
                        Graphics.HostedWorldBudget.Request(false))
                    {
                        Reason = "reduce-world-budget";
                        pressure = headroom = nearForty = 0;
                    }
                    else if (rate == 60 && pressure >= 2 && (pressure>=3 || !Graphics.HostedWorldBudget.Automatic || warm))
                    {
                        // If halving is the only viable lower tier, tolerate isolated missed
                        // refreshes while the display is delivering 40+ mostly timely frames.
                        bool keepFullRate = delivered <= middle && longGaps * 10 <= frames;
                        if (canUseForty) next = 40;
                        else if (!keepFullRate) next = 30;
                    }
                    else if (unevenWindows >= 3 && retrySixtyAfter <= 0 && !warm)
                    {
                        if (!SupportsForty || sixtyCost < step * .90) next = fullRate;
                        else if (retryFortyAfter <= 0 && fortyCost < retryFortyBudget) next = 40;
                    }
                    else if (rate < ceiling && (fullHeadroom >= 3 || steadyHeadroom >= 9) && retrySixtyAfter <= 0)
                        next = ceiling;
                    else if (candidateSeconds >= 12 && (scene != testedScene || retryCredit >= 60) &&
                        retrySixtyAfter <= 0 && ceiling == fullRate)
                    {
                        next = fullRate;
                        testWindows = 4;
                        testedScene = scene;
                    }
                    else if (rate == 40 && (pressure >= 2 ||
                        behindForty && (warm || HostedFrameMetrics.Thermal != 0 || Graphics.HostedWorldBudget.MemoryHold ||
                            delivered >= .040 && late * 2 >= frames)))
                    {
                        // A display may decline 40 Hz. Retry only after the scene gets cheaper.
                        retryFortyBudget = Math.Min(FortyRecoveryBudget, fortyCost * .90);
                        retryFortyAfter = 12;
                        next = 30;
                    }
                    else if (rate == 30 && SupportsForty)
                    {
                        bool canDrawForty = complete && retryFortyAfter <= 0 && fortyCost < retryFortyBudget &&
                            overFortyBudget * 10 <= frames;
                        headroom = canDrawForty ? headroom + 1 : 0;
                        // Compare the projected 1/2-step pair with the real 25 ms
                        // budget. In a dual-lit scene the two-step half often costs
                        // 29 ms. Don't reject that pair just for a few slow halves.
                        // Require complete delivery with measured extra steps and no
                        // heat, memory hold, target transition or rejected trial.
                        bool paired = HostedFrameMetrics.DualLightingVisible &&
                            extraFrames * 4 >= frames * 3 && fortyCost < .0248 &&
                            overFortyBudget * 2 <= frames;
                        nearForty = complete && late == 0 && safe &&
                            retryFortyAfter <= 0 && retryFortyBudget == FortyRecoveryBudget &&
                            extraFrames > 0 && (paired || fortyCost < .0245 && overFortyBudget * 4 <= frames)
                            ? nearForty + 1 : 0;
                        // On leaving a menu, a borderline alternating pair may
                        // repeatedly miss the 24.8 ms estimate by a fraction.
                        // Spend one measured trial only after three complete
                        // windows. Keep the ordinary recovery and cooldown intact.
                        exitPairs = menuRecoverySeconds > 0 && exitSafe && complete && late == 0 &&
                            retryFortyAfter <= 0 && retryFortyBudget == FortyRecoveryBudget &&
                            HostedFrameMetrics.DualLightingVisible && extraFrames * 4 >= frames * 3 &&
                            sixtyCost <= .022 && fortyCost <= .0265 ? exitPairs + 1 : 0;
                        if (headroom >= 4 || nearForty >= (paired ? 6 : 10)) next = 40;
                        else if (exitPairs >= 3)
                        {
                            next = 40;
                            checkExitForty = 2;
                        }
                    }
                    next = Math.Min(next, ceiling);
                    if (next != rate)
                    {
                        if (next < rate) retrySixtyAfter = 12;
                        if (next != 30 || rate != 60) menuRecoverySeconds = exitPairs = 0;
                        candidateSeconds = 0;
                        retryCredit = -1;
                        Reason = checkExitForty > 0 ? "menu-exit-forty" :
                            protectMiddle ? "protect-middle-at-forty" :
                            testWindows > 0 ? CheckingSixty : next > rate ? "headroom-recovery" :
                            qualityAvailable && rate == 60 ? "load-after-quality-trial" : "sustained-load";
                        qualityWindow = worldRaiseHeadroom = 0;
                        rate = next;
                        unevenWindows = 0;
                        pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = 0;
                    }
                    else if (rate == fullRate && !overloaded)
                    {
                        bool restore=worldRaiseHeadroom>=45 && fullHeadroom>=12 && !warm && HostedFrameMetrics.Thermal==0 && HostedFrameMetrics.StableFullSeconds>=6 &&
                            Graphics.HostedWorldBudget.Request(true);
                        if (restore) worldRaiseHeadroom=0;
                        Reason=restore?"restore-world-budget":"full-rate";
                    }
                    ClearWindow();
                }
            }
            else
            {
                // Loading, pausing or changing displays is not sustained rendering pressure.
                qualityWindow = worldRaiseHeadroom = 0;
                cleanMiddleWindows = 0;
                unevenWindows = 0;
                pressure = headroom = fullHeadroom = steadyHeadroom = nearForty = 0;
                ClearWindow();
            }
            return rate;
        }
    }
}
