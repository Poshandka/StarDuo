using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.TerrainFeatures;
using xTile;
using xTile.Layers;
using xTile.Tiles;

internal static class BuildingChecks
{
    private sealed class TestFarm : Farm
    {
        public bool FailMove;
        public override void updateMap() { }
        public override void OnBuildingMoved(Building building)
        {
            base.OnBuildingMoved(building);
            if (FailMove) throw new InvalidOperationException("Placement callback failed");
        }
    }

    private static TestFarm Lot(int width, int height)
    {
        var map = new Map();
        var back = new Layer("Back", map, new(width, height), new(64, 64));
        map.AddLayer(back);
        map.AddLayer(new Layer("Buildings", map, new(width, height), new(64, 64)));
        var sheet = new TileSheet("Test", map, "Test", new(1, 1), new(16, 16));
        map.AddTileSheet(sheet);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var tile = new StaticTile(back, sheet, BlendMode.Alpha, 0);
            tile.Properties["Buildable"] = "T";
            back.Tiles[x, y] = tile;
        }
        var farm = new TestFarm { Map = map };
        farm.name.Value = "Farm";
        return farm;
    }

    private static Building Place(Farm farm, string type, int x, int y)
    {
        var building = new Building();
        building.buildingType.Value = type;
        building.tileX.Value = x;
        building.tileY.Value = y;
        building.tilesWide.Value = building.tilesHigh.Value = 1;
        building.humanDoor.Value = new Point(-1, -1);
        farm.buildings.Add(building);
        return building;
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    internal static void Run()
    {
        // Game1.currentLocation is still indoors. Placement must inspect the farm.
        var farm = Lot(7, 3);
        var house = Place(farm, "Farmhouse", 6, 1);
        house.tilesWide.Value = house.tilesHigh.Value = 2;
        house.humanDoor.Value = new Point(1, 1);
        var interior = new GameLocation();
        interior.name.Value = "FarmHouse";
        house.indoors.Value = interior;
        var door = new Warp(1, 1, "Farm", 7, 3, false);
        var other = new Warp(1, 2, "Town", 4, 5, false);
        interior.warps.Add(door);
        interior.warps.Add(other);
        Check(farm.GetMainFarmHouseEntry() == new Point(7, 3), "Missing original landing");

        farm.FailMove = true;
        try { MapBuildingRepair.TryMove(farm, house, true); }
        catch (InvalidOperationException e) when (e.Message == "Placement callback failed") { }
        Check(house.tileX.Value == 6 && house.tileY.Value == 1 && door.TargetX == 7 && door.TargetY == 3,
            "Failed move changed the house or warp");
        farm.FailMove = false;
        Check(MapBuildingRepair.TryMove(farm, house, true) && house.tileX.Value == 5 && house.tileY.Value == 0,
            "Nearest fit must overlap the old house and leave room for the landing");
        Check(farm.GetMainFarmHouseEntry() == new Point(6, 2) && door.TargetX == 6 && door.TargetY == 2 &&
            other.TargetX == 4 && other.TargetY == 5 && house.GetIndoors() == interior && farm.buildings.Single() == house,
            "House entry cache, exit, or interior association changed incorrectly");

        var lot = Lot(13, 1);
        var fixedBuilding = Place(lot, "Shed", 5, 0);
        var extension = Place(lot, "RepairExtension", 12, 0);
        Game1.buildingData["RepairExtension"] = new() { AdditionalPlacementTiles = [new() { TileArea = new(1, 0, 1, 1) }] };
        lot.map.GetLayer("Back").Tiles[12, 0].Properties["Buildable"] = "F";
        var item = new StardewValley.Object();
        var grass = new Grass();
        var floor = new Flooring();
        lot.objects.Add(new(11, 0), item);
        lot.terrainFeatures.Add(new(10, 0), grass);
        lot.terrainFeatures.Add(new(9, 0), floor);
        lot.warps.Add(new Warp(8, 0, "Town", 1, 1, false));
        lot.characters.Add(new NPC { Name = "Sam", Position = new(7 * 64, 0), Sprite = new AnimatedSprite() });
        lot.doors.Add(new Point(6, 0), "Test");
        lot.map.GetLayer("Back").Tiles[4, 0].Properties["Water"] = "T";
        Check(MapBuildingRepair.TryMove(lot, extension, false) && extension.tileX.Value == 2,
            "Additional tile skipped or obstacle overwritten");
        Check(lot.objects[new(11, 0)] == item && lot.terrainFeatures[new(10, 0)] == grass &&
            lot.terrainFeatures[new(9, 0)] == floor && fixedBuilding.tileX.Value == 5, "Changed adjacent property");
        Check(!MapBuildingRepair.TryMove(lot, fixedBuilding, false) && fixedBuilding.tileX.Value == 5,
            "Moved a valid building");

        var stranded = Place(lot, "Barn", -1, 0);
        stranded.tilesWide.Value = 3;
        Check(!MapBuildingRepair.TryMove(lot, stranded, false) && stranded.tileX.Value == -1 &&
            lot.buildings.Count == 3, "Moved or removed building without enough free space");

        // Two buildings and a resident want the same edge tile. A fourth object
        // enters the map after confirmation and must never be silently included.
        var shared = Lot(5, 1);
        var shed = Place(shared, "Shed", 5, 0);
        var home = Place(shared, "Farmhouse", 5, 0);
        var npc = new NPC { Name = "Sam", Position = new(6 * 64, 0), Sprite = new AnimatedSprite() };
        shared.characters.Add(npc);
        var offered = new MapBounds();
        offered.CheckLocation(shared);
        var later = Place(shared, "Mill", -1, 0);
        var fresh = new MapBounds();
        fresh.CheckLocation(shared);
        Check(MapRepair.Apply(offered, fresh) == 3 && home.tileX.Value == 4 && shed.tileX.Value == 3 &&
            npc.TilePoint == new Point(2, 0) && later.tileX.Value == -1, "Order, occupancy or consent changed");
        var after = new MapBounds();
        after.CheckLocation(shared);
        Check(after.Total == 1 && MapRepair.Apply(offered, after) == 0, "Applied a stale request");

        // The farmer's standing point is in column zero, but their box extends into column one.
        var edge = Lot(2, 1);
        var cabin = Place(edge, "Cabin", 2, 0);
        var player = Game1.player;
        var original = player.Position;
        var here = Game1.currentLocation;
        var previous = player.currentLocation;
        try
        {
            Game1.game1.instanceGameLocation = edge;
            player.currentLocation = edge;
            player.Position = new Vector2(24, 0);
            Check(player.TilePoint.X == 0 && player.GetBoundingBox().Right > 64, "Invalid straddle fixture");
            Check(!MapBuildingRepair.TryMove(edge, cabin, false) && cabin.tileX.Value == 2,
                "Placed a building over part of a farmer");
        }
        finally
        {
            Game1.game1.instanceGameLocation = here;
            player.currentLocation = previous;
            player.Position = original;
        }
    }
}
