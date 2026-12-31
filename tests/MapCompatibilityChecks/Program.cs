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
        Expect(MapCompatibility.Format(combined, true, ask: true).Split('^').Length == 4,
            "The game question strips regular newlines");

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
        Console.WriteLine($"PASS {count} map and search checks plus backup, character and building suites.");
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
        Game1.displayHUD = false;
        Tick();
        Tick(Game1.titleScreenGameMode);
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
