#if PRECOMPILED_PC_CORE
using System.Reflection;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Network;

internal static class DebrisBounds
{
    private static readonly Func<NetPosition, bool>? idle = typeof(NetPosition).BaseType?
        .GetMethod("__StarDuo_IdlePosition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)?
        .CreateDelegate<Func<NetPosition, bool>>();

    internal static int Check(object value, object location)
    {
        if (idle == null || location is not GameLocation map || map.debris.Count < 64
            || (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert))
            || value is not Chunk chunk || chunk.GetType() != typeof(Chunk)
            || chunk.position.Field.GetType() != typeof(Netcode.NetVector2)
            || Game1.IsMultiplayer || Game1.HostPaused || !idle(chunk.position))
            return -1;

        // NetPosition.Get and its base getter poll/cancel interpolation on pause.
        // With the live host, local pause flag and queue checked, both read Field.Get.
        // Take that exact value only for this expression, after extrapolation.
        var point = chunk.position.Field.Get();
        return point.X < -128f || point.Y < -64f || point.X >= map.map.DisplayWidth + 64
            || point.Y >= map.map.DisplayHeight + 64 ? 1 : 0;
    }
}
#endif
