// The loader owns the destination. The clock only interpolates hops that have
// already been earned. The finite path can run on the compositor during Entry.
internal sealed class LoadingMotion(bool pond)
{
    internal readonly record struct Frame(double Step, double X, double Y, int Pose, int Percent);
    private readonly record struct Hop(double Start, double Air)
    {
        internal double Takeoff => Start + Air * .25;
        internal double Land => Takeoff + Air;
    }

    private readonly Hop[] hops = new Hop[pond ? 12 : 16];
    internal int Target { get; private set; }
    internal int Count => hops.Length;
    internal double End => Target == 0 ? 0 : hops[Target - 1].Land;
    internal double Landed(int index) => hops[index - 1].Land;
    internal double Left(int index) => hops[index].Takeoff;

    internal bool Advance(int next, double now)
    {
        next = Math.Min(next, Count);
        if (next <= Target) return false;

        // Never restart the squat or interrupt an airborne pose. Only shorten
        // future hops when several notifications arrive in a single run loop.
        int first = Target;
        while (first > 0 && hops[first - 1].Start >= now) --first;
        int pending = next - first;
        double air = Math.Clamp(1.05 / pending, .15, pond ? .36 : .30);
        double pause = pending == 1 ? (pond ? .23 : .105) : .04;
        double start = first == 0 ? now : Math.Max(now, hops[first - 1].Land + pause);
        for (int i = first; i < next; ++i)
        {
            hops[i] = new(start, air);
            start = hops[i].Land + pause;
        }
        Target = next;
        return true;
    }

    private double Ground(int i) => pond ? 184 : 178 + Math.Round(10 * Math.Sin(i * Math.PI / Count));

    internal Frame At(double time)
    {
        int i = 0;
        while (i < Target && time >= hops[i].Land) ++i;
        double step = i, y = Ground(i);
        double age = i == 0 ? 1 : time - hops[i - 1].Land;
        int pose = age switch
        {
            < .024 => 7,
            < .08 when i % 5 == 3 => 9,
            < .09 => 7,
            < .15 => 8,
            _ => 0
        };
        if (i < Target && time >= hops[i].Start)
        {
            Hop hop = hops[i];
            double u = Math.Clamp((time - hop.Takeoff) / hop.Air, 0, 1);
            step += .79 * u + .21 * u * u * (3 - 2 * u);
            y += (Ground(i + 1) - y) * u - (pond ? 4.15 : 3.15) * 4 * u * (1 - u);
            pose = u == 0 ? 3 : u < .23 ? 4 : u < .77 ? 5 : 6;
        }
        // This is the percentage of the visible route. It never estimates
        // elapsed/remaining time or publishes completion before the first draw.
        int percent = i == Count ? 100 : Math.Min(99, (int)Math.Round(100 * step / Count));
        return new(step, pond ? 224 + 16 * step : 232 + 11 * step, y, pose, percent);
    }
}
