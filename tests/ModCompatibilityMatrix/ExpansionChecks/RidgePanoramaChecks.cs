using StardewModdingAPI.Framework.ModLoading;
using xTile;
using xTile.Dimensions;
using xTile.Layers;
using xTile.Tiles;
using DynamicShader.Core.Rendering.Perspective;

// A constructor sentinel for the late-bound, per-map rule. No third-party Mod code is loaded.
namespace DynamicShader.Core.Rendering.Perspective
{
    internal sealed record TileSheetSemantics(string Family, int Columns, sbyte[] Offsets, sbyte Fill);
}

internal static class RidgePanoramaChecks
{
    internal static void Run(Action<bool, string> check)
    {
        check(RidgePanorama.IsCliff("Custom_Ridgeside_RSVCliff")
            && RidgePanorama.IsCliff("Custom_Ridgeside_RSVCliff_AlissaDate")
            && RidgePanorama.IsCliff("Custom_Ridgeside_RSVCliff_FayeDate")
            && !RidgePanorama.IsCliff("Custom_Ridgeside_RSVWestCliff")
            && !RidgePanorama.IsCliff(null), "cable station variants");

        var map = new Map();
        var unit = new Size(16, 16);
        var back = new Layer("Back", map, new Size(108, 40), unit);
        var wall = new Layer("Buildings", map, new Size(108, 40), unit);
        map.AddLayer(back);
        map.AddLayer(wall);
        var sky = new TileSheet("spring_zrsvwideview", map, "Maps/fall_zrsvwideview", new Size(93, 40), unit);
        map.AddTileSheet(sky);
        void Put(Layer layer, int x, int y, int id) =>
            layer.Tiles[x, y] = new StaticTile(layer, sky, BlendMode.Alpha, id);
        Put(back, 50, 10, 965);
        Put(back, 50, 11, 1058);
        Put(wall, 50, 9, 872);
        Put(wall, 51, 9, 873);
        Put(wall, 51, 10, 966);
        Put(wall, 51, 11, 1059);
        var original = wall.Tiles[51, 10];
        var slots = new Dictionary<TileSheet, int> { [sky] = 1 };
        var table = new List<TileSheetSemantics?> { null, null };
        bool Fit() => RidgePanorama.TryFit(map, slots, table);
        foreach (string season in new[] { "spring", "summer", "fall", "winter" })
        {
            sky.ImageSource = "Maps/" + season + "_zrsvwideview";
            check(Fit() && table[1] is { Family: "zrsvwideview", Columns: 93, Fill: -1, Offsets.Length: 3720 } rule
                && rule.Offsets.All(x => x == -1), "flat seasonal panorama " + season);
            var own = table[1];
            check(!Fit() && table[1] == own && table[0] == null, "keep existing projection");
            table[1] = null;
        }
        check(ReferenceEquals(original, wall.Tiles[51, 10]) && back.Tiles[51, 10] == null, "collision layer intact");
        sky.ImageSource = "Maps/other_zrsvwideview";
        check(!Fit(), "preserve replacement atlas");
        sky.ImageSource = "Maps/fall_zrsvwideview";
        Put(back, 51, 10, 966);
        check(!Fit(), "skip already backed sky");
        back.Tiles[51, 10] = null;
        Put(wall, 51, 10, 967);
        check(!Fit() && table[1] == null, "skip different seam");
        Console.WriteLine("PASS RSV panorama seasons, collision layer and custom map guards");
    }
}
