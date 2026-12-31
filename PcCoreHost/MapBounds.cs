#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.Locations;

// Keep references only while the backup for this load is in flight.
internal sealed class MapBounds(MapBounds? beforeBackup = null)
{
    internal readonly List<(GameLocation Location, Building Building, bool House)> Structures = [];
    internal readonly List<(GameLocation Location, Character Actor, Vector2 Position)> Actors = [];
    internal int Total => Farmhouses + Characters + Buildings;
    internal bool CanMove => Structures.Count > 0 || Actors.Count > 0;
    internal sealed record Example(string? Location, string? Subject, long X, long Y, int Width, int Height);
    internal int Farmhouses { get; private set; }
    internal int Characters { get; private set; }
    internal int Buildings { get; private set; }
    internal Example? House { get; private set; }
    internal Example? Person { get; private set; }
    internal Example? Structure { get; private set; }
    internal int Skipped { get; private set; }

    private readonly record struct Grid(int Width, int Height)
    {
        // Match isTileOnMap without invoking the Map getter, which can reload a deferred asset.
        internal static Grid? Read(GameLocation location)
        {
            if (location.map?.Layers is not { Count: > 0 } layers ||
                layers[0] is not { LayerWidth: > 0, LayerHeight: > 0 } layer) return null;
            return new(layer.LayerWidth, layer.LayerHeight);
        }

        internal bool Outside(long x, long y) => x < 0 || y < 0 || x >= Width || y >= Height;

        // Report an actual out-of-bounds tile, even if the origin is inside.
        internal (long X, long Y)? Crossing(long x, long y, int width, int height)
        {
            if (Outside(x, y)) return (x, y);
            if (x + width > Width) return (x + width - 1, y);
            if (y + height > Height) return (x, y + height - 1);
            return null;
        }
    }

    internal void CheckFarmer(Farmer player, GameLocation location)
    {
        try
        {
            if (Grid.Read(location) is { } grid) CheckCharacter(player, location, grid);
        }
        catch (Exception) { Skipped++; }
    }

    internal static Point StandingTile(Character actor)
    {
        // TilePoint truncates negative pixels towards zero. The standing point
        // is the game's anchor, even when a sprite extends beyond the map.
        var feet = actor.StandingPixel;
        return new((int)Math.Floor(feet.X / (double)Game1.tileSize),
            (int)Math.Floor(feet.Y / (double)Game1.tileSize));
    }

    // Only called for a villager outside the map. Events and path controllers
    // can claim an NPC without changing its Home or setting IsInvisible.
    internal static bool IsScripted(NPC npc, GameLocation location, Point tile)
    {
        if (npc.IsInvisible || npc.EventActor || npc.daysUntilNotInvisible > 0 ||
            npc.controller != null || npc.temporaryController != null || npc.isMovingOnPathFindPath.Value)
            return true;
        if (npc is Child) return false;

        bool Here(string? name) => !string.IsNullOrEmpty(name) &&
            (name == location.Name || name == location.NameOrUniqueName);
        bool MatchesHome() => npc.GetData() is { } data &&
            NPC.ReadNpcHomeData(data, location, out var map, out var home, out _) && home == tile && Here(map);
        if (tile.X < 0 || tile.Y < 0)
        {
            // Scripts stage actors on a negative diagonal or a distant row or
            // column. A few pixels beyond the top-left corner isn't a staged tile.
            if (tile.X <= -10 || tile.Y <= -10 ||
                (tile.X == tile.Y && npc.Position.X <= -Game1.tileSize && npc.Position.Y <= -Game1.tileSize))
                return true;

            // Read already-resolved destinations only. Parsing schedules here can
            // update the NPC or force deferred locations to load.
            if (npc.DirectionsToNewLocation is { } route && route.targetTile == tile && Here(route.targetLocationName))
                return true;
            if (npc.Schedule is { } schedule)
                foreach (var stop in schedule.Values)
                    if (stop != null && stop.targetTile == tile && Here(stop.targetLocationName)) return true;
            return MatchesHome();
        }

        // Events also use (200,200) or (2000,15). Preserve ordinary edge
        // overruns and explicit positive homes stranded by a smaller map.
        var layer = location.map.Layers[0];
        return (Distant(tile.X, layer.LayerWidth) || Distant(tile.Y, layer.LayerHeight)) && !MatchesHome();
        static bool Distant(int coordinate, int size) => coordinate >= 200 && (long)coordinate - size >= 10;
    }

