using StarDuo.ModLibrary;

internal static class StartupTrailChecks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (bool pond in new[] { false, true })
        {
            string theme = pond ? "Pond" : "Sky";
            var trail = new StartupTrail(pond);
            int last = pond ? 12 : 16;
            var motion = new LoadingMotion(pond);
            check(motion.Count == last && motion.At(90).Percent == 0, theme + " no motion before progress");
            motion.Advance(1, 100);
            var peak = motion.At((motion.Left(0) + motion.Landed(1)) / 2);
            double ground = (motion.At(99).Y + motion.At(101).Y) / 2;
            check(Math.Abs(ground - peak.Y - (pond ? 4.15 : 3.15)) < .001 &&
                Math.Abs(peak.Step - .5) < .001 && peak.Pose == 5, theme + " one small arc");
            check(motion.At(motion.End + .05).Pose == 7 && motion.At(motion.End + .12).Pose == 8 &&
                motion.At(motion.End + .16).Pose == 0, theme + " land, spring back, rest");
            double mid = (motion.Left(0) + motion.Landed(1)) / 2;
            motion.Advance(last - 1, mid);
            check(peak == motion.At(mid) && !motion.Advance(2, mid), theme + " burst preserves current arc");
            for (int i = 1; i < last; i++)
                check(motion.At(motion.Landed(i)).Step == i &&
                    motion.At(motion.Landed(i)).Pose == 7, theme + " lands on marker " + i);
            check(motion.At(150).Step == last - 1 && motion.At(150).Percent < 100 &&
                motion.At(150) == motion.At(450), theme + " waiting never advances the route");
            motion.Advance(last, 451);
            check(motion.At(motion.End).Percent == 100, theme + " final frame reaches 100 percent");
            trail.Files(double.NaN);
            trail.Files(-1);
            check(trail.Position == 0, theme + " starts at first marker");
            trail.Files(1);
            trail.Files(.05);
            trail.Files(double.PositiveInfinity);
            check(trail.Position == last / 8, theme + " repeated file reports never reverse the trail");
            trail.Activated();
            trail.Verified();
            trail.CoreLoaded(true);
            ModLoadResult[] mods = [new("code", "found", "", ""), new("pack", "found", "", ""),
                new("error", "found", "", ""), new("other", "found", "", "")];
            trail.Begin("assembly", mods);
            trail.End("entry");
            check(trail.Count == 0 && trail.Position == last / 4, theme + " waits for the current operation");
            string[] states = ["assembly-loaded", "content-pack", "failed", "assembly-loaded"];
            for (int i = 0; i < mods.Length; ++i)
            {
                if (i != 0) trail.Begin("assembly", mods);
                mods[i] = mods[i] with { State = states[i] };
                trail.End("assembly");
                trail.End("assembly");
            }
            check(trail.Total == 4 && trail.Count == 4 && trail.Position == last / 2,
                theme + " failed assemblies and packs count once");
            trail.Begin("entry", mods);
            trail.End("entry");
            mods[0] = mods[0] with { State = "loaded" };
            trail.Begin("entry", mods);
            check(trail.Total == 2 && trail.Count == 1 && trail.Position > last / 2,
                theme + " entry progress uses the initial code mod count");
            trail.End("entry");
            trail.Initialized();
            for (int i = 0; i < 100; ++i)
            {
                trail.Begin("launched", mods);
                trail.End("launched");
            }
            check(trail.Count == 100 && trail.Total == 0 && trail.Position == last - 1,
                theme + " callbacks with no known total cannot complete the trail");
            trail.FirstDraw();
            trail.Files(0);
            check(trail.Position == last, theme + " first draw reaches the final marker");

            var vanilla = new StartupTrail(pond);
            vanilla.CoreLoaded(false);
            check(vanilla.Position == last / 2, theme + " direct vanilla launch without file copy");
            vanilla.Initialized();
            vanilla.FirstDraw();
            check(vanilla.Position == last, theme + " vanilla needs no mod notifications");
        }
    }
}
