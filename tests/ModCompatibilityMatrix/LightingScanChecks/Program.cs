using Kernel = Microsoft.Xna.Framework.Graphics.HostedLightingKernels;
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
bool tileReads = args.Length == 4;
if ((!tileReads && args.Length != 2 && args.Length < 5) || !Directory.Exists(args[0]) || !File.Exists(args[1]))
    throw new ArgumentException("Expected Steam assemblies folder and DynamicShader.dll [original and prepared TMXTile.dll, map paths]");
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
    if (args.Length >= 5 && path == args[3]) mod.Assembly.Name.Name += "InMemoryTest";
    if (patched)
    {
        mod.Assembly.Name.Name += "InMemoryTest";
        if (tileReads)
        {
            bool ds = path == args[1];
            var component = StardewModdingAPI.Framework.Content.HostedTileProperties.ReadProbe;
            if (LightingKernelCompatibility.BindTileReads(mod, component, ds) != (ds ? 2 : 3)
                || LightingKernelCompatibility.BindTileReads(mod, component, ds) != 0)
                throw new Exception("Unexpected shader tile bindings");
        }
        else
        {
            LightingKernelCompatibility.Apply(mod, typeof(Kernel));
            if (!mod.GetType("DynamicShader.Core.Rendering.CharacterNormalBuilder").Methods.Single(m => m.Name == "Gaussian")
                .Body.Instructions.Any(i => i.Operand is MethodReference { Name: nameof(Kernel.FilterCharacter) }))
                throw new InvalidDataException("Character lighting hook did not bind");
            LightingMapReuse.BindScan(mod, mod.GetType("DynamicShader.Core.Rendering.Perspective.PerspectiveTileHeights"));
        }
    }
    using var stream = new MemoryStream();
    mod.Write(stream); stream.Position = 0;
    if (tileReads && patched)
    {
        using var rebuilt = ModuleDefinition.ReadModule(new MemoryStream(stream.ToArray()));
        if (rebuilt.GetMemberReferences().Any(x => x.DeclaringType?.Scope.Name == "xTile" &&
            x.Name.StartsWith("__StarDuo", StringComparison.Ordinal)))
            throw new Exception("Direct reference to private runtime-only xTile method");
    }
    return context.LoadFromStream(stream);
}
context.Resolving += (alc, name) =>
{
    if (name.Name is not ("MonoGame.Framework" or "xTile" or "Stardew Valley" or "StardewValley.GameData")) return null;
    if (tileReads && name.Name == "xTile") return Load(args[3]);
    return Load(Path.Combine(args[0], name.Name + ".dll"));
};
AppContext.SetData("StarDuo.FillLightingLayer", (Action<object, int, int, int, object, object, int[], int[]>)LightingMapScan.Populate);
var visits = new int[5]; AppContext.SetData("StarDuo.LightingVisits", visits);
var pair = new[] { Load(args[1]), Load(args[1], true) };
Console.WriteLine(pair[0].ManifestModule.ModuleVersionId);
if (tileReads)
{
    using var file = File.OpenRead(args[2]);
    if (!LightingModules.MatchesImage("phuicmt.SDVRadiance", file))
        throw new InvalidDataException("Unsupported SDV-Radiance build");
    TileReads.Compare(pair, [Load(args[2]), Load(args[2], true)]);
    return;
}
Run(pair, visits);
CompareCorners(pair);
CompareCharacters(pair);
if (args.Length >= 5) ExpansionMaps.Compare(Load(args[2]), Load(args[3]), args[4..]);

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

static void CompareCharacters(Assembly[] pair)
{
    var filters = pair.Select(a => a.GetType("DynamicShader.Core.Rendering.CharacterNormalBuilder", true)!
        .GetMethod("Gaussian", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
        .CreateDelegate<Func<float[], int, int, float, float[]>>()).ToArray();
    var rng = new Random(309);
    int points = 0;
    foreach (var (w, h) in new[] { (1, 1), (1, 9), (16, 32), (32, 48), (65, 17), (256, 256), (257, 256) })
    foreach (float sigma in new[] { .25f, .75f, 1.25f, 2.8f, 8f })
    {
        var source = Enumerable.Range(0, w * h).Select(i => rng.NextSingle() * 2 - 1).ToArray();
        var input = source.ToArray();
        var reference = filters[0](source, w, h, sigma);
        var actual = filters[1](input, w, h, sigma);
        static Span<byte> Bytes(float[] values) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan());
        if (!Bytes(reference).SequenceEqual(Bytes(actual)) || !Bytes(source).SequenceEqual(Bytes(input)) ||
            ReferenceEquals(input, actual)) throw new Exception($"Lighting mismatch {w}x{h} sigma {sigma}");
        points += actual.Length;
    }
    if (Kernel.FilterCharacter([1], 2, 1, 0, [1]) != null ||
        Kernel.FilterCharacter([1], 1, 1, 2, [1]) != null ||
        Kernel.FilterCharacter(new float[257 * 256], 257, 256, 0, [1]) != null)
        throw new Exception("Expected original filter fallback");
    Console.WriteLine($"PASS {points} character filter values including fallback, bit-identical.");
}

static void CompareCorners(Assembly[] pair)
{
    const string type = "DynamicShader.Core.Rendering.Perspective.TerrainElevation";
    var solve = pair.Select(a => a.GetType(type, true)!.GetMethod("SolveCorners",
        BindingFlags.Static | BindingFlags.NonPublic)!).ToArray();
    var counts = new int[3];
    Kernel.TerrainCounters = counts;
    var rng = new Random(286);
    int points = 0;
    foreach (var (w, h) in new[] { (1, 1), (21, 8), (9, 31), (171, 142) })
    {
        Kernel.ReleaseTerrain();
        var kind = Enumerable.Range(0, w*h).Select(_ => (byte)rng.Next(3)).ToArray();
        var rise = kind.Select(_ => (float)rng.Next(7)).ToArray();
        object[] args = [w,h,kind,rise];
        float[] Solve(int i) => (float[])solve[i].Invoke(null, args)!;
        void Equal(float[] a, float[] b)
        {
            if (!a.Select(BitConverter.SingleToInt32Bits).SequenceEqual(b.Select(BitConverter.SingleToInt32Bits)))
                throw new Exception("DS corners changed");
            points += a.Length;
        }
        var original = Solve(0);
        int hits = counts[1];
        var first = Solve(1);
        Equal(original, first);
        first[0] = float.NaN;
        Equal(original, Solve(1));
        if (counts[1] != hits + 1) throw new Exception("no corner cache hit");
        kind[0] ^= 1;
        Equal(Solve(0), Solve(1));
        rise[0] += 1;
        Equal(Solve(0), Solve(1));
        if (counts[1] != hits + 1) throw new Exception("reused stale corners");
        rise[0] -= 1;
        Equal(Solve(0), Solve(1));
        if (counts[1] != hits + 2) throw new Exception("second slot lost");
        Kernel.ReleaseTerrain();
        if (Kernel.FindCorners(w,h,kind,rise) != null) throw new Exception("memory trim ignored");
    }
    if (counts[0] != 24 || counts[2] != 12) throw new Exception("unexpected solver calls");
    Console.WriteLine($"PASS {points} identical DS corner values. {counts[1]} warm hits, in-place edits, eviction and ownership.");
}