    internal bool ChangedPosition(GameLocation location, Character actor) =>
        actor is NPC && Actors.Any(previous => previous.Location == location && previous.Actor == actor &&
            previous.Position != actor.Position);

    private void CheckCharacter(Character actor, GameLocation location, Grid grid)
    {
        var tile = StandingTile(actor);
        int x = tile.X, y = tile.Y;
        if (!grid.Outside(x, y)) return;
        if (actor is NPC npc && (IsScripted(npc, location, tile) ||
            beforeBackup?.ChangedPosition(location, npc) == true)) return;
        Actors.Add((location, actor, actor.Position));
        Characters++;
        Person ??= new(location.Name, actor is Farmer ? null : actor.Name, x, y, grid.Width, grid.Height);
    }

    internal void CheckLocation(GameLocation location)
    {
        if (Grid.Read(location) is not { } grid) return;
        bool hasHouse = false;
        foreach (var building in location.buildings)
        {
            if (building == null || building.isMoving) continue;
            try
            {
                bool house = string.Equals(building.buildingType.Value, "Farmhouse", StringComparison.OrdinalIgnoreCase)
                    || building.GetIndoorsName() == "FarmHouse";
                hasHouse |= house;
                if (Outside(building, grid, house) is not { } tile) continue;
                Structures.Add((location, building, house));
                if (house)
                    ReportHouse(location, grid, tile.X, tile.Y);
                else
                {
                    Buildings++;
                    Structure ??= new(location.Name, building.buildingType.Value, tile.X, tile.Y, grid.Width, grid.Height);
                }
            }
            catch (Exception) { Skipped++; } // A modded building must not hide the rest of the map.
        }

        // Custom maps can supply an entrance independently of a building.
        // A relocated main house takes precedence over the starting map property.
        if (location is Farm && !hasHouse && location.Name == "Farm" ||
            location is FarmHouse && location.Name == "FarmHouse")
        {
            try { CheckEntry(location, grid); }
            catch (Exception) { Skipped++; }
        }

        foreach (var npc in location.characters)
        {
            try
            {
                if (npc == null || npc.IsInvisible || !(npc.IsVillager || npc is Child)) continue;
                // Reading currentLocation can resolve a pending NetLocationRef and load a map.
                CheckCharacter(npc, location, grid);
            }
            catch (Exception) { Skipped++; }
        }
    }

    private static (long X, long Y)? Outside(Building building, Grid grid, bool house)
    {
        long x = building.tileX.Value, y = building.tileY.Value;
        int width = building.tilesWide.Value, height = building.tilesHigh.Value;
        if (grid.Crossing(x, y, width, height) is { } tile) return tile;
        if (house)
        {
            // GetMainFarmHouseEntry lands one tile below the human door.
            var door = building.humanDoor.Value;
            if (door.X >= 0 && door.Y >= 0 && grid.Outside(x + door.X, y + door.Y + 1))
                return (x + door.X, y + door.Y + 1);
        }
        foreach (var extra in building.GetAdditionalPlacementTiles())
        {
            var area = extra.TileArea;
            if (area.Width > 0 && area.Height > 0 &&
                grid.Crossing(x + area.X, y + area.Y, area.Width, area.Height) is { } extraTile)
                return extraTile;
        }
        return null;
    }

    private void CheckEntry(GameLocation location, Grid grid)
    {
        // Mirror the supported 1.6.15 entry defaults. The game getters can refresh
        // the map and cache the result, even when called from a diagnostic.
        string key = location is Farm ? "FarmHouseEntry" : "EntryLocation";
        int x, y;
        if (location.map.Properties.TryGetValue(key, out var property))
        {
            var parts = property?.ToString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts is not { Length: 2 } || !int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y)) return;
        }
        else if (location is FarmHouse home)
        {
            switch (home.upgradeLevel)
            {
                case 0: (x, y) = (3, 11); break;
                case 1: (x, y) = (9, 11); break;
                case 2 or 3: (x, y) = (27, 30); break;
                default: return;
            }
        }
        else (x, y) = (64, 15);
        if (grid.Outside(x, y)) ReportHouse(location, grid, x, y);
    }

    private void ReportHouse(GameLocation location, Grid grid, long x, long y)
    {
        Farmhouses++;
        House ??= new(location.Name, null, x, y, grid.Width, grid.Height);
    }
}
#endif
