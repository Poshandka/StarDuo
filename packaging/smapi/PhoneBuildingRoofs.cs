using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewValley;
using xTile.Layers;
using xTile.Tiles;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Fits DynamicShader's tile geometry to verified desert artwork and repainted exteriors.</summary>
public static class PhoneBuildingRoofs
{
    private const string PackId = "Latteholn.RuralsOfItaly";
    private const string StoreAndClinic = "Pierre's General Store and Clinic";
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly string[] Seasons = { "{{season}}_", "spring_", "summer_", "fall_", "winter_" };
    private static IContentPack? source;
    private static DateTime settingsStamp, patchesStamp;
    private static Dictionary<(string Sheet, int X, int Y), string> painted = new();
    private static Dictionary<(int X, int Y), string> paintedShadowTiles = new();
    private static readonly ConditionalWeakTable<float[], HashSet<(int Cell, int Sheet, int Tile)>> roofInserts = new();
    private static string? lastError;

    // Measurements in fractions of the building's map rectangle. The main
    // wall may end before an attached porch or garden in the replacement art.
    private readonly record struct Gable(float Eave, float Rise, float Ridge, float Left = .04f, float Right = .96f, float LeftFoot = 1f, float RightFoot = 1f);

    private static Gable Shape(string option) => option switch
    {
        "Alex's House" => new(.69f, .29f, .39f, .035f, .81f, .98f, .81f),
        "Elliot's House" or "Leah's House" => new(.48f, .15f, .50f),
        "Blacksmith Shop" => new(.54f, .16f, .46f, .04f, .85f),
        StoreAndClinic => new(.48f, .07f, .50f),
        "Mayor Lewis's House" => new(.49f, .13f, .44f),
        "Carpenter Shop" => new(.55f, .20f, .46f),
        "Community Center Complete" or "Community Center Incomplete" => new(.49f, .17f, .50f),
        "Pam's House Upgrade" or "Pam's Trailer" => new(.56f, .17f, .32f),
        "Stardrop Saloon" or "Emily and Haley's House" or "Sam's House" or "Bathhouse" => new(.43f, 0f, .50f),
        _ => new(.50f, .08f, .50f)
    };

    private static readonly ConditionalWeakTable<xTile.Map, OasisGround> oasisGrounds = new();

    /// <summary>Bind a ground profile to the resolved map, including reloads by content packs.</summary>
    public static OasisGround? BindOasis(GameLocation? location, xTile.Map? map, bool useTerrain)
    {
        if (map == null || location?.Name is not ("Desert" or "DesertFestival")) return null;
        if (!HasOasis(location, map))
        {
            oasisGrounds.Remove(map);
            return null;
        }
        if (oasisGrounds.TryGetValue(map, out var prior) && prior.UseTerrain == useTerrain)
            return prior;
        // A terrain setting change also invalidates the mod's solved grid.
        var current = new OasisGround(useTerrain);
        oasisGrounds.AddOrUpdate(map, current);
        return current;
    }

    /// <summary>Called only inside DynamicShader's normal, player-following camera pass.</summary>
    public static void FollowOasis(GameLocation location, float strength, ref int x, ref int y)
    {
        if (location?.Name is not ("Desert" or "DesertFestival") ||
            !Game1.viewportClampArea.IsEmpty ||
            location.Map is not { } map || !oasisGrounds.TryGetValue(map, out var ground)) return;
        var foot = Game1.player.StandingPixel;
        ground.Follow(Game1.viewport.Width, Game1.viewport.Height, strength, foot.X, foot.Y, Game1.viewport.X, ref x, ref y);
    }

    /// <summary>Use the same optical axis when drawing the world and mapping input back to ground.</summary>
    public static void FocusOasis(int width, int height, bool expandView, ref float center, ref float magnify)
    {
        if (expandView || !(magnify > 1f) || Game1.currentLocation is not { Name: "Desert" or "DesertFestival" } location ||
            Game1.viewportFreeze || !Game1.viewportClampArea.IsEmpty ||
            Game1.eventUp || Game1.CurrentEvent != null || Game1.farmEvent != null ||
            location.forceViewportPlayerFollow || Game1.isViewportOnCustomPath() ||
            location.Map is not { } map || !oasisGrounds.TryGetValue(map, out var ground)) return;
        var view = Game1.viewport;
        if (width != view.Width || height != view.Height) return;
        ground.ApplyLens(view.X, view.Y, width, height, ref center, ref magnify);
    }

