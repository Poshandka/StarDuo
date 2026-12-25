using Mono.Cecil;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using StardewModdingAPI.Framework.ModLoading;
using xTile;
using xTile.Tiles;
using xTile.Dimensions;
using xTile.Layers;
using StarDuo.Compatibility;

// Pass the local Steam assembly directory and DynamicShader.dll. No game or
// Mod binaries belong in this project. Run the real Scan twice in memory.
if (args.Length != 2 || !Directory.Exists(args[0]) || !File.Exists(args[1]))
    throw new ArgumentException("Expected Steam assemblies folder and DynamicShader.dll");
using (var file = File.OpenRead(args[1]))
    if (!LightingModules.MatchesImage("Nook.DynamicShader", file))
        throw new InvalidDataException("Unsupported DynamicShader build");
var context = AssemblyLoadContext.Default;
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(args[0]);
resolver.AddSearchDirectory(Path.GetDirectoryName(args[1]));
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
Assembly Load(string path, bool patched = false)
{
    using var mod = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
    // Only architecture-tagged, IL-only dependencies are portable to the test host.
    if (!mod.Attributes.HasFlag(ModuleAttributes.ILOnly)) throw new InvalidDataException(path);
    if (mod.Architecture == TargetArchitecture.AMD64) mod.Architecture = TargetArchitecture.I386;
    if (path == args[1] && !LightingModules.Matches("Nook.DynamicShader", mod.Name, mod.Mvid))
        throw new InvalidDataException("Unexpected image identity");
    if (patched)
    {
        mod.Assembly.Name.Name += "InMemoryTest";
        LightingMapReuse.BindScan(mod, mod.GetType("DynamicShader.Core.Rendering.Perspective.PerspectiveTileHeights"));
    }
    using var stream = new MemoryStream();
    mod.Write(stream); stream.Position = 0;
    return context.LoadFromStream(stream);
}
context.Resolving += (alc, name) =>
{
    if (name.Name is not ("MonoGame.Framework" or "xTile" or "Stardew Valley" or "StardewValley.GameData")) return null;
    return Load(Path.Combine(args[0], name.Name + ".dll"));
};
AppContext.SetData("StarDuo.FillLightingLayer", (Action<object, int, int, int, object, object, int[], int[]>)LightingMapScan.Populate);
var visits = new int[5]; AppContext.SetData("StarDuo.LightingVisits", visits);
var pair = new[] { Load(args[1]), Load(args[1], true) };
Console.WriteLine(pair[0].ManifestModule.ModuleVersionId);
Run(pair, visits);

[MethodImpl(MethodImplOptions.NoInlining)]
static void Run(Assembly[] pair, int[] visits)
{
    LightingMapReuse.LocationName = null;
    LightingMapReuse.SameInserts = null;
    const string ns = "DynamicShader.Core.Rendering.Perspective.";
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    var rng = new Random(2233);
    int checks = 0, slots = 0, count = 0;
    foreach (var (width, height, lw, lh) in new[] { (1, 1, 1, 1), (7, 5, 3, 3), (5, 8, 12, 8), (15, 23, 14, 30), (57, 80, 57, 80), (170, 150, 170, 150) })
    {
        var map = new Map();
        var tileSize = new Size(16, 16);
        var tiles = Enumerable.Range(0, 4).Select(i => new TileSheet("sheet" + i, map, "file" + i, new Size(16, 16), tileSize)).ToArray();
        foreach (var s in tiles) map.AddTileSheet(s);
        Layer layer = new Layer("Front", map, new Size(lw, lh), tileSize);
        map.AddLayer(layer);
        StaticTile NextTile() => new StaticTile(layer, tiles[rng.Next(4)], BlendMode.Alpha, rng.Next(256));
        for (int y = 0; y < lh; y++) for (int x = 0; x < lw; x++)
        {
            int roll = rng.Next(8);
            if (roll < 2) continue;
            var a = NextTile();
            layer.Tiles[x, y] = roll < 6 ? a : new AnimatedTile(layer, new[] { a, a, NextTile(), NextTile() }, 90);
        }
        // Include sheet zero and leave one sheet unknown. Some aliases repeat.
        var ids = new Dictionary<TileSheet, int> { { tiles[0], 1 }, { tiles[1], 0 }, { tiles[2], 17 } };
        foreach (int group in new[] { 0, 1, 2, 3 })
        {
            var rows = pair.Select(asm =>
            {
                var cls = asm.GetType(ns + "PerspectiveTileHeights", true)!;
                var obj = RuntimeHelpers.GetUninitializedObject(cls);
                var method = cls.GetMethod("Scan", flags)!;
                var aliases = new List<(int, int, int, long)>();
                cls.GetField("_sheetIds", flags)!.SetValue(obj, ids);
                cls.GetField("_frameAliases", flags)!.SetValue(obj, aliases);
                var g = Enum.ToObject(method.GetParameters()[1].ParameterType, group);
                var row = method.Invoke(obj, [layer, g, width, height])!;
                int[] Read(string n) => (int[])row.GetType().GetField(n, flags)!.GetValue(row)!;
                return (sheets: Read("SheetId"), indexes: Read("TileIndex"), aliases);
            }).ToArray();
            if (!rows[0].sheets.SequenceEqual(rows[1].sheets) || !rows[0].indexes.SequenceEqual(rows[1].indexes) || !rows[0].aliases.SequenceEqual(rows[1].aliases)) throw new Exception($"Mismatch {group} {width} {height}");
            slots += width * height; count += rows[0].aliases.Count; checks++;
        }
    }
    if (visits[0] != checks) throw new Exception("bridge did not execute");
    Console.WriteLine($"PASS {checks} layers, {slots} cell pairs, {count} animation aliases. Real xTile and both DynamicShader ILs.");
}
