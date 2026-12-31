#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Characters;

internal static class MapCharacterRepair
{
    // A normal farmhouse exit can be on a passable part of the building. Only
    // apply the stricter door/warp clearance rules when choosing a NEW tile.
    private static bool CanStand(GameLocation location, int x, int y)
    {
        if (x < 0 || y < 0 || location.map?.Layers is not { Count: > 0 } layers ||
            x >= layers[0].LayerWidth || y >= layers[0].LayerHeight ||
            location.map.GetLayer("Back") is not { } back || x >= back.LayerWidth || y >= back.LayerHeight ||
            location.map.GetLayer("Buildings") is not { } walls || x >= walls.LayerWidth || y >= walls.LayerHeight ||
            back.Tiles[x, y] is not { } floor || floor.Properties.ContainsKey("Passable") ||
            location.isWaterTile(x, y)) return false;
        return !location.IsTileBlockedBy(new Vector2(x, y), CollisionMask.All & ~CollisionMask.Farmers,
            CollisionMask.All, false);
    }

    // A free square completely enclosed by cliffs or buildings is still a trap.
    private static bool CanLeave(GameLocation location, int x, int y) =>
        CanStand(location, x - 1, y) || CanStand(location, x + 1, y) ||
        CanStand(location, x, y - 1) || CanStand(location, x, y + 1);

    private static readonly Point[] Steps = [new(-1, 0), new(1, 0), new(0, -1), new(0, 1)];

    internal static bool SafeExit(GameLocation location, int x, int y)
    {
        if (!CanStand(location, x, y)) return false;
        foreach (var building in location.buildings)
        {
            // A warp can be nudged back inside the map onto a truncated porch.
            // Neighbouring porch tiles are walkable even if the stairs are gone.
            // Only flood the footprint containing the player, stopping at open ground.
            bool Inside(Point p) => p.X >= building.tileX.Value && p.Y >= building.tileY.Value &&
                (long)p.X - building.tileX.Value < building.tilesWide.Value &&
                (long)p.Y - building.tileY.Value < building.tilesHigh.Value;
            var start = new Point(x, y);
            if (!Inside(start)) continue;
            var visited = new HashSet<Point> { start };
            var queue = new Queue<Point>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var tile))
            {
                foreach (var step in Steps)
                {
                    var next = tile + step;
                    if (!visited.Add(next) || !CanStand(location, next.X, next.Y)) continue;
                    if (!Inside(next)) return true;
                    queue.Enqueue(next);
                }
            }
            return false;
        }
        return CanLeave(location, x, y);
    }

    internal static bool TryMove(GameLocation location, Character actor, bool landing = false)
    {
        if (Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer ||
            location.map?.Layers is not { Count: > 0 } layers ||
            location.map.GetLayer("Back") is not { } ground ||
            location.map.GetLayer("Buildings") is not { } walls) return false;

        if (actor is Farmer farmer)
        {
            if (farmer != Game1.player || location != Game1.currentLocation ||
                farmer.mount != null || farmer.IsSitting() || farmer.UsingTool) return false;
        }
        else if (actor is not NPC npc || npc.IsInvisible || !(npc.IsVillager || npc is Child) ||
                 !location.characters.Contains(npc)) return false;

        // Recheck the live anchor after the backup and any building callbacks.
        int width = layers[0].LayerWidth, height = layers[0].LayerHeight;
        var origin = MapBounds.StandingTile(actor);
        int x = origin.X, y = origin.Y;
        if (x >= 0 && y >= 0 && x < width && y < height &&
            (!landing || actor is not Farmer || SafeExit(location, x, y))) return false;
        if (actor is NPC villager && MapBounds.IsScripted(villager, location, origin)) return false;

        var original = actor.Position;
        var box = actor.GetBoundingBox();
        if (box.Width is <= 0 or > Game1.tileSize || box.Height is <= 0 or > Game1.tileSize) return false;
        bool Available(Point point)
        {
            if (point.X >= ground.LayerWidth || point.Y >= ground.LayerHeight ||
                point.X >= walls.LayerWidth || point.Y >= walls.LayerHeight ||
                ground.Tiles[point.X, point.Y] is not { } floor) return false;
            var tile = point.ToVector2();
            if (floor.Properties.ContainsKey("Passable") || location.isWaterTile(point.X, point.Y) ||
                location.doors.ContainsKey(point) ||
                location.doesTileHaveProperty(point.X, point.Y, "TouchAction", "Back") != null ||
                location.doesTileHaveProperty(point.X, point.Y, "Action", "Buildings") != null) return false;
            foreach (var warp in location.warps)
                if (warp.X == point.X && warp.Y == point.Y) return false;
            foreach (var building in location.buildings)
            {
                long dx = (long)point.X - building.tileX.Value, dy = (long)point.Y - building.tileY.Value;
                var door = building.humanDoor.Value;
                if (door.X >= 0 && door.Y >= 0 && dx == door.X && dy == (long)door.Y + 1) return false;
                foreach (var extra in building.GetAdditionalPlacementTiles())
                {
                    if (extra == null) continue;
                    var area = extra.TileArea;
                    if (dx >= area.X && dx - area.X < area.Width && dy >= area.Y && dy - area.Y < area.Height)
                        return false;
                }
            }

            // A standing point can be outside by one pixel, with the old box still
            // overlapping the nearest valid tile. Exclude only the actor being moved.
            var mask = actor is Farmer ? CollisionMask.All & ~CollisionMask.Farmers : CollisionMask.All;
            var cell = new Rectangle(point.X * Game1.tileSize, point.Y * Game1.tileSize, Game1.tileSize, Game1.tileSize);
            if (actor is NPC && box.Intersects(cell))
            {
                foreach (var other in location.characters)
                    if (other != actor && !other.IsInvisible && other.GetBoundingBox().Intersects(cell)) return false;
                foreach (var animal in location.animals.Values)
                    if (animal.GetBoundingBox().Intersects(cell)) return false;
                mask &= ~CollisionMask.Characters;
            }
            if (location.IsTileBlockedBy(tile, mask, CollisionMask.Flooring, false)) return false;
            return !landing || CanLeave(location, point.X, point.Y);
        }

        if (MapRepair.Nearest(width, height, x, y, Available) is not { } target) return false;
        // Collision lookups can invoke mod code too. Never undo a scripted warp
        // or clear a controller attached while looking for a free tile.
        if (actor is NPC candidate && (actor.Position != original || !location.characters.Contains(candidate) ||
            MapBounds.IsScripted(candidate, location, origin))) return false;
        bool placed = false;
        try
        {
            actor.setTileLocation(target.ToVector2());
            if (actor.TilePoint != target) return false;
            actor.Halt();
            actor.controller = null;
            actor.xVelocity = actor.yVelocity = 0;
            if (actor is Farmer player)
            {
                player.lerpPosition = -1;
                player.lastPosition = player.Position;
                Game1.forceSnapOnNextViewportUpdate = true;
            }
            else if (actor is NPC resident)
            {
                resident.temporaryController = null;
                resident.isMovingOnPathFindPath.Value = false;
                resident.IsWalkingInSquare = false;
                resident.lastPosition = resident.Position;
            }
            placed = true;
            return true;
        }
        finally
        {
            if (!placed) actor.Position = original;
        }
    }
}
#endif
