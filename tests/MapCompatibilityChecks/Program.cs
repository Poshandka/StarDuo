using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.Characters;
using StardewValley.Locations;
using xTile;
using xTile.Layers;

var game = Path.GetFullPath(args.Single());
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string path = Path.Combine(game, name.Name + ".dll");
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};
Checks.Run();

internal static class Checks
{
    // Farmer constructs a status icon. Supply only a texture placeholder, never open a file or graphics device.
    private sealed class TestContent() : LocalizedContentManager(new GameServiceContainer(), "")
    {
        public override T Load<T>(string assetName) => typeof(T) == typeof(Texture2D)
            ? (T)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D))
            : throw new InvalidOperationException($"Unexpected asset request: {assetName}");
    }

    private sealed class TestHouse(Farmer farmer) : FarmHouse
    {
        public override Farmer owner => farmer;
        public override void updateMap() { } // Keep getEntryLocation on the synthetic map.
    }

    private sealed class DeferredLocation : GameLocation
    {
        public override void updateMap() => throw new Exception("Diagnostic forced a map reload");
    }

    private sealed class Porch : Building
    {
        public override bool isTilePassable(Vector2 tile) => !occupiesTile(tile, false) || tile.Y == 2 && tile.X >= 5;
    }

    private static int count;
    private static void Expect(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
        count++;
    }

    private static Map Grid(int width = 20, int height = 12)
    {
        var map = new Map();
        map.AddLayer(new Layer("Back", map, new(width, height), new(64, 64)));
        return map;
    }

    private static Building Place(GameLocation location, string type, int x, int y, int w = 3, int h = 3)
    {
        var building = new Building();
        building.buildingType.Value = type;
        building.tileX.Value = x;
        building.tileY.Value = y;
        building.tilesWide.Value = w;
        building.tilesHigh.Value = h;
        building.humanDoor.Value = new Point(1, h - 1);
        location.buildings.Add(building);
        return building;
    }

    private static MapBounds Scan(GameLocation location, int houses = 0, int buildings = 0, int people = 0)
    {
        var result = new MapBounds();
        result.CheckLocation(location);
        Expect((result.Farmhouses, result.Buildings, result.Characters, result.Skipped) == (houses, buildings, people, 0),
            $"{location.Name}: expected {houses}/{buildings}/{people}, got {result.Farmhouses}/{result.Buildings}/{result.Characters}, skipped {result.Skipped}");
        return result;
    }

    internal static void Run()
    {
        // Set up only the in-memory fields used by the real game constructors.
        Game1.game1 = (Game1)RuntimeHelpers.GetUninitializedObject(typeof(Game1));
        GC.SuppressFinalize(Game1.game1);
        Game1.game1._locations = [];
        Game1.content = new TestContent();
        Game1.netWorldState = new(new());
        Game1.buildingData = new Dictionary<string, BuildingData>();
        Game1.floorPathData = new Dictionary<string, StardewValley.GameData.FloorsAndPaths.FloorPathData>();
        Game1.characterData = new Dictionary<string, CharacterData>();
        Game1.bigCraftableData = new Dictionary<string, StardewValley.GameData.BigCraftables.BigCraftableData>();
        Game1.bigCraftableData["130"] = new() { Name = "Chest", DisplayName = "Chest", Description = "Test", SpriteIndex = 130 };
        ItemRegistry.AddTypeDefinition(new StardewValley.ItemTypeDefinitions.BigCraftableDataDefinition());
        CraftingRecipe.craftingRecipes = [];
        CraftingRecipe.cookingRecipes = [];

        var player = new Farmer { Name = "Demo", Position = new(19 * 64, 11 * 64) };
        var farm = CheckFarm();
        var home = CheckHome(player);
        var lot = CheckBuildings();
        CheckResidents();
        CheckPlayer(player, home);

        var combined = new MapBounds();
        combined.CheckLocation(farm);
        combined.CheckFarmer(player, home);
        combined.CheckLocation(lot);
        Expect((combined.Farmhouses, combined.Characters, combined.Buildings, combined.Skipped) == (1, 1, 5, 0),
            "Locations and player findings must accumulate within one load");
        string warning = MapCompatibility.Format(combined, true);
        Expect(warning.Contains("农舍 (20,3)") && warning.Contains("人物 玩家 (1,12)") &&
            warning.Contains("建筑 ×5") && warning.Contains("20×12") && !warning.Contains(player.Name),
            "Chinese summary needs all three categories, counts and a sample per category");
        Expect(MapCompatibility.Format(combined, false).Contains("Building ×5 Barn (20,0)"),
            "Missing building example in English fallback");

        var deferred = new DeferredLocation();
        Place(deferred, "Shed", 20, 20);
        Scan(deferred);
        combined.CheckFarmer(player, deferred);
        Expect(deferred.map == null && combined.Characters == 1 && combined.Skipped == 0,
            "Forced map loading or flagged a missing map");
        deferred.map = new Map();
        Scan(deferred);
        CheckLoads(player, home, farm, lot);
        CheckNearest();
        BackupChecks.Run();
        CharacterChecks.Run();
        BuildingChecks.Run();
        CheckLandings(player, home);
        Console.WriteLine($"PASS {count} map and search checks plus backup, character and building suites.");
    }

    private static void CheckLandings(Farmer player, FarmHouse home)
    {
        // Use a small destination with a real Back and Buildings layer. A house
        // wider than the whole map must not prevent the player from leaving it.
        static Map Outdoors()
        {
            var map = Grid(8, 5);
            var floor = map.Layers[0];
            map.AddLayer(new Layer("Buildings", map, new(8, 5), new(64, 64)));
            var sheet = new xTile.Tiles.TileSheet("Test", map, "Test", new(1, 1), new(16, 16));
            map.AddTileSheet(sheet);
            for (int x = 0; x < 8; x++)
            for (int y = 0; y < 5; y++)
                floor.Tiles[x, y] = new xTile.Tiles.StaticTile(floor, sheet, xTile.Tiles.BlendMode.Alpha, 0);
            return map;
        }

        var runner = (GameRunner)RuntimeHelpers.GetUninitializedObject(typeof(GameRunner));
        GC.SuppressFinalize(runner);
        bool ready = true;
        var component = new MapCompatibility(runner, () => ready);
        void Tick() => component.Update(new GameTime());
        void Arrive(GameLocation at, int x, int y)
        {
            Game1.game1.instanceGameLocation = at;
            player.currentLocation = at;
            player.setTileLocation(new Vector2(x, y));
            Tick();
        }
        var farm = new Farm { Map = Outdoors() };
        farm.name.Value = "Farm";
        var house = Place(farm, "Farmhouse", 10, 0, 9, 5);
        var outsider = new NPC { Name = "Other", Position = new(-128, 0), Sprite = new AnimatedSprite() };
        farm.characters.Add(outsider);
        var back = farm.map.Layers[0];
        back.Tiles[7, 2].Properties["Water"] = "T";
        farm.warps.Add(new Warp(7, 1, "Town", 0, 0, false));
        farm.objects.Add(new(7, 3), new StardewValley.Object());
        Game1.hudMessages.Clear();
        Game1.fadeToBlackAlpha = 0;
        Game1.forceSnapOnNextViewportUpdate = false;
        Arrive(home, 1, 1);
        Expect(Game1.hudMessages.Count == 0, "Unexpected initial finding");
        ready = false;
        Arrive(farm, 11, 2);
        ready = true;
        Game1.fadeToBlackAlpha = .4f;
        Tick();
        Game1.fadeToBlackAlpha = 0;
        Game1.freezeControls = true;
        Tick();
        Game1.freezeControls = false;
        Game1.dialogueUp = true;
        Tick();
        Expect(player.TilePoint == new Point(11, 2) && Game1.hudMessages.Count == 0, "Moved before warp settled");
        Game1.dialogueUp = false;
        Tick();
        Expect(player.TilePoint == new Point(7, 0) && Game1.forceSnapOnNextViewportUpdate,
            "Missed nearest walkable square or viewport snap");
        Expect(house.tileX.Value == 10 && outsider.Position.X == -128 && farm.objects.Count() == 1,
            "Warp rescue touched buildings, NPCs or items");
        Tick();
        Expect(Game1.hudMessages.Count == 0, "Successful landing should be silent");
        Game1.hudMessages.Clear();
        Arrive(home, 1, 1);
        Arrive(farm, 11, 2);
        Expect(player.TilePoint == new Point(7, 0), "Second exit was left outside");
        Game1.hudMessages.Clear();
        Arrive(home, 1, 1);
        Arrive(farm, 7, 2);
        Expect(player.TilePoint == new Point(6, 2), "Exit on water was left unsafe");
        Game1.hudMessages.Clear();
        Arrive(home, 1, 1);
        Arrive(farm, 4, 2);
        Expect(player.TilePoint == new Point(4, 2) && Game1.hudMessages.Count == 0, "Moved a normal landing");
        Arrive(home, 1, 1);
        foreach (var p in new[] { new Vector2(3, 2), new Vector2(5, 2), new Vector2(4, 1), new Vector2(4, 3) })
            farm.objects.Add(p, new StardewValley.Object { ItemId = "390" });
        Arrive(farm, 4, 2);
        Expect(player.TilePoint == new Point(3, 1), "A walkable but completely surrounded exit trapped the player");
        player.Position = new(-33, 64);
        Tick();
        Expect(player.Position.X == -33, "Checked ordinary movement as a warp");
        Game1.locationRequest = new LocationRequest("Farm", false, farm);
        Tick();
        Expect(player.Position.X == -33, "Moved while warping");
        Game1.locationRequest = null;
        Tick();
        Expect(player.TilePoint == new Point(0, 1), "Missed same-map warp at a negative pixel");

        var other = new GameLocation { Map = Outdoors() };
        other.name.Value = "Farm";
        var wall = other.map.Layers[1];
        foreach (var p in new[] { new Point(1, 2), new Point(0, 1), new Point(0, 3) })
            wall.Tiles[p.X, p.Y] = new xTile.Tiles.StaticTile(wall, other.map.TileSheets[0], xTile.Tiles.BlendMode.Alpha, 0);
        Arrive(other, -1, 2);
        Expect(player.TilePoint == new Point(0, 0), "Missed same-name transfer or chose an enclosed square");

        Game1.hudMessages.Clear();
        var empty = new GameLocation { Map = Outdoors() };
        empty.name.Value = "ModRoom";
        for (int x = 0; x < 8; x++)
        for (int y = 0; y < 5; y++) empty.map.Layers[0].Tiles[x, y] = null;
        Arrive(empty, 8, 0);
        Tick();
        Expect(player.TilePoint == new Point(8, 0) && Game1.hudMessages.Count == 1,
            "No-floor map moved the player or repeated a warning");

        var edge = new Farm { Map = Outdoors() };
        edge.name.Value = "Farm";
        var porch = new Porch();
        porch.tileX.Value = 4;
        porch.tileY.Value = 1;
        porch.tilesWide.Value = 6;
        porch.tilesHigh.Value = 3;
        edge.buildings.Add(porch);
        Arrive(home, 1, 1);
        Arrive(edge, 7, 2);
        Expect(player.TilePoint == new Point(7, 0), "Walkable porch with its stairs outside stranded the player");
        porch.tilesWide.Value = 3;
        Arrive(home, 1, 1);
        Arrive(edge, 5, 2);
        Expect(player.TilePoint == new Point(5, 2), "Moved a player who could walk off the porch");
        Game1.hudMessages.Clear();
        Game1.multiplayerMode = 2;
        Arrive(farm, 11, 2);
        Game1.multiplayerMode = Game1.singlePlayer;
        Tick();
        Expect(player.TilePoint == new Point(11, 2) && Game1.hudMessages.Count == 1, "Moved a multiplayer arrival");
        CheckAutomatic(runner, player, Outdoors());
    }

    private static void CheckAutomatic(GameRunner runner, Farmer player, Map map)
    {
        string root = Directory.CreateTempSubdirectory("StarDuo-AutoRepair-").FullName;
        var room = new GameLocation { Map = map };
        room.name.Value = "Room";
        Game1.game1._locations = [room];
        Game1.game1.instanceGameLocation = player.currentLocation = room;
        player.setTileLocation(new(1, 1));
        var hidden = new NPC { Name = "HiddenResident", Sprite = new AnimatedSprite(), Position = new(-192, -192) };
        Game1.characterData[hidden.Name] = new() { Home = [new() { Location = room.Name, Tile = new(-3, -3) }] };
        room.characters.Add(hidden);
        var scripted = new NPC { Name = "ParkedByScript", Sprite = new AnimatedSprite(), Position = new(-6400, 1472) };
        room.characters.Add(scripted);
        Game1.hudMessages.Clear();
        int captures = 0;
        string store = Path.Combine(root, "Saves");
        string backups = Path.Combine(root, "MapRepairBackups");
        const string slot = "Demo_321";
        var backup = new MapRepairBackup(store, slot, 321);
        MapCompatibility Start() => new(runner, () => true, () => { captures++; return backup; });
        var check = Start();
        void Tick() => check.Update(new GameTime());
        bool Published(int n) => Directory.Exists(backups) && Directory.GetDirectories(backups)
            .Count(f => !Path.GetFileName(f).StartsWith('.')) == n;
        try
        {
            Tick();
            Expect(captures == 0 && Game1.hudMessages.Count == 0 && scripted.Position == new Vector2(-6400, 1472),
                "Hidden NPC triggered a backup, move or notice");
            var lost = new NPC { Name = "Stranded", Sprite = new AnimatedSprite(), Position = new(640, 64) };
            room.characters.Add(lost);
            check = Start();
            Game1.dialogueUp = true;
            Tick();
            Game1.dialogueUp = false;
            Expect(captures == 0, "Started under dialogue");
            Tick();
            Expect(captures == 1 && Game1.activeClickableMenu == null, "Did not back up automatically");
            Expect(SpinWait.SpinUntil(() => { Tick(); return Game1.hudMessages.Count > 0; }, 5000),
                "Missing save should fail the backup");
            Tick();
            Expect(Game1.hudMessages.Count == 1 && lost.Position.X == 640 && captures == 1, "Failure moved NPC or retried");
            Game1.hudMessages.Clear();

            const string farmer = "<name>Test</name><UniqueMultiplayerID>86</UniqueMultiplayerID>";
            var source = Directory.CreateDirectory(Path.Combine(store, slot)).FullName;
            File.WriteAllText(Path.Combine(source, slot), $"<SaveGame><player>{farmer}</player><uniqueIDForThisGame>321</uniqueIDForThisGame></SaveGame>");
            File.WriteAllText(Path.Combine(source, "SaveGameInfo"), $"<Farmer>{farmer}</Farmer>");
            check = Start();
            Game1.displayHUD = false;
            Tick();
            Expect(captures == 2 && lost.Position.X == 640 && Game1.hudMessages.Count == 0, "Moved before backup or required HUD");
            Game1.freezeControls = true;
            Expect(SpinWait.SpinUntil(() => Published(1), 5000), "No verified backup");
            Tick();
            Expect(lost.Position.X == 640, "Movement during freeze");
            Game1.freezeControls = false;
            Expect(SpinWait.SpinUntil(() => { Tick(); return lost.TilePoint.X == 7; }, 5000), "Did not repair on completion");
            Tick();
            Expect(hidden.Position == new Vector2(-192, -192) && Game1.hudMessages.Count == 0 &&
                Game1.activeClickableMenu == null && captures == 2, "Hidden NPC changed, repeated backup or UI on success");
            Expect(scripted.Position == new Vector2(-6400, 1472), "Moved a scripted NPC alongside a real repair");

            lost.Position = new(640, 64);
            check = Start();
            Tick();
            Expect(SpinWait.SpinUntil(() => Published(2), 5000), "Missing second load backup");
            Game1.multiplayerMode = 2;
            Tick();
            Game1.multiplayerMode = Game1.singlePlayer;
            Tick();
            Expect(lost.Position.X == 640 && captures == 3, "Applied stale repair after switching to multiplayer");

            check = Start();
            Tick();
            Expect(SpinWait.SpinUntil(() => Published(3), 5000), "Missing backup before swapping saves");
            var mode = typeof(Game1).GetField("_gameMode", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            mode.SetValue(null, (byte)Game1.loadingMode);
            Tick();
            mode.SetValue(null, (byte)Game1.playingGameMode);
            room.characters.Remove(lost);
            Tick();
            Expect(lost.Position.X == 640 && captures == 4 && Game1.hudMessages.Count == 0, "Repair leaked across loads");

            room.characters.Add(lost);
            check = Start();
            Tick();
            Expect(SpinWait.SpinUntil(() => Published(4), 5000), "Missing backup before warp");
            Game1.locationRequest = new LocationRequest("Other", false, room);
            Tick();
            Expect(lost.Position.X == 640, "Moved during a warp");
            Game1.locationRequest = null;
            var other = new GameLocation { Map = map };
            other.name.Value = "Other";
            Game1.game1.instanceGameLocation = player.currentLocation = other;
            room.characters.Remove(lost);
            other.characters.Add(lost);
            Expect(SpinWait.SpinUntil(() => { Tick(); return Game1.hudMessages.Count > 0; }, 5000),
                "Newly stranded NPC should still be reported");
            Tick();
            Expect(lost.Position.X == 640 && captures == 5 && Game1.hudMessages.Count == 1,
                "Moved an NPC on a different map or repeated the repair");
        }
        finally
        {
            Game1.displayHUD = true;
            Game1.characterData.Remove(hidden.Name);
            Directory.Delete(root, true);
        }
    }

    private static void CheckNearest()
    {
        // Compare every visited tile to an exhaustive sort, including ties and the
        // extreme coordinates that can occur in a damaged save.
        foreach (int x in new[] { int.MinValue, -3, 0, 2, 6, int.MaxValue })
        foreach (int y in new[] { int.MinValue, -1, 0, 3, 5, int.MaxValue })
        {
            decimal Distance(Point p)
            {
                decimal dx = (decimal)p.X - x, dy = (decimal)p.Y - y;
                return dx * dx + dy * dy;
            }
            var expected = (from row in Enumerable.Range(0, 5)
                            from col in Enumerable.Range(0, 6)
                            select new Point(col, row)).OrderBy(Distance).ToArray();
            var seen = new List<Point>();
            var none = MapRepair.Nearest(6, 5, x, y, p => { seen.Add(p); return false; });
            Expect(none == null && seen.SequenceEqual(expected), $"Incomplete or unordered search from {x},{y}");
            int calls = 0;
            var selected = MapRepair.Nearest(6, 5, x, y, p => ++calls == 6);
            Expect(selected == expected[5] && calls == 6, "Continued after first available tile");
        }
        Expect(MapRepair.Nearest(0, 4, 0, 0, _ => throw new Exception("Empty map")) == null, "Empty map");
    }

    private static void CheckLoads(Farmer player, FarmHouse home, Farm farm, GameLocation lot)
    {
        // Exercise the real component and HUD queue without opening a window.
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        typeof(Game1).GetField("_player", fields)!.SetValue(null, player);
        typeof(Game1).GetField("instanceGameLocation", fields)!.SetValue(Game1.game1, home);
        typeof(Game1).GetField("screenFade", fields)!.SetValue(null,
            new StardewValley.BellsAndWhistles.ScreenFade(() => false, () => { }));
        Game1.otherFarmers ??= new();
        Game1.game1._locations = [home, farm, lot];
        Game1.hudMessages = [];
        Game1.displayHUD = true;
        var runner = (GameRunner)RuntimeHelpers.GetUninitializedObject(typeof(GameRunner));
        GC.SuppressFinalize(runner);
        bool ready = false;
        var component = new MapCompatibility(runner, () => ready);
        void Tick(byte mode = Game1.playingGameMode)
        {
            typeof(Game1).GetField("_gameMode", fields)!.SetValue(null, mode);
            component.Update(new GameTime());
        }

        Game1.multiplayerMode = 2; // Multiplayer remains warning-only.
        Game1.fadeToBlackAlpha = 0;
        Tick(Game1.loadingMode);
        Tick();
        Expect(Game1.hudMessages.Count == 0, "Scanned before restoration");
        ready = true;
        Game1.dialogueUp = true;
        Tick();
        Expect(Game1.hudMessages.Count == 0, "Interrupted another dialogue");
        Game1.dialogueUp = false;
        Tick();
        var notice = Game1.hudMessages.Single();
        Expect(notice is MapCompatibility.Warning { noIcon: true, timeLeft: 12000f }, "Wrong map warning style");
        var message = notice.message;
        Expect(message.Contains("20×12") && message.Contains("(20,3)") && message.Contains("(1,12)") &&
            message.Contains("Barn") && !message.Contains(player.Name), "Missing, duplicated or private HUD details");
        Game1.hudMessages.Clear();
        Tick(Game1.saveMode);
        Tick();
        Expect(Game1.hudMessages.Count == 0, "Repeat on save or next update");
        Tick(Game1.titleScreenGameMode);
        Tick(Game1.loadingMode);
        Tick();
        Expect(Game1.hudMessages.Count == 1, "No warning on next load of the same farm");
        Game1.hudMessages.Clear();
        Tick(Game1.loadingMode);
        Game1.multiplayerMode = Game1.singlePlayer;
        Game1.freezeControls = true;
        Tick();
        Tick(Game1.titleScreenGameMode);
        Game1.freezeControls = false;
        Game1.game1._locations.Remove(farm);
        Game1.game1._locations.Remove(lot);
        player.Position = new(64, 64);
        Game1.displayHUD = true;
        Tick();
        Expect(Game1.hudMessages.Count == 0, "Stale warning carried over to a clean load");
    }

    private static Farm CheckFarm()
    {
        var farm = new Farm { Map = Grid() };
        farm.name.Value = "Farm";
        Expect(Scan(farm, houses: 1).House is { X: 64, Y: 15 }, "Default exterior landing");
        farm.Map = Grid(65, 16);
        Scan(farm);
        farm.Map = Grid();
        farm.map.Properties["FarmHouseEntry"] = "20 1";
        Expect(Scan(farm, houses: 1).House is { X: 20, Y: 1 }, "Map-specified exterior landing");
        var house = Place(farm, "Farmhouse", 17, 8);
        Scan(farm); // A moved house takes precedence over the map's initial entrance.
        house.tileY.Value = 9;
        Expect(Scan(farm, houses: 1).House is { X: 18, Y: 12 }, "Only the landing is outside");
        house.tileX.Value = 19;
        Scan(farm, houses: 1); // Footprint and landing are both outside.
        house.tileY.Value = 3;
        house.tileX.Value = 18;
        Expect(Scan(farm, houses: 1).House is { X: 20 }, "Footprint crosses right edge despite valid landing");
        Expect(house.tileX.Value == 18 && house.tileY.Value == 3 && farm.buildings.Count == 1, "House moved or removed");
        return farm;
    }

    private static FarmHouse CheckHome(Farmer player)
    {
        var home = new TestHouse(player) { Map = Grid() };
        home.name.Value = "FarmHouse";
        foreach (int level in new[] { 0, 1, 2, 3 })
        {
            player.HouseUpgradeLevel = level;
            var landing = home.getEntryLocation();
            home.Map = Grid(landing.X + 1, landing.Y + 1);
            Scan(home);
            home.Map = Grid(landing.X, landing.Y + 1);
            var found = Scan(home, houses: 1).House;
            Expect(found?.X == landing.X && found.Y == landing.Y, $"Default interior landing at level {level}");
        }
        home.Map = Grid();
        home.map.Properties["EntryLocation"] = "3 -1";
        Scan(home, houses: 1);
        home.map.Properties["EntryLocation"] = "19 11";
        Scan(home);
        return home;
    }

    private static GameLocation CheckBuildings()
    {
        var lot = new GameLocation { Map = Grid() };
        lot.name.Value = "ModFarm";
        Place(lot, "Shed", 17, 9);
        Place(lot, "Coop", 0, 0);
        Scan(lot);
        var barn = Place(lot, "Barn", 18, 0);
        Place(lot, "Shed", 5, 10);
        Place(lot, "Cabin", -1, 4);
        Place(lot, "Mill", 7, -1);
        Place(lot, "Coop", 1, 2, int.MaxValue, 1);
        Expect(Scan(lot, buildings: 5).Structure is { Subject: "Barn", X: 20, Y: >= 0 and <= 2, Width: 20, Height: 12 },
            "Missing building coordinates or map dimensions");
        Expect(barn.tileX.Value == 18 && barn.tilesWide.Value == 3 && lot.buildings.Count == 7, "Changed a building");
        Place(lot, "Moving", 20, 1).isMoving = true;
        Scan(lot, buildings: 5);
        var extension = new GameLocation { Map = Grid() };
        Place(extension, "Extension", 0, 0);
        Game1.buildingData["Extension"] = new() { AdditionalPlacementTiles = [new() { TileArea = new(-1, 0, 1, 1) }] };
        Scan(extension, buildings: 1);

        var broken = new GameLocation { Map = Grid() };
        Place(broken, "Broken", 1, 1);
        Game1.buildingData["Broken"] = new() { AdditionalPlacementTiles = [null!] };
        Place(broken, "Shed", 22, 3);
        var partial = new MapBounds();
        partial.CheckLocation(broken);
        Expect(partial.Skipped == 1 && partial.Buildings == 1, "Invalid extra tile hid a valid finding");
        return lot;
    }

    private static void CheckResidents()
    {
        var town = new GameLocation { Map = Grid() };
        town.name.Value = "Town";
        var npc = new NPC { Name = "Shane", Position = new(19 * 64, 11 * 64), Sprite = new AnimatedSprite() };
        town.characters.Add(npc);
        town.characters.Add(new NPC { Name = "Hidden", IsInvisible = true, Position = new(0, 900), Sprite = new AnimatedSprite() });
        town.characters.Add(new Horse { Position = new(1700, 20), Sprite = new AnimatedSprite() });
        Scan(town);
        npc.Position = new(-32, 64); // Sprite partly off-screen, standing point on x = 0.
        Scan(town);
        npc.Position = new(-33, 64); // First negative pixel, TilePoint would truncate it to zero.
        Expect(Scan(town, people: 1).Person is { Subject: "Shane", X: -1, Y: 1 }, "Negative standing pixel");
        Expect(npc.Position == new Vector2(-33, 64) && town.characters.Count == 3, "Moved or removed a character");
        npc.Position = new(20 * 64, 64);
        Scan(town, people: 1);
        town.Map = Grid(21, 12);
        Scan(town); // Re-open with the original larger map.
        town.characters.Add(new Child { Name = "Child", Position = new(0, 900), Sprite = new AnimatedSprite() });
        Scan(town, people: 1);
    }

    private static void CheckPlayer(Farmer player, FarmHouse home)
    {
        var report = new MapBounds();
        report.CheckFarmer(player, home);
        Expect(report.Characters == 0, "Player in last tile");
        player.Position = new(64, 12 * 64);
        report.CheckFarmer(player, home);
        Expect(report.Characters == 1 && report.Person is { Subject: null, Location: "FarmHouse", X: 1, Y: 12 },
            "Missing player warning or exposed player name");
        Expect(player.Position == new Vector2(64, 12 * 64), "Player was moved");
    }
}
