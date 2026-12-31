using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.GameData.Characters;
using xTile;
using xTile.Layers;
using xTile.Tiles;

internal static class CharacterChecks
{
    private sealed class BrokenMovement : NPC
    {
        public override void Halt() => throw new InvalidOperationException("Movement callback failed");
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void CheckHiddenHomes(Map map)
    {
        var guild = new GameLocation { Map = map };
        guild.name.Value = "AdventureGuild";
        MapBounds Scan()
        {
            var bounds = new MapBounds();
            bounds.CheckLocation(guild);
            Check(bounds.Skipped == 0, "An exception masked a character finding");
            return bounds;
        }

        // SVE parks the original Marlon off-map without setting IsInvisible.
        var marlon = new NPC { Name = "Marlon", Sprite = new AnimatedSprite(), Position = new(-50 * 64, -50 * 64) };
        var other = new NPC { Name = "ModResident", Sprite = new AnimatedSprite(), Position = new(-8 * 64, -3 * 64) };
        guild.characters.Add(marlon);
        guild.characters.Add(other);
        var original = Game1.characterData;
        try
        {
            var home = new CharacterHomeData { Location = guild.Name, Tile = new(-8, -3) };
            Game1.characterData = new Dictionary<string, CharacterData>
            {
                [marlon.Name] = new()
                {
                    Calendar = CalendarBehavior.HiddenAlways, SocialTab = SocialTabBehavior.HiddenAlways,
                    CanSocialize = "false", CanReceiveGifts = false,
                    Home = [new() { Location = guild.Name, Tile = new(-50, -50) }]
                },
                [other.Name] = new() { Home = [home] }
            };
            Check(Scan() is { Total: 0, CanMove: false }, "Reported an intentionally hidden NPC");
            Check(!MapCharacterRepair.TryMove(guild, marlon) && !MapCharacterRepair.TryMove(guild, other),
                "Direct repair moved an intentionally hidden NPC");

            home.Location = "Town";
            var offered = Scan();
            Check(offered.Characters == 1 && offered.Actors.Single().Actor == other, "Home on another map masked an NPC");
            home.Location = guild.Name; // Content changed during backup.
            Check(MapRepair.Apply(offered, Scan()) == 0 && MapBounds.StandingTile(other) == home.Tile,
                "Moved a resident hidden during backup");

            Game1.characterData[other.Name].Home.Insert(0, new() { Location = guild.Name, Tile = new(4, 0) });
            Check(Scan().Characters == 1, "Inactive fallback home masked a real overrun");
            Game1.characterData[other.Name].Home.RemoveAt(0);
            other.Position += new Vector2(64, 0);
            Check(Scan().Characters == 1 && MapCharacterRepair.TryMove(guild, other), "Ignored a different negative tile");
            home.Tile = new(12, 0);
            other.Position = home.Tile.ToVector2() * 64;
            Check(Scan().Characters == 1 && MapCharacterRepair.TryMove(guild, other), "A smaller map stranded a resident");

            var child = new Child { Name = marlon.Name, Position = marlon.Position, Sprite = new AnimatedSprite() };
            guild.characters.Add(child);
            Check(Scan().Actors.Single().Actor == child && MapCharacterRepair.TryMove(guild, child),
                "A child inherited a hidden NPC's home");
        }
        finally { Game1.characterData = original; }
    }

