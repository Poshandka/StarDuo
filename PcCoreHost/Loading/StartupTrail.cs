using StarDuo.ModLibrary;

// The landscape represents discrete stages, independent of elapsed time.
// Only finished work advances a section. Never show a made-up global percentage.
internal sealed class StartupTrail(bool pond)
{
    internal int Length { get; } = pond ? 12 : 16;
    internal int Position { get; private set; }
    internal int Count { get; private set; }
    internal int Total { get; private set; }
    private string? stage;
    private bool active;

    private void Reach(double part) =>
        Position = Math.Max(Position, (int)Math.Floor(Length * Math.Clamp(part, 0, 1)));

    internal void Files(double completed)
    {
        if (double.IsFinite(completed)) Reach(Math.Clamp(completed, 0, 1) / 8);
    }

    internal void Activated() => Reach(1d / 8);
    internal void Verified() => Reach(3d / 16);
    internal void CoreLoaded(bool withMods) => Reach(withMods ? .25 : .5);
    internal void Initialized() => Reach(.875);
    internal void FirstDraw() => Reach(1);

    // Freeze each denominator when the corresponding SMAPI loop starts.
    // Content packs have no Entry, and a failed assembly still consumed its slot.
    internal void Begin(string next, ModLoadResult[] mods)
    {
        active = true;
        if (stage == next) return;
        stage = next;
        Total = next switch
        {
            "assembly" => mods.Count(mod => mod.State == "found"),
            "entry" => mods.Count(mod => mod.State == "assembly-loaded"),
            _ => 0
        };
        Count = 0;
        if (stage == "entry") Reach(.5);
        if (stage == "launched") Initialized();
    }

    internal void End(string completed)
    {
        if (!active || stage != completed) return;
        active = false;
        ++Count;
        if (stage == "launched")
        {
            // Multiple callbacks may belong to one mod. Their total isn't known.
            Reach(15d / 16);
            return;
        }
        if (Total <= 0) return;
        double fraction = Math.Min(1, (double)Count / Total);
        if (stage == "assembly") Reach(.25 + fraction * .25);
        if (stage == "entry") Reach(.5 + fraction * .3125);
    }
}
