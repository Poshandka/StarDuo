#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;

internal static class MapBuildingRepair
{
    // Keep offsets wide until they're known to fit on the destination map.
    private readonly record struct Area(long X, long Y, int Width, int Height, bool PassableOnly = false);

    private static IEnumerable<Area> Areas(Building building, long x, long y)
    {
        yield return new(x, y, building.tilesWide.Value, building.tilesHigh.Value);
        foreach (var extra in building.GetAdditionalPlacementTiles())
        {
            var a = extra.TileArea;
            yield return new(x + a.X, y + a.Y, a.Width, a.Height, extra.OnlyNeedsToBePassable);
        }
        var door = building.humanDoor.Value;
        if (door.X >= 0 && door.Y >= 0)
            yield return new(x + door.X, y + door.Y + 1, 1, 1);
    }

    internal static bool TryMove(GameLocation location, Building building, bool house)
    {
        if (Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer ||
            building.isMoving || !location.buildings.Contains(building) ||
            building.daysOfConstructionLeft.Value > 0 || building.daysUntilUpgrade.Value > 0 ||
            location.map?.Layers is not { Count: > 0 } layers || !location.IsBuildableLocation() ||
            location.map.GetLayer("Back") is not { } ground || location.map.GetLayer("Buildings") is not { } walls ||
            building.GetParentLocation() is { } parent && parent != location) return false;

        int width = layers[0].LayerWidth, height = layers[0].LayerHeight;
        int oldX = building.tileX.Value, oldY = building.tileY.Value;
        var footprint = Areas(building, 0, 0).ToArray();
        if (footprint.Any(a => a.Width <= 0 || a.Height <= 0 || a.Width > width || a.Height > height))
            return false;
        if (footprint.All(a => oldX + a.X >= 0 && oldY + a.Y >= 0 &&
            oldX + a.X + a.Width <= width && oldY + a.Y + a.Height <= height)) return false;

        // Exclude only the source building. Other buildings reserve even their
        // passable tiles, additional footprints and exit tiles.
        var occupied = new List<Area>();
        foreach (var other in location.buildings)
            if (other != building)
                occupied.AddRange(Areas(other, other.tileX.Value, other.tileY.Value));
        foreach (var warp in location.warps)
            occupied.Add(new(warp.X, warp.Y, 1, 1));

        var valid = location.GetBuildableRectangle();
        bool loose = location.HasMapPropertyWithValue("LooserBuildRestrictions");
        var checkedCells = new Dictionary<(Point, bool), bool>();

        bool Available(Point p, bool passableOnly)
        {
            if (p.X >= ground.LayerWidth || p.Y >= ground.LayerHeight || p.X >= walls.LayerWidth ||
                p.Y >= walls.LayerHeight || ground.Tiles[p.X, p.Y] == null || location.doors.ContainsKey(p) ||
                valid != Rectangle.Empty && !valid.Contains(p)) return false;
            foreach (var area in occupied)
                if (p.X >= area.X && p.X < area.X + area.Width && p.Y >= area.Y && p.Y < area.Y + area.Height)
                    return false;

            // doesTileHaveProperty hides the ground beneath an existing building.
            // Setting isMoving to see through it would fire movement events even
            // for failed searches, so inspect the covered map tiles directly.
            bool overlap = building.occupiesTile(p.X, p.Y, false);
            string? Property(string key, xTile.Layers.Layer layer)
            {
                if (!overlap) return location.doesTileHaveProperty(p.X, p.Y, key, layer.Id);
                var cell = layer.Tiles[p.X, p.Y];
                if (cell == null) return null;
                return cell.Properties.TryGetValue(key, out var value) ||
                    cell.TileIndexProperties.TryGetValue(key, out value) ? value?.ToString() : null;
            }
            if (overlap && (Property("NoFurniture", ground) != null || Property("Water", ground) != null))
                return false;

            // Vanilla isBuildable checks Buildable/Diggable on Game1.currentLocation,
            // which can still be the farmhouse when repairing the outdoor farm.
            if (!passableOnly)
            {
                var flag = Property("Buildable", ground);
                if (string.Equals(flag, "f", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase)) return false;
                if (!loose && !string.Equals(flag, "t", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) &&
                    Property("Diggable", ground) == null) return false;
            }
            // Both buildStructure and the placement callback can clear terrain,
            // including flooring and grass. Never let them run on occupied tiles.
            var tile = p.ToVector2();
            return !location.objects.ContainsKey(tile) && !location.terrainFeatures.ContainsKey(tile) &&
                Property("TouchAction", ground) == null && Property("Action", walls) == null &&
                location.CanItemBePlacedHere(tile, false, CollisionMask.All & ~CollisionMask.Buildings,
                    CollisionMask.None, useFarmerTile: false, ignorePassablesExactly: false);
        }

        bool Fits(Point origin)
        {
            foreach (var area in footprint)
            {
                long left = origin.X + area.X, top = origin.Y + area.Y;
                if (left < 0 || top < 0 || left + area.Width > width || top + area.Height > height) return false;
                for (int y = (int)top; y < top + area.Height; y++)
                for (int x = (int)left; x < left + area.Width; x++)
                {
                    var cell = new Point(x, y);
                    var key = (cell, area.PassableOnly);
                    if (!checkedCells.TryGetValue(key, out bool available))
                        checkedCells[key] = available = Available(cell, area.PassableOnly);
                    if (!available) return false;
                }
            }
            return building.isThereAnythingtoPreventConstruction(location, origin.ToVector2()) == null;
        }

        var target = MapRepair.Nearest(width - footprint[0].Width + 1, height - footprint[0].Height + 1,
            oldX, oldY, Fits);
        if (target is not { } point || point == new Point(oldX, oldY)) return false;

        var indoors = building.GetIndoors();
        var exits = new List<(Warp Warp, int X, int Y)>();
        if (indoors != null)
            foreach (var warp in indoors.warps)
                if (warp.TargetName == location.NameOrUniqueName)
                    exits.Add((warp, warp.TargetX, warp.TargetY));
        bool moved = false;
        try
        {
            // Reuse the existing instance, including its animals and interior.
            // Fits already checked the correct map without poking any animals.
            if (!location.buildStructure(building, point.ToVector2(), Game1.player, skipSafetyChecks: true) ||
                building.tileX.Value != point.X || building.tileY.Value != point.Y) return false;
            location.OnBuildingMoved(building);
            moved = true;
            return true;
        }
        finally
        {
            if (!moved)
            {
                building.tileX.Value = oldX;
                building.tileY.Value = oldY;
                foreach (var exit in exits)
                {
                    exit.Warp.TargetX = exit.X;
                    exit.Warp.TargetY = exit.Y;
                }
            }
            if (house && location is Farm farm) farm.UnsetFarmhouseValues();
        }
    }
}
#endif
