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