    /// <summary>The festival uses stamps instead of the regular shop's roof profile.</summary>
    private static bool HasOasis(GameLocation? location, xTile.Map? map)
    {
        int height = location?.Name switch { "Desert" => 60, "DesertFestival" => 72, _ => 0 };
        if (height == 0 || map == null) return false;
        var baseLayer = map.GetLayer("Back");
        var wall = map.GetLayer("Buildings");
        var roof = map.GetLayer("AlwaysFront");
        bool Matches(Layer? layer) => layer is { LayerWidth: 50 } && layer.LayerHeight == height;
        if (!Matches(baseLayer) || !Matches(wall) || !Matches(roof)) return false;

        var sheet = map.GetTileSheet("desert-new");
        if (sheet?.ImageSource is not ("Maps/DesertTiles" or "DesertTiles")) return false;
        bool Part(Layer layer, int x, int y, int index) =>
            layer.Tiles[x, y] is StaticTile tile && tile.TileSheet == sheet && tile.TileIndex == index;
        // Use the shared tower, both corners, lintel and footing. Never key
        // this on a location name or a mod version alone.
        return Part(roof, 5, 41, 194) && Part(roof, 8, 43, 229) &&
               Part(roof, 3, 45, 256) && Part(roof, 10, 45, 263) &&
               Part(wall, 3, 47, 288) && Part(wall, 10, 49, 327) &&
               Part(wall, 6, 48, 307) && Part(wall, 5, 51, 354) && Part(wall, 9, 51, 358);
    }

    // The resolver and texture bindings both consume this per-map list.
    // Never mutate the shared catalog or the player's mod on disk.
    private static void FitDesertCliffs(GameLocation location, Dictionary<TileSheet, int> sheetIds, IList semantics)
    {
        if (location.Name is not ("Desert" or "DesertFestival")) return;
        var sheet = location.Map?.GetTileSheet("desert-extended");
        if (sheet is not { SheetWidth: 3, SheetHeight: 11, ImageSource: "DesertTiles_Extended" or "Maps/DesertTiles_Extended" }
            || !sheetIds.TryGetValue(sheet, out int slot) || slot <= 0 || slot >= semantics.Count
            || semantics[slot] is not { } rule) return;
        var type = rule.GetType();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        if (type.GetField("Family")?.GetValue(rule) is not "DesertTiles_Extended"
            || type.GetField("Columns")?.GetValue(rule) is not 3
            || type.GetField("_fill", fields)?.GetValue(rule) is not sbyte fill
            || OasisGround.CliffSurface(type.GetField("_offsets", fields)?.GetValue(rule) as sbyte[]) is not { } surface)
            return;
        var local = Activator.CreateInstance(type, "DesertTiles_Extended", 3, surface, fill);
        var parts = type.GetProperty("BuildingTiles");
        if (local == null || parts?.CanWrite != true) return;
        parts.SetValue(local, parts.GetValue(rule));
        semantics[slot] = local;
    }

