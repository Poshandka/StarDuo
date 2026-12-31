using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using xTile;
using xTile.Layers;
using xTile.Tiles;

internal static class CharacterChecks
{
    private sealed class BrokenMovement : NPC
    {
        public override void Halt() => throw new InvalidOperationException("Movement callback failed");
    }

    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }

        var map = new Map();
        var back = new Layer("Back", map, new(12, 1), new(64, 64));
        var walls = new Layer("Buildings", map, new(12, 1), new(64, 64));
        map.AddLayer(back);
        map.AddLayer(walls);
        var sheet = new TileSheet("Test", map, "Test", new(1, 1), new(16, 16));
        map.AddTileSheet(sheet);
        for (int x = 1; x < 12; x++) back.Tiles[x, 0] = new StaticTile(back, sheet, BlendMode.Alpha, 0);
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
