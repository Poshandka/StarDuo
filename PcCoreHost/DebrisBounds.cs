#if PRECOMPILED_PC_CORE
using System.Reflection;
using Netcode;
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

    private delegate Chunk? SlotReader(NetObjectShrinkList<Chunk> chunks);
    private static readonly SlotReader? only =
        typeof(Debris).GetMethod("__StarDuo_ReadSingleChunk",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)?
            .CreateDelegate<SlotReader>();

    // The physical array must have exactly one entry. Even a sparse list
    // with only one live chunk keeps the stock null-skipping enumeration.
    internal static bool TryCentre(object debris, out float x, out float y)
    {
        x = y = 0;
        if (only == null || debris is not Debris drop || drop.GetType() != typeof(Debris) ||
            Game1.multiplayerMode != 0 || Game1.IsMultiplayer ||
            drop.Chunks is not { } chunks || chunks.GetType() != typeof(NetObjectShrinkList<Chunk>) ||
            only(chunks) is not { } c || c.position is null ||
            c.position.GetType() != typeof(NetPosition) || !CanReusePosition(c))
            return false;
        // At rest or in flight this is the current (possibly interpolated)
        // value, never its target. Get() would otherwise poll a pending event.
        var live = c.position.Field.Get();
        if (!float.IsFinite(live.X) || !float.IsFinite(live.Y)) return false;
        x = 0f + live.X;
        y = 0f + live.Y;
        return true;
    }

    internal static bool CanReusePosition(Chunk chunk) =>
        idle != null && chunk.GetType() == typeof(Chunk) && chunk.position.Field.GetType() == typeof(Netcode.NetVector2)
        && !Game1.HostPaused && idle(chunk.position);

    internal static bool TryGetRestingTile(object debris, object value, object location, out int x, out int y, bool inspect, out bool clear)
    {
        clear = false;
        static bool Miss(Skip cause) { DebrisCapacity.SkipNative(cause); return false; }
        x = y = 0;
        if (value is not Chunk chunk || chunk.bounces <= 2 || chunk.GetType() != typeof(Chunk)
            || debris is not Debris drop || drop.GetType() != typeof(Debris) || drop.movingFinalYLevel)
            return Miss(Skip.RestingBounce);
        if (location is not GameLocation map || map.debris.Count < 64
            || (map.GetType() != typeof(MineShaft) && map.GetType() != typeof(Desert))
            || !ReferenceEquals(map, Game1.currentLocation)) return Miss(Skip.RestingMap);
        if (Game1.IsMultiplayer || Game1.HostPaused || idle == null
            || chunk.position is null || chunk.position.GetType() != typeof(NetPosition)
            || chunk.position.Field.GetType() != typeof(Netcode.NetVector2)
            || !idle(chunk.position)) return Miss(Skip.RestingNetwork);
        if (drop.debrisType.Value is not (Debris.DebrisType.OBJECT or Debris.DebrisType.RESOURCE)
            || (drop.item is { } item && item.GetType() != typeof(StardewValley.Object))
            || drop.floppingFish.Value || drop.isSinking.Value) return Miss(Skip.RestingSpecial);
        float vx = chunk.xVelocity.Value, vy = chunk.yVelocity.Value;
        if (vx != 0f || vy != 0f) return Miss(Skip.RestingMotion);

        // In the ordinary non-magnetic branch, both same-value stores are inert
        // and a completed bounce cannot apply gravity or enter the sinking path.
        // Exclude signed zero and non-finite positions. Never retain a point, tile
        // or eligibility result across a native call or a simulation step.
        var point = chunk.position.Field.Get();
        if (!(point.X > 0f && point.X < float.PositiveInfinity && point.Y > 0f && point.Y < float.PositiveInfinity))
            return Miss(Skip.RestingCoordinates);
        x = (int)((point.X + 32f) / 64f);
        y = (int)((point.Y + 32f) / 64f);
        // The only shortcut past both collision probes is an open floor with
        // no pending map reload or relevant hooks. No result spans a callback
        // or a tick. Keep any speed writes that can change even a signed zero.
        clear = inspect && chunk.hasPassedRestingLineOnce.GetType() == typeof(Netcode.NetBool)
            && chunk.hasPassedRestingLineOnce.Value
            && chunk.xVelocity.GetType() == typeof(Netcode.NetFloat)
            && chunk.yVelocity.GetType() == typeof(Netcode.NetFloat)
            && BitConverter.SingleToInt32Bits(vx) == 0 && BitConverter.SingleToInt32Bits(vy) == 0
            && IsClear(chunk, map, x, y);
        return true;
    }

    private static bool IsClear(Chunk chunk, GameLocation location, int x, int y)
    {
        var map = location.map;
        if (map == null || map.GetType() != typeof(xTile.Map)) return false;
        if (!chunk.hitWall)
        {
            var buildings = map.GetLayer("Buildings");
            if (buildings == null || buildings.Tiles[x, y] != null) return false;
        }
        return map.GetLayer("Back")?.Tiles[x, y] != null;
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