    private static void CheckScriptedResidents(Map map)
    {
        var room = new GameLocation { Map = map };
        room.name.Value = "ScriptRoom";
        var npc = new NPC { Name = "ScriptOnly", Sprite = new AnimatedSprite() };
        room.characters.Add(npc);
        MapBounds Scan(MapBounds? previous = null)
        {
            var bounds = new MapBounds(previous);
            bounds.CheckLocation(room);
            Check(bounds.Skipped == 0, "An exception masked a scripted NPC");
            return bounds;
        }

        void Protected(string reason)
        {
            var position = npc.Position;
            var controller = npc.controller;
            var temporary = npc.temporaryController;
            bool moving = npc.isMovingOnPathFindPath.Value;
            Check(Scan() is { Total: 0, CanMove: false }, $"Reported {reason}");
            Check(!MapCharacterRepair.TryMove(room, npc) && npc.Position == position &&
                npc.controller == controller && npc.temporaryController == temporary &&
                npc.isMovingOnPathFindPath.Value == moving, $"Disturbed {reason}");
        }

        void Rescue(string reason)
        {
            Check(Scan().Actors.Single().Actor == npc && MapCharacterRepair.TryMove(room, npc) &&
                Scan().Total == 0, $"Failed to rescue {reason}");
        }

        // Scripts can park an ordinary villager with no Home or visibility flag.
        foreach (Point tile in new Point[] { new(-1, -1), new(-2, -2), new(-50, -50), new(-100, 23),
            new(-2000, 15), new(1000, -1000), new(2000, 15), new(200, 200) })
        {
            npc.Position = tile.ToVector2() * Game1.tileSize;
            Protected($"scripted parking at {tile}");
        }

        npc.Position = new(-33, -33);
        Rescue("a one-pixel corner overrun");

        // A one-pixel overrun is repairable unless a script controls the NPC.
        npc.Position = new(-33, 0);
        npc.EventActor = true;
        Protected("an event actor");
        npc.EventActor = false;
        npc.daysUntilNotInvisible = 2;
        Protected("temporary invisibility");
        npc.daysUntilNotInvisible = 0;
        npc.controller = new(new Stack<Point>(), npc, room);
        Protected("an active controller");
        npc.controller = null;
        npc.temporaryController = new(new Stack<Point>(), npc, room);
        Protected("a temporary controller");
        npc.temporaryController = null;
        npc.isMovingOnPathFindPath.Value = true;
        Protected("an active path");
        npc.isMovingOnPathFindPath.Value = false;
        npc.DirectionsToNewLocation = new(new Stack<Point>(), 2, null, null, room.Name, new(-1, 0));
        Protected("a matching negative schedule destination");
        npc.DirectionsToNewLocation = new(new Stack<Point>(), 2, null, null, "Town", new(-1, 0));
        Rescue("an actor whose schedule targets another location");
        npc.DirectionsToNewLocation = null;

        npc.Position = new(-33, 0);
        var offered = Scan();
        Check(offered.Characters == 1, "A normal overrun was ignored");
        npc.Position += new Vector2(-1, 0); // Still outside, still on the same tile.
        var shifted = npc.Position;
        Check(Scan(offered).Total == 0 && MapRepair.Apply(offered, Scan()) == 0 && npc.Position == shifted,
            "Overwrote a script move during backup");
        var refreshed = Scan();
        npc.EventActor = true;
        Check(Scan(refreshed).Total == 0 && MapRepair.Apply(refreshed, refreshed) == 0 && npc.Position == shifted,
            "Moved an NPC claimed by an event after the last scan");
        npc.EventActor = false;
        Rescue("a released villager just outside the map");

        var original = Game1.characterData;
        try
        {
            var tile = new Point(200, 200);
            Game1.characterData = new Dictionary<string, CharacterData>
            {
                [npc.Name] = new() { Home = [new() { Location = room.Name, Tile = tile }] }
            };
            npc.Position = tile.ToVector2() * Game1.tileSize;
            Rescue("a positive home on a formerly larger map");
        }
        finally { Game1.characterData = original; }

        var child = new Child { Name = "Child", Sprite = new AnimatedSprite(), Position = new(-128, -128) };
        room.characters.Add(child);
        Check(Scan().Actors.Single().Actor == child && MapCharacterRepair.TryMove(room, child),
            "An unclaimed child was mistaken for a parked villager");
    }