    /// <summary>Adapt the local terrain and building rules before solving the map.</summary>
    public static void Apply(IList? buildings, GameLocation location, bool roofsEnabled, Dictionary<TileSheet, int> sheetIds,
        IList semantics)
    {
        try
        {
            if (RidgePanorama.IsCliff(location.Name)
                && SCore.Instance?.GetLoadedContentPack("Rafseazz.RSVCP")?.Manifest.Version.ToString() == "2.5.18")
                RidgePanorama.TryFit(location.Map, sheetIds, semantics);
            FitDesertCliffs(location, sheetIds, semantics);
            if (!roofsEnabled || buildings is not { Count: > 0 } || !location.IsOutdoors) return;
            var pack = SCore.Instance?.GetLoadedContentPack(PackId);
            if (pack is null || pack.Manifest.Version.ToString() != "1.0.2") return;
            ReadPaintedTiles(pack);
            if (painted.Count == 0) return;

            var mapLayer = location.Map.Layers[0];
            var layers = location.buildingLayers.Concat(location.frontLayers).Concat(location.alwaysFrontLayers)
                .Select(pair => pair.Key)
                .Where(layer => layer.LayerWidth == mapLayer.LayerWidth && layer.LayerHeight == mapLayer.LayerHeight)
                .Distinct().ToList();
            if (layers.Count == 0) return;
            Type rect = buildings[0]!.GetType();
            var roof = rect.GetProperty("RoofLine")!;
            var rate = rect.GetProperty("RoofRate")!;
            var plane = rect.GetProperty("PlanarRoof")!;
            var loose = rect.GetProperty("Loose")!;
            var leftWall = rect.GetProperty("LeftWall")!;
            var rightWall = rect.GetProperty("RightWall")!;
            var readWall = leftWall.PropertyType.GetMethod("Read", new[] { typeof(JsonElement) })!;
            for (int i = 0; i < buildings.Count; i++)
            {
                // MapBuildingRect is a value type. The boxed copy belongs to this result only.
                object box = buildings[i]!;
                if (rect.GetProperty("Kind")!.GetValue(box)?.ToString() != "Building") continue;
                int Read(string key) => (int)rect.GetProperty(key)!.GetValue(box)!;
                int x = Read("Left"), y = Read("Top"), right = Read("Right"), bottom = Read("BaseRow");
                if (x < 0 || y < 0 || right >= layers[0].LayerWidth || bottom >= layers[0].LayerHeight || right <= x || bottom <= y) continue;
                var option = GetReplacement(layers, x, y, right, bottom);
                if (option is null) continue;

                var shape = Shape(option);
                int width = right - x + 1, height = bottom - y + 1;
                float leftEdge = x + width * shape.Left, rightEdge = x + width * shape.Right;
                float eave = y + height * shape.Eave;
                float[] profile = { leftEdge, eave, x + width * shape.Ridge, eave - height * shape.Rise, rightEdge, eave };
                roof.SetValue(box, profile);
                RegisterRoofInserts(profile, option, layers, sheetIds, x, y, right, bottom);
                rate.SetValue(box, .72f);
                plane.SetValue(box, true);
                // Stock chimney fragments and wall atlas strips refer to different pixels on these sheets.
                loose.SetValue(box, null);
                leftWall.SetValue(box, MakeWall(readWall, layers, option, leftEdge, eave, y + height * shape.LeftFoot, true));
                rightWall.SetValue(box, MakeWall(readWall, layers, option, rightEdge, eave, y + height * shape.RightFoot, false));
                buildings[i] = box;
            }
        }
        catch (Exception error)
        {
            ReportError(error);
        }
    }

