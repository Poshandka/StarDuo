using System.Reflection;
using xTile;
using xTile.Dimensions;
using xTile.Layers;
using xTile.ObjectModel;
using xTile.Tiles;

// Optional invocation: Steam directory, DS DLL, Radiance DLL, prepared xTile DLL.
// Use different tile instances for the two sides. Stock readers open the bag.
internal static class TileReads
{
    public static void Compare(Assembly[] ds, Assembly[] rad)
    {
        var map = new Map();
        var size = new Size(16, 16);
        var sheet = new TileSheet("water", map, "art", size, size);
        map.AddTileSheet(sheet);
        var layer = new Layer("Back", map, size, size);
        map.AddLayer(layer);
        var mark = typeof(Component).GetMethod("__StarDuo_PrepareTmxIdentity")!.CreateDelegate<Action<Component>>();
        var unopened = typeof(Component).GetMethod("__StarDuo_Unopened")!.CreateDelegate<Func<Component, bool>>();
        StaticTile New(int id) => new(layer, sheet, BlendMode.Alpha, id);
        New(2).TileIndexProperties["Water"] = "T";
        Tile Make(int kind)
        {
            if (kind == 3) return new AnimatedTile(layer, [New(1), New(2)], 120);
            var t = New(kind == 2 ? 2 : 1);
            if (kind == 1) mark(t);
            return t;
        }
        int count = 0;
        void Check(Assembly[] pair, string type, string method)
        {
            var funcs = pair.Select(a => a.GetType(type, true)!.GetMethod(method,
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!).ToArray();
            for (int kind = 0; kind < 4; kind++)
            {
                Tile a = Make(kind), b = Make(kind);
                void CompareOne()
                {
                    var expected = funcs[0].Invoke(null, [a]);
                    var actual = funcs[1].Invoke(null, [b]);
                    if (!Equals(expected, actual)) throw new Exception($"{method} {kind} {expected} != {actual}");
                    count++;
                }
                CompareOne();
                if (!unopened(b)) throw new Exception($"Allocated a property bag for {method}");
                foreach (Tile t in new[] { a, b })
                {
                    t.Properties["@Rotation"] = 0;
                    t.Properties["@Flip"] = 0;
                    t.Properties["Water"] = "T";
                }
                CompareOne();
                foreach (int n in new[] { 1, 2, 90, -180, 270 })
                {
                    a.Properties["@Flip"] = b.Properties["@Flip"] = n;
                    a.Properties["@Rotation"] = b.Properties["@Rotation"] = n;
                    CompareOne();
                }
                a.Properties.Clear();
                b.Properties.Clear();
                CompareOne();
            }
        }
        const string rendering = "DynamicShader.Core.Rendering.";
        Check(ds, rendering + "Scene.MapSemantics.MapObjectTopologyBuilder", "IsHorizontallyFlipped");
        Check(ds, rendering + "Water.WaterTopologyBuilder", "IsWaterSurfaceOverlay");
        Check(rad, "SDVRadiance.MapLayers", "Orientation");
        Check(rad, "SDVRadiance.MapTileNeighbours", "Turned");
        Check(rad, "SDVRadiance.MapTileNeighbours", "IsWater");
        Console.WriteLine($"PASS {count} paired light reads, water index, animation, live edits, Clear and cold bags");
    }
}
