#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using System.Reflection;
using StarDuo.ModRuntime;
using StardewValley;
using StardewValley.Locations;

// Only the signed-off debris bounce site calls this gate. Leave at least
// one transient per simulation tick, even when several ticks share a draw.
internal sealed class DebrisAudio
{
    private readonly int thread = Environment.CurrentManagedThreadId;
    private static readonly long separation = Math.Max(1, Stopwatch.Frequency / 80);
    private WeakReference<GameLocation>? last;
    private WeakReference<ISoundBank>? inspected;
    private bool forwards;
    private int tick;
    private long started;

    internal bool Allow(object value)
    {
        if (Environment.CurrentManagedThreadId != thread) return true;
        if (value is not GameLocation map ||
            (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert)) ||
            map.debris.Count < 64 || !ReferenceEquals(Game1.currentLocation, map) ||
            Game1.multiplayerMode != 0 || Game1.IsMultiplayer)
        {
            DebrisCapacity.SkipNative(DebrisCapacity.Skip.BounceContext);
            return true;
        }
        if (Game1.sounds?.GetType() != typeof(StardewValley.Audio.SoundsHelper) ||
            !KnownBank(Game1.soundBank))
        {
            DebrisCapacity.SkipNative(DebrisCapacity.Skip.BounceBank);
            return true;
        }
        return Begin(map, Game1.ticks, Stopwatch.GetTimestamp());
    }

    // SAAT.API 1.1.3-unofficial.1-p1xel8ted forwards GetCue(name) to a
    // readonly ISoundBank. Inspect once per actual wrapper. Do not assume
    // another build, nested wrapper or similarly named implementation is safe.
    private static readonly Guid saat = new("39638b34-da45-4020-83f5-45d48c5f8318");
    internal bool KnownBank(ISoundBank? bank)
    {
        if (bank == null) return false;
        var type = bank.GetType();
        if (type == typeof(SoundBankWrapper)) return true;
        if (inspected == null) inspected = new(bank);
        else if (inspected.TryGetTarget(out var previous) && ReferenceEquals(bank, previous)) return forwards;
        else inspected.SetTarget(bank);
        forwards = false;
        if (type.FullName != "SAAT.API.SAATSoundBankWrapper" || type.Module.ModuleVersionId != saat) return false;
        var inner = type.GetField("sdvSoundBankWrapper", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        return forwards = inner is { IsInitOnly: true } && inner.FieldType == typeof(ISoundBank) &&
            inner.GetValue(bank)?.GetType() == typeof(SoundBankWrapper);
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