    // Some building packs store foreground artwork in the seasonal shadow atlas.
    // Identify the placed tiles here, once per map rebuild. Back-layer shadows and
    // the same atlas index reused outside this particular facade keep their own rules.
    private static void RegisterRoofInserts(float[] profile, string option, List<Layer> layers,
        Dictionary<TileSheet, int> sheetIds, int left, int top, int right, int bottom)
    {
        HashSet<(int Cell, int Sheet, int Tile)>? inserts = null;
        foreach (var layer in layers)
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= right; x++)
                {
                    if (layer.Tiles[x, y] is not StaticTile tile || tile.TileSheet is not { SheetWidth: > 0 } sheet
                        || SheetName(sheet.ImageSource) != "shadows" || !sheetIds.TryGetValue(sheet, out int id))
                        continue;
                    int index = tile.TileIndex;
                    if (paintedShadowTiles.TryGetValue((index % sheet.SheetWidth, index / sheet.SheetWidth), out var painter)
                        && painter == option)
                        (inserts ??= new()).Add((x + y * layer.LayerWidth, id, index));
                }
        if (inserts != null) roofInserts.Add(profile, inserts);
    }

    internal static bool SameInserts(float[] first, float[] second)
    {
        bool a = roofInserts.TryGetValue(first, out var left);
        bool b = roofInserts.TryGetValue(second, out var right);
        return a == b && (!a || left!.SetEquals(right!));
    }

    public static bool IsRoofInsert(float[]? profile, int cell, int sheet, int tile) =>
        profile != null && roofInserts.TryGetValue(profile, out var inserts) && inserts.Contains((cell, sheet, tile));

    // The stock clinic dormer has a pixel cutout and separate triangular faces.
    // On a repainted single-slope roof those faces sample unrelated tiles. Filter
    // the whole model before the mod builds either its cutout atlas or its placements.
    public static Array? FilterUprights(Array? models, string asset, GameLocation location)
    {
        if (models is not { Length: > 0 } || SheetName(asset) != "town") return models;
        try
        {
            var pack = SCore.Instance?.GetLoadedContentPack(PackId);
            if (pack == null || pack.Manifest.Version.ToString() != "1.0.2") return models;
            ReadPaintedTiles(pack);
            var sheet = location.Map.TileSheets.FirstOrDefault(s => s.ImageSource == asset);
            if (sheet == null || sheet.SheetWidth <= 0) return models;
            var type = models.GetType().GetElementType()!;
            var cells = type.GetField("Cells")!;
            var dormer = type.GetField("Dormer")!;
            var keep = new List<object>(models.Length);
            foreach (object model in models)
            {
                if (dormer.GetValue(model) != null && cells.GetValue(model) is ValueTuple<int, int, int>[] tiles
                    && tiles.Any(t => painted.TryGetValue(("town", t.Item3 % sheet.SheetWidth, t.Item3 / sheet.SheetWidth), out var option)
                        && option == StoreAndClinic)) continue;
                keep.Add(model);
            }
            if (keep.Count == models.Length) return models;
            var result = Array.CreateInstance(type, keep.Count);
            ((ICollection)keep).CopyTo(result, 0);
            return result;
        }
        catch (Exception error)
        {
            ReportError(error);
            return models;
        }
    }

    private static void ReportError(Exception error)
    {
        string message = error.GetBaseException().Message;
        if (lastError != message) Console.WriteLine("[Stardew] DynamicShader building geometry: " + message);
        lastError = message;
    }

    private static string SheetName(string path)
    {
        string sheet = Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).ToLowerInvariant();
        foreach (string season in Seasons)
            if (sheet.StartsWith(season, StringComparison.Ordinal)) return sheet.Substring(season.Length);
        return sheet;
    }

    private static void ReadPaintedTiles(IContentPack pack)
    {
        string config = Path.Combine(pack.DirectoryPath, "config.json"), content = Path.Combine(pack.DirectoryPath, "content.json");
        var settingsTime = File.GetLastWriteTimeUtc(config);
        var patchesTime = File.GetLastWriteTimeUtc(content);
        if (ReferenceEquals(source, pack) && settingsStamp == settingsTime && patchesStamp == patchesTime) return;
        using var patches = JsonDocument.Parse(File.ReadAllBytes(content), JsonOptions);
        using var choices = File.Exists(config) ? JsonDocument.Parse(File.ReadAllBytes(config), JsonOptions) : null;
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in patches.RootElement.GetProperty("ConfigSchema").EnumerateObject())
        {
            if (!option.Value.TryGetProperty("Section", out var group) || group.GetString() != "Buildings") continue;
            var value = choices != null && choices.RootElement.TryGetProperty(option.Name, out var setting)
                ? setting : option.Value.GetProperty("Default");
            if (bool.TryParse(value.ToString(), out bool on) && on) enabled.Add(option.Name);
        }
        var tiles = new Dictionary<(string, int, int), string>();
        var shadowTiles = new Dictionary<(int, int), string>();
        foreach (var patch in patches.RootElement.GetProperty("Changes").EnumerateArray())
        {
            if (patch.GetProperty("Action").GetString() != "EditImage" || !patch.TryGetProperty("When", out var when)
                || !patch.TryGetProperty("ToArea", out var box)) continue;
            string? option = null;
            foreach (var condition in when.EnumerateObject())
                if (enabled.Contains(condition.Name) && bool.TryParse(condition.Value.ToString(), out bool on) && on) option = condition.Name;
            if (option == null) continue;
            foreach (var target in patch.GetProperty("Target").GetString()!.Split(','))
            {
                string asset = target.Trim();
                if (!asset.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase)) continue;
                string sheet = SheetName(asset);
                int x = box.GetProperty("X").GetInt32(), y = box.GetProperty("Y").GetInt32();
                int width = box.GetProperty("Width").GetInt32(), height = box.GetProperty("Height").GetInt32();
                for (int row = y / 16; row < (y + height + 15) / 16; row++)
                    for (int col = x / 16; col < (x + width + 15) / 16; col++)
                    {
                        tiles[(sheet, col, row)] = option;
                        if (sheet != "shadows") continue;
                        int spanX = Math.Min(x + width, (col + 1) * 16) - Math.Max(x, col * 16);
                        int spanY = Math.Min(y + height, (row + 1) * 16) - Math.Max(y, row * 16);
                        // The authored atlas has a one-pixel gutter. Ignore a patch
                        // that merely grazes a neighbouring shadow tile.
                        if (spanX * spanY >= 15 * 16) shadowTiles[(col, row)] = option;
                    }
            }
        }
        paintedShadowTiles = shadowTiles;
        painted = tiles; source = pack; settingsStamp = settingsTime; patchesStamp = patchesTime;
    }

    private static string? GetReplacement(List<Layer> layers, int left, int top, int right, int bottom)
    {
        var counts = new Dictionary<string, int>();
        string? best = null;
        int highest = 0, occupied = 0;
        foreach (var layer in layers)
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= right; x++)
                {
                    var tile = layer.Tiles[x, y];
                    if (tile == null) continue;
                    occupied++;
                    if (PaintedBy(tile) is not { } option) continue;
                    counts.TryGetValue(option, out int count);
                    counts[option] = ++count;
                    if (count > highest) { highest = count; best = option; }
                }
        // A nearby decorative tile can overlap a vanilla building's rectangle.
        return highest >= Math.Max(3, (occupied + 3) / 4) ? best : null;
    }

    private static string? PaintedBy(Tile tile)
    {
        var sheet = tile.TileSheet;
        int columns = sheet.SheetWidth, index = tile.TileIndex;
        return columns > 0 && index >= 0 && !string.IsNullOrEmpty(sheet.ImageSource) && painted.TryGetValue((SheetName(sheet.ImageSource), index % columns, index / columns), out var option) ? option : null;
    }

    private static object? MakeWall(MethodInfo read, List<Layer> layers, string option, float edge, float eave, float foot, bool left)
    {
        // Sample a narrow, continuous vertical strip inside the visible facade.
        // If the mapped tiles end or change material, leave that side open.
        float sampleX = edge + (left ? .7f : -.7f);
        int col = (int)MathF.Floor(sampleX), pixelX = Math.Clamp((int)((sampleX - col) * 16), 0, 12);
        int first = (int)MathF.Round(eave * 16), end = (int)MathF.Round(foot * 16) - 3;
        if (first >= end || col < 0 || col >= layers[0].LayerWidth) return null;
        string? sheet = null;
        var bands = new JsonArray();
        for (int at = first; at < end;)
        {
            int row = at / 16, within = at % 16, h = Math.Min(16 - within, end - at);
            Tile? sourceTile = null;
            foreach (var layer in layers)
            {
                var tile = layer.Tiles[col, row];
                if (tile != null && (sheet == null || tile.TileSheet.Id == sheet) && PaintedBy(tile) == option) sourceTile = tile;
            }
            if (sourceTile == null) return null;
            sheet = sourceTile.TileSheet.Id;
            JsonArray Region() => new JsonArray(sourceTile.TileIndex, pixelX, within, 4, h);
            bands.Add(new JsonObject { ["fill"] = Region(), ["rearPost"] = Region() });
            at += h;
        }
        var definition = new JsonObject
        {
            ["sheet"] = sheet, ["x"] = edge, ["eaveX"] = edge, ["top"] = first / 16f,
            ["depth"] = Math.Clamp((end - first) / 40f, .65f, 1.6f), ["repeatWidth"] = 8, ["bands"] = bands
        };
        using var json = JsonDocument.Parse(definition.ToJsonString());
        return read.Invoke(null, new object[] { json.RootElement });
    }
}
