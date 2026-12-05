using System;

namespace Microsoft.Xna.Framework
{
    /// <summary>Matches the display cadence to the fixed-step game clock during sustained load.</summary>
    public sealed class HostedFramePacing
    {
        public static bool GameplayActive { get; set; }
        internal bool SupportsForty { get; set; }

        private double window, busy, singleUpdateBusy;
        private int frames, late, overSixtyBudget, overFortyBudget, pressure, headroom, fullHeadroom;
        private int rate;
        private double retryFortyBudget;
        private bool temperatureLimited;

        internal void Reset()
        {
            rate = 60;
            temperatureLimited = false;
            retryFortyBudget = .024;
            pressure = headroom = fullHeadroom = 0;
            ClearWindow();
        }

        private void ClearWindow()
        {
            window = busy = singleUpdateBusy = 0;
            frames = late = overSixtyBudget = overFortyBudget = 0;
        }

        internal int Observe(int fullRate, bool fixedStep, int thermalInterval, double elapsed, double work,
            double additionalUpdateSeconds)
        {
            bool warm = Graphics.HostedDynamicShader.WarmFrameLimit;
            if (thermalInterval > 0 || !GameplayActive || !fixedStep || fullRate != 60)
            {
                Reset();
                temperatureLimited = thermalInterval > 0 || warm;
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
            int ceiling = warm ? (SupportsForty ? 40 : 30) : fullRate;
            if (rate > ceiling)
            {
                rate = ceiling;
                pressure = headroom = fullHeadroom = 0;
                ClearWindow();
            }
            const double step = 1.0 / 60;
            const double middle = 1.0 / 40;
            if (elapsed > 0 && elapsed <= .12)
            {
                window += elapsed;
                busy += work;
                // The simulation keeps running at 60 Hz. A slower display callback
                // can contain extra updates. A 60 Hz frame would only pay for one.
                double oneUpdateCost = work - Math.Clamp(additionalUpdateSeconds, 0, work);
                singleUpdateBusy += oneUpdateCost;
                frames++;
                if (elapsed > (rate == 40 ? 1.25 : 1.40) / rate) late++;
                if (oneUpdateCost > step) overSixtyBudget++;
                if (work > middle) overFortyBudget++;
                if (window >= .60)
                {
                    double cost = busy / frames;
                    bool overloaded = window / frames > 1.13 / rate && late * 5 >= frames;
                    pressure = overloaded ? pressure + 1 : 0;
                    bool regular = window / frames <= 1.08 / rate && late * 10 <= frames;
                    bool canDrawSixty = regular && singleUpdateBusy / frames < step * .84 && overSixtyBudget * 10 <= frames;
                    fullHeadroom = canDrawSixty ? fullHeadroom + 1 : 0;
                    int next = rate;
                    if (rate == 60 && pressure >= 2)
                    {
                        next = SupportsForty && cost < middle && overFortyBudget * 4 <= frames ? 40 : 30;
                    }
                    else if (rate < ceiling && fullHeadroom >= 3)
                        next = ceiling;
                    else if (rate == 40 && (pressure >= 2 || window / frames >= .0315 && overFortyBudget * 2 >= frames))
                    {
                        // A display may decline 40 Hz. Retry only after the scene gets cheaper.
                        retryFortyBudget = Math.Min(.024, cost * .90);
                        next = 30;
                    }
                    else if (rate == 30 && SupportsForty)
                    {
                        bool canDrawForty = cost < retryFortyBudget && overFortyBudget * 10 <= frames;
                        headroom = canDrawForty ? headroom + 1 : 0;
                        if (headroom >= 4) next = 40;
                    }
                    if (next != rate)
                    {
                        rate = next;
                        pressure = headroom = fullHeadroom = 0;
                    }
                    ClearWindow();
                }
            }
            else
            {
                // Loading, pausing or changing displays is not sustained rendering pressure.
                pressure = headroom = fullHeadroom = 0;
                ClearWindow();
            }
            return rate;
        }
    }
}
