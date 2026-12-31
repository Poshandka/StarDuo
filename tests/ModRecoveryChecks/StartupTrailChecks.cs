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
