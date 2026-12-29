using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StardewModdingAPI.Framework.ModLoading;

internal static class LightingMapChecks
{
    private sealed class Layer(int cells = 2)
    {
        public readonly int Group = 1;
        public readonly int[] SheetId = cells == 2 ? [1, 1] : new int[cells];
        public readonly int[] TileIndex = cells == 2 ? [4, 6] : new int[cells];
    }

    private sealed record MapBuildingRect(float[] RoofLine, int BaseRow);

    internal static void Run(Action<bool, string> check)
    {
        AppContext.SetData("StarDuo.LightingMapScan", (Func<object, int, int, ulong, ulong>)((_, _, _, seed) => seed));
        bool memoryHold = false;
        AppContext.SetData("StarDuo.LightingMemoryHold", (Func<bool>)(() => memoryHold));
        AppContext.SetData("StarDuo.FillLightingLayer",
            (Action<object, int, int, int, object, object, int[], int[]>)((_, _, _, _, _, _, _, _) => { }));
        LightingMapReuse.LocationName = obj => (string)obj;
        bool same = true;
        LightingMapReuse.SameInserts = (_, _) => same;
        var owner = new object();
        var map = new object();
        var rules = new object[] { new object() };
        object? ticket;
        object? Read(string name = "Town", int id = 6, long claim = 7, int row = 10,
            bool terrain = true, object? otherMap = null, float ridge = 0.7f)
        {
            var layer = new Layer();
            layer.TileIndex[1] = id;
            return LightingMapReuse.Find(owner, name, otherMap ?? map, 2, 1, new[] { layer }, rules,
                new Dictionary<long, long> { [11] = claim }, terrain, new[] { new MapBuildingRect([ridge], row) },
                null, out ticket);
        }
        var ground = new object();
        void Prime()
        {
            if (Read() == null) LightingMapReuse.Remember(ground, ticket);
            check(Read() == ground, "identical town layout and roof data");
        }
        ticket = null;
        check(Read() == null && ticket != null && Read() == null, "pending results cannot be used");
        Prime();
        check(Read(name: "Desert") == null && ticket == null, "Oasis bypass");
        check(Read(name: "Farm") == null && ticket != null, "isolated farm");
        check(Read() == ground, "town survived a farm visit");
        check(Read(id: 7) == null, "tile content changed");
        Prime();
        check(Read(claim: 1) == null, "object ownership changed");
        Prime();
        check(Read(row: 2) == null, "base row changed");
        Prime();
        check(Read(ridge: .8f) == null, "painted roof shape changed");
        Prime();
        same = false;
        check(Read() == null, "painted roof inserts changed");
        same = true;
        Prime();
        check(Read(terrain: false) == null, "terrain changed");
        Prime();
        check(Read(otherMap: new object()) == null, "map reloaded");
        Prime();
        rules[0] = new object();
        check(Read() == null, "semantics list refilled");
        LightingMapReuse.Clear(owner);
        LightingMapReuse.Remember(ground, ticket);
        check(Read() == null, "invalidated in-flight result");
        // The small layout above cannot catch a size gate that accidentally
        // excludes the actual eight-layer Town map.
        object? FullTown(int width, int height, int lastTile = 0)
        {
            var layers = Enumerable.Range(0, 8).Select(_ => new Layer(width * height)).ToArray();
            layers[^1].TileIndex[^1] = lastTile;
            return LightingMapReuse.Find(owner, "Town", map, width, height, layers, rules, null, true,
                null, null, out ticket);
        }
        check(FullTown(130, 110) == null && ticket != null, "Town fits the lighting cache");
        LightingMapReuse.Remember(ground, ticket);
        check(FullTown(130, 110) == ground, "eight layers with unchanged content hit");
        check(FullTown(130, 110, 1) == null, "last tile on last layer invalidates");
        check(FullTown(128, 128) == null && ticket != null, "one MiB layer input bound");
        check(FullTown(129, 128) == null && ticket == null, "larger layer inputs bypass");
        object? Expansion(string name, int w, int h, int n, int last = 0)
        {
            var planes = Enumerable.Range(0, n).Select(_ => new Layer(w*h)).ToArray();
            planes[^1].TileIndex[^1] = last;
            return LightingMapReuse.Find(owner, name, map, w, h, planes, rules,
                null, true, null, null, out ticket);
        }
        const string village = "Custom_Ridgeside_RidgesideVillage", vineyard = "Custom_BlueMoonVineyard";
        LightingMapReuse.Clear(owner);
        check(Expansion(village,170,150,8)==null && ticket!=null, "large village fits shared budget");
        LightingMapReuse.Remember(ground,ticket);
        check(Expansion(vineyard,57,80,7)==null && ticket!=null, "vineyard fits alongside village");
        var second = new object();
        LightingMapReuse.Remember(second,ticket);
        check(Expansion(village,170,150,8)==ground && Expansion(vineyard,57,80,7)==second, "both checked expansions survive revisit");
        LightingMapReuse.RefreshAssets(owner);
        check(Expansion(village,170,150,8)==ground && Expansion(vineyard,57,80,7)==second,
            "map asset notifications retain verified, unchanged expansion plans");
        check(Expansion(village,170,150,8,1)==null, "village tile change invalidates");
        LightingMapReuse.RefreshAssets(owner);
        LightingMapReuse.Remember(ground, ticket);
        check(Expansion(village,170,150,8,1)==null, "asset refresh invalidates pending build");
        LightingMapReuse.Clear(owner);
        check(Expansion(vineyard,57,80,7)==null, "explicit reset evicts even a matching expansion");
        LightingMapReuse.Remember(second,ticket);
        memoryHold=true;
        LightingMapReuse.RefreshAssets(owner);
        memoryHold=false;
        check(Expansion(vineyard,57,80,7)==null, "asset refresh respects pressure even before a build");
        Prime();
        LightingMapReuse.RefreshAssets(owner);
        check(Read()==null,"non-expansion refresh still evicts");
        check(Expansion(village,170,150,11)==null && ticket==null, "oversize village not retained");
        check(Expansion("Custom_Unknown",57,80,7)==null && ticket==null, "other maps unchanged");
        check(Expansion(village,170,150,10)==null && ticket!=null, "one map can take most of two MiB");
        LightingMapReuse.Remember(ground,ticket);
        check(Expansion(vineyard,57,80,7)==null, "shared limit evicts older record");
        memoryHold=true;
        check(Expansion(village,170,150,10)==null && ticket==null, "pressure drops cached plans");
        memoryHold=false;
        check(Expansion(village,170,150,10)==null && ticket!=null, "fresh read after pressure");

        // Optional private fixture. No DLL is distributed in this suite.
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_LIGHTING_DLL") is not { Length: > 0 } path) return;
        using var resolver = new DefaultAssemblyResolver();
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_STEAM_REFS") is { Length: > 0 } refs)
            resolver.AddSearchDirectory(refs);
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
        check(module.Mvid == StarDuo.Compatibility.LightingModules.Dynamic, "lighting test DLL");
        const string ns = "DynamicShader.Core.Rendering.Perspective.";
        var heights = module.GetType(ns + "PerspectiveTileHeights");
        var build = heights.Methods.Single(m => m.Name == "Build");
        build.Body.SimplifyMacros();
        module.GetType(ns + "TerrainElevationCache").Fields.Add(new FieldDefinition("stardewOasis",
            FieldAttributes.Assembly, module.TypeSystem.Object));
        LightingMapReuse.Bind(module, build);
        LightingMapReuse.BindScan(module, heights);
        LightingMapReuse.BindSheetReads(module, typeof(Microsoft.Xna.Framework.Graphics.HostedDynamicShader));
        using var output = new MemoryStream();
        module.Write(output);
        output.Position = 0;
        using var compiled = ModuleDefinition.ReadModule(output);
        var calls = compiled.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>().ToArray();
        check(calls.Count(m => m.Name == "Populate" && m.DeclaringType.Name == "LightingMapReuse") == 1,
            "cold layer bridge in verified binary");
        check(calls.Count(m => m.Name == "MixRange") == 2, "both signature loops bound");
        check(calls.Count(m => m.Name == "stardewResolveGround") == 1, "ground reuse call");
        var renderer = compiled.GetType(ns + "PerspectiveRenderer");
        bool Invokes(string method, string target) => renderer.Methods.Single(m => m.Name == method).Body.Instructions
            .Any(i => i.Operand is MethodReference r && r.Name == target && r.DeclaringType.Name == "PerspectiveTileHeights");
        check(Invokes("InvalidateLocationData", "stardewRefreshAssets") &&
            calls.Count(m => m.Name == "stardewRefreshAssets") == 1 &&
            Invokes("ClearSessionState", "Invalidate") && Invokes("SetRoofsEnabled", "Invalidate"),
            "only soft asset invalidation may recheck expansion plans");
        check(calls.Count(m => m.Name == "MatchCatalogArt") == 1, "one guarded comparator in verified binary");
        check(calls.Count(m => m.Name == "UploadUpright") == 2, "only the two derived layer uploads");
        check(calls.Count(m => m.Name == "ReadLightingSheet") == 5, "only full atlas reads");
        check(calls.Count(m => m.Name == "ReadCatalogTile") == 1 &&
            calls.Count(m => m.Name.StartsWith("<Build>g__PixelsOf|", StringComparison.Ordinal)) == 1,
            "only local catalog reads move, day/night and English fallback stay intact");
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_RADIANCE_DLL") is not { Length: > 0 } rad) return;
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(rad))!);
        using var light = ModuleDefinition.ReadModule(rad, new ReaderParameters { AssemblyResolver = resolver });
        check(light.Mvid == StarDuo.Compatibility.LightingModules.Radiance, "Radiance test DLL");
        LightingMapReuse.BindSheetReads(light, typeof(LightingMapChecks), radiance: true);
        using var encoded = new MemoryStream();
        light.Write(encoded);
        encoded.Position = 0;
        using var patched = ModuleDefinition.ReadModule(encoded);
        var readSites = patched.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "ReadLightingSheet" })
                .Select(_ => m.DeclaringType.FullName+"."+m.Name)).Order().ToArray();
        check(readSites.SequenceEqual(new[] { "SDVRadiance.SheetReadback.Read", "SDVRadiance.WaterPaths.SheetPixels" }),
            "only Radiance water and atlas reads share the copy");
    }

    public static void ReadLightingSheet(object texture, object destination) { }
}
