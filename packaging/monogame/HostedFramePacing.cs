using System;

namespace Microsoft.Xna.Framework
{
    /// <summary>Matches the display cadence to the fixed-step game clock during sustained load.</summary>
    public sealed class HostedFramePacing
    {
        public static bool GameplayActive { get; set; }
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

        private double window, busy, singleUpdateBusy;
        private int frames, draws, late, overSixtyBudget, overFortyBudget, pressure, headroom, fullHeadroom;
        private int rate;
        private double retryFortyBudget, retrySixtyAfter;
        private int longGaps, unevenWindows;
        private bool temperatureLimited;
        private double qualityWindow, worldRaiseHeadroom;
        private bool worldWindowSpike;
        internal string Reason { get; private set; } = "full-rate";

        internal void Reset()
        {
            rate = 60;
            qualityWindow = worldRaiseHeadroom = 0;
            HostedFrameMetrics.WantsQualityTrial = false;
            Reason = "full-rate";
            temperatureLimited = false;
            retryFortyBudget = .024;
            retrySixtyAfter = 0;
            unevenWindows = 0;
            pressure = headroom = fullHeadroom = 0;
            ClearWindow();
        }

        private void ClearWindow()
        {
            window = busy = singleUpdateBusy = 0;
            worldWindowSpike = false;
            frames = draws = late = longGaps = overSixtyBudget = overFortyBudget = 0;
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
            // Forty is an even cadence on a 120 Hz panel. Keep the simulation
            // ticking at 60 and let the existing workload checks fall back to 30.
            bool fairCeiling = HostedFrameMetrics.ObserveFair(warm, elapsed);
            bool qualityAvailable = !warm && HostedFrameMetrics.CanReduceQuality;
            int ceiling = fairCeiling ? (SupportsForty ? 40 : 30) : fullRate;
            if (rate > ceiling)
            {
                rate = ceiling;
                Reason = "thermal-fair";
                pressure = headroom = fullHeadroom = 0;
                ClearWindow();
            }
            const double step = 1.0 / 60;
            const double middle = 1.0 / 40;
            if (elapsed > 0 && elapsed <= .12)
            {
                retrySixtyAfter = Math.Max(0, retrySixtyAfter - elapsed);
                window += elapsed;
                busy += work;
                // The simulation keeps running at 60 Hz. A slower display callback
                // can contain extra updates. A 60 Hz frame would only pay for one.
                double oneUpdateCost = work - Math.Clamp(additionalUpdateSeconds, 0, work);
                singleUpdateBusy += oneUpdateCost;
                frames++;
                if (drew) draws++;
                if (!drew || elapsed > (rate == 40 ? 1.25 : 1.40) / rate) late++;
                worldWindowSpike |= !drew || elapsed > step * 2;
                if (elapsed > step * 2.5) longGaps++;
                if (oneUpdateCost > step) overSixtyBudget++;
                if (work > middle) overFortyBudget++;
                if (window >= .60)
                {
                    // Callbacks can update the simulation without delivering a frame.
                    // Account for the time spent on those callbacks in the delivery window.
                    double delivered = draws > 0 ? window / draws : double.PositiveInfinity;
                    double cost = draws > 0 ? busy / draws : double.PositiveInfinity;
                    bool overloaded = delivered > 1.13 / rate && late * 5 >= frames;
                    pressure = overloaded ? pressure + 1 : 0;
                    bool regular = delivered <= 1.08 / rate && late * 10 <= frames;
                    bool canDrawSixty = regular && singleUpdateBusy / Math.Max(1, draws) < step * .84 && overSixtyBudget * 10 <= frames;
                    // Reserve headroom for bursts of pickups, explosives and uploads before buying more pixels.
                    worldRaiseHeadroom = rate == fullRate && !warm && HostedFrameMetrics.Thermal == 0 &&
                        regular && !worldWindowSpike && singleUpdateBusy / Math.Max(1,draws) < step * .70
                        ? worldRaiseHeadroom + window : 0;
                    fullHeadroom = canDrawSixty ? fullHeadroom + 1 : 0;
                    // At 30 Hz a late callback can cost an entire extra refresh. If that
                    // cadence is already uneven, use a bounded trial to measure headroom.
                    bool unevenThirty = rate == 30 && ceiling == fullRate && late * 8 >= frames
                        && draws == frames && singleUpdateBusy / draws < middle * .82;
                    unevenWindows = unevenThirty ? unevenWindows + 1 : 0;
                    int next = rate;
                    // Give the existing quality controller one bounded trial (its
                    // down-step takes 1.5s, then it observes the result for 3s).
                    // A missed refresh alone is never reported as GPU execution.
                    if (rate == fullRate && qualityAvailable && overloaded)
                        qualityWindow += window;
                    else if (regular) qualityWindow = 0;
                    HostedFrameMetrics.WantsQualityTrial = rate == 60 && qualityAvailable && !Graphics.HostedWorldBudget.Holding && pressure >= 2 && qualityWindow < 6;
                    if (warm && HostedFrameMetrics.FairTrialPending && rate == fullRate && pressure >= 2 && late * 2 < frames)
                        Reason = "observing-thermal-step";
                    else if (HostedFrameMetrics.WantsQualityTrial)
                        Reason = "quality-trial";
                    else if (rate == 60 && pressure >= 2 && !warm && Graphics.HostedWorldBudget.Holding)
                        Reason = "observing-world-budget";
                    else if (rate == 60 && pressure >= 3 && !warm && Graphics.HostedWorldBudget.Request(false))
                    {
                        Reason = "reduce-world-budget";
                        pressure = 0;
                    }
                    else if (rate == 60 && pressure >= 2 && (pressure>=3 || !Graphics.HostedWorldBudget.Automatic || warm))
                    {
                        bool canUseForty = SupportsForty && cost < middle && overFortyBudget * 4 <= frames;
                        // If halving is the only viable lower tier, tolerate isolated missed
                        // refreshes while the display is delivering 40+ mostly timely frames.
                        bool keepFullRate = delivered <= middle && longGaps * 10 <= frames;
                        if (canUseForty) next = 40;
                        else if (!keepFullRate) next = 30;
                    }
                    else if (unevenWindows >= 3 && retrySixtyAfter <= 0)
                        next = fullRate;
                    else if (rate < ceiling && fullHeadroom >= 3 && retrySixtyAfter <= 0)
                        next = ceiling;
                    else if (rate == 40 && (pressure >= 2 || delivered >= .0315 && overFortyBudget * 2 >= frames))
                    {
                        // A display may decline 40 Hz. Retry only after the scene gets cheaper.
                        retryFortyBudget = Math.Min(.024, cost * .90);
                        next = 30;
                    }
                    else if (rate == 30 && SupportsForty)
                    {
                        bool canDrawForty = regular && cost < retryFortyBudget && overFortyBudget * 10 <= frames;
                        headroom = canDrawForty ? headroom + 1 : 0;
                        if (headroom >= 4) next = 40;
                    }
                    next = Math.Min(next, ceiling);
                    if (next != rate)
                    {
                        if (next < rate) retrySixtyAfter = 12;
                        Reason = next > rate ? "headroom-recovery" : qualityAvailable && rate == 60 ? "load-after-quality-trial" : "sustained-load";
                        qualityWindow = worldRaiseHeadroom = 0;
                        rate = next;
                        unevenWindows = 0;
                        pressure = headroom = fullHeadroom = 0;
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
                worldRaiseHeadroom = 0;
                unevenWindows = 0;
                pressure = headroom = fullHeadroom = 0;
                ClearWindow();
            }
            return rate;
        }
    }
}
