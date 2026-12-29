#if PRECOMPILED_PC_CORE
using StardewValley;
using StardewValley.GameData.Locations;

// AOT path for the pure prefix of WaterFish 0.4.2's candidate loop. Leave
// ordering lazy: each pass must re-read the data and consume exactly the same
// random keys, even for fish excluded by area, season or inheritance.
internal static class WaterFishCandidates
{
    internal static object Select(object source, bool inherited, string? area, int season)
        => ((IEnumerable<SpawnFishData>)source)
            .OrderBy(static spawn => spawn.Precedence)
            .ThenBy(static _ => Game1.random.Next())
            .Where(spawn => (!inherited || spawn.CanBeInherited)
                && (spawn.FishAreaId == null || area == spawn.FishAreaId)
                && (!spawn.Season.HasValue || spawn.Season == (Season)season));
}
#endif
