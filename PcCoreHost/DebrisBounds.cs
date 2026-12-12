#if PRECOMPILED_PC_CORE
using System.Reflection;
using StarDuo.ModRuntime;
using Skip = StarDuo.ModRuntime.DebrisCapacity.Skip;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Network;

internal static class DebrisBounds
{
    private static readonly Func<NetPosition, bool>? idle = typeof(NetPosition).BaseType?
        .GetMethod("__StarDuo_IdlePosition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)?
        .CreateDelegate<Func<NetPosition, bool>>();

    internal static bool CanReusePosition(Chunk chunk) =>
        idle != null && chunk.GetType() == typeof(Chunk) && chunk.position.Field.GetType() == typeof(Netcode.NetVector2)
        && !Game1.HostPaused && idle(chunk.position);

    internal static bool TryGetRestingTile(object debris, object value, object location, out int x, out int y)
    {
        static bool Miss(Skip cause) { DebrisCapacity.SkipNative(cause); return false; }
        x = y = 0;
        if (value is not Chunk chunk || chunk.bounces <= 2 || chunk.GetType() != typeof(Chunk)
            || debris is not Debris drop || drop.GetType() != typeof(Debris) || drop.movingFinalYLevel)
            return Miss(Skip.RestingBounce);
        if (location is not GameLocation map || map.debris.Count < 64
            || (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert))
            || !ReferenceEquals(map, Game1.currentLocation)) return Miss(Skip.RestingMap);
        if (Game1.IsMultiplayer || Game1.HostPaused || idle == null
            || chunk.position?.GetType() != typeof(NetPosition) || chunk.position.Field.GetType() != typeof(Netcode.NetVector2)
            || !idle(chunk.position)) return Miss(Skip.RestingNetwork);
        if (drop.debrisType.Value is not (Debris.DebrisType.OBJECT or Debris.DebrisType.RESOURCE)
            || (drop.item is { } item && item.GetType() != typeof(StardewValley.Object))
            || drop.floppingFish.Value || drop.isSinking.Value) return Miss(Skip.RestingSpecial);
        if (chunk.xVelocity.Value != 0f || chunk.yVelocity.Value != 0f) return Miss(Skip.RestingMotion);

        // In the ordinary non-magnetic branch, both same-value stores are inert
        // and a completed bounce cannot apply gravity or enter the sinking path.
        // Exclude signed zero and non-finite positions. Never retain a point, tile
        // or eligibility result across a native call or a simulation step.
        var point = chunk.position.Field.Get();
        if (!(point.X > 0f && point.X < float.PositiveInfinity && point.Y > 0f && point.Y < float.PositiveInfinity))
            return Miss(Skip.RestingCoordinates);
        x = (int)((point.X + 32f) / 64f);
        y = (int)((point.Y + 32f) / 64f);
        return true;
    }

    internal static int Check(object value, object location)
    {
        if (idle == null || location is not GameLocation map || map.debris.Count < 64
            || (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert)))
        {
            DebrisCapacity.SkipNative(DebrisCapacity.Skip.BoundsMapOrDensity);
            return -1;
        }
        if (value is not Chunk chunk || chunk.GetType() != typeof(Chunk)
            || chunk.position.Field.GetType() != typeof(Netcode.NetVector2)
            || Game1.IsMultiplayer || Game1.HostPaused || !idle(chunk.position))
        {
            DebrisCapacity.SkipNative(DebrisCapacity.Skip.BoundsChunkOrNetwork);
            return -1;
        }

        // NetPosition.Get and its base getter poll/cancel interpolation on pause.
        // With the live host, local pause flag and queue checked, both read Field.Get.
        // Take that exact value only for this expression, after extrapolation.
        var point = chunk.position.Field.Get();
        return point.X < -128f || point.Y < -64f || point.X >= map.map.DisplayWidth + 64
            || point.Y >= map.map.DisplayHeight + 64 ? 1 : 0;
    }
}
#endif
