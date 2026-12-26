#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using StardewValley;
using StardewValley.Locations;

// Only the signed-off debris bounce site calls this gate. Leave at least
// one transient per simulation tick, even when several ticks share a draw.
internal sealed class DebrisAudio
{
    private readonly int thread = Environment.CurrentManagedThreadId;
    private static readonly long separation = Math.Max(1, Stopwatch.Frequency / 80);
    private WeakReference<GameLocation>? last;
    private int tick;
    private long started;

    internal bool Allow(object value)
    {
        if (Environment.CurrentManagedThreadId != thread || value is not GameLocation map ||
            (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert)) ||
            map.debris.Count < 64 || !ReferenceEquals(Game1.currentLocation, map) ||
            Game1.multiplayerMode != 0 || Game1.IsMultiplayer ||
            Game1.sounds?.GetType() != typeof(StardewValley.Audio.SoundsHelper) ||
            Game1.soundBank?.GetType() != typeof(SoundBankWrapper))
            return true;
        return Begin(map, Game1.ticks, Stopwatch.GetTimestamp());
    }

    internal bool Begin(GameLocation map, int step, long now)
    {
        if (last == null) last = new(map);
        else if (!last.TryGetTarget(out var previous) || !ReferenceEquals(map, previous))
            last.SetTarget(map);
        else if (step == tick && now >= started && now - started < separation)
            return false;
        tick = step;
        started = now;
        return true;
    }
}
#endif