    internal static void Run()
    {
        var map = new Map();
        var back = new Layer("Back", map, new(12, 1), new(64, 64));
        var walls = new Layer("Buildings", map, new(12, 1), new(64, 64));
        map.AddLayer(back);
        map.AddLayer(walls);
        var sheet = new TileSheet("Test", map, "Test", new(1, 1), new(16, 16));
        map.AddTileSheet(sheet);
        for (int x = 1; x < 12; x++) back.Tiles[x, 0] = new StaticTile(back, sheet, BlendMode.Alpha, 0);
        CheckHiddenHomes(map);
        CheckScriptedResidents(map);
        var room = new GameLocation { Map = map };
        room.name.Value = "TestRoom";
        back.Tiles[1, 0].Properties["Water"] = "T";
        walls.Tiles[2, 0] = new StaticTile(walls, sheet, BlendMode.Alpha, 0);
        room.warps.Add(new Warp(3, 0, "Town", 2, 3, false));
        room.doors.Add(new Point(4, 0), "Door");
        back.Tiles[5, 0].Properties["TouchAction"] = "Warp Town 1 1";
        var building = new Building();
        building.tileX.Value = 6;
        building.tileY.Value = 0;
        building.tilesWide.Value = building.tilesHigh.Value = 1;
        room.buildings.Add(building);
        var other = new NPC { Name = "Other", Position = new(7 * 64, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(other);
        room.objects.Add(new(8, 0), new StardewValley.Object());
        var npc = new NPC { Name = "Sam", Position = new(-128, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(npc);
        Check(MapCharacterRepair.TryMove(room, npc) && npc.TilePoint == new Point(9, 0), "Not the nearest safe NPC tile");
        Check(!MapCharacterRepair.TryMove(room, npc) && npc.lastPosition == npc.Position, "Moved an in-bounds NPC");
        Check(room.objects.Count() == 1 && other.TilePoint.X == 7 && building.tileX.Value == 6, "Collateral changes");
        var child = new Child { Name = "Test", Position = new(-128, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(child);
        Check(MapCharacterRepair.TryMove(room, child) && child.TilePoint == new Point(10, 0), "Child overlapped NPC");
        var hidden = new NPC { Name = "Hidden", IsInvisible = true, Position = new(-128, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(hidden);
        Check(!MapCharacterRepair.TryMove(room, hidden), "Moved a hidden NPC");
        var horse = new Horse { Position = new(-128, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(horse);
        Check(!MapCharacterRepair.TryMove(room, horse), "Moved a non-villager");

        back.Tiles[0, 0] = new StaticTile(back, sheet, BlendMode.Alpha, 0);
        var edge = new NPC { Name = "Edge", Position = new(-33, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(edge);
        Check(MapCharacterRepair.TryMove(room, edge) && edge.StandingPixel == new Point(32, 32),
            "Old bounding box blocked repair of a one-pixel overrun");

        var broken = new BrokenMovement { Name = "Broken", Position = new(13 * 64, 0), Sprite = new AnimatedSprite() };
        room.characters.Add(broken);
        bool failed = false;
        try { MapCharacterRepair.TryMove(room, broken); }
        catch (InvalidOperationException e) when (e.Message == "Movement callback failed") { failed = true; }
        Check(failed && broken.Position == new Vector2(13 * 64, 0), "Failed movement left a character moved");

        var player = Game1.player;
        var here = Game1.currentLocation;
        var before = player.Position;
        var previous = player.currentLocation;
        try
        {
            player.Position = new(14 * 64, 0);
            Check(!MapCharacterRepair.TryMove(room, player), "Player moved to another map");
            Game1.game1.instanceGameLocation = room;
            player.currentLocation = room;
            player.lerpPosition = 0.25f;
            player.xVelocity = 5;
            Check(MapCharacterRepair.TryMove(room, player) && player.TilePoint == new Point(11, 0),
                "Player not moved to nearest free tile");
            Check(player.lerpPosition == -1 && player.lastPosition == player.Position && player.xVelocity == 0,
                "Previous movement could undo the repair");
            var stranded = new NPC { Name = "Stranded", Position = new(-128, 0), Sprite = new AnimatedSprite() };
            room.characters.Add(stranded);
            Check(!MapCharacterRepair.TryMove(room, stranded) && stranded.Position == new Vector2(-128, 0),
                "Overlapping the player or moving despite no valid destination");
        }
        finally
        {
            Game1.game1.instanceGameLocation = here;
            player.currentLocation = previous;
            player.Position = before;
        }
    }
}
