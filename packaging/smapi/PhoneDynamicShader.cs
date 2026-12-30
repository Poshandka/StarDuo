using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

public static class PhoneDynamicShader
{
    // Only the inspected DynamicShader 1.1.0 binary uses this allocation and sampling layout.
    internal static readonly Guid SupportedModule = StarDuo.Compatibility.LightingModules.Dynamic;

    internal static bool TryApply(string modId, ModuleDefinition module)
    {
        if (modId != "Nook.DynamicShader" || module.Mvid != SupportedModule || !OperatingSystem.IsIOS()
            || !RadiancePerformanceCompatibility.Verified(module))
            return false;

        LightingKernelCompatibility.BindTileReads(module, typeof(xTile.ObjectModel.Component), dynamicShader: true);
        var renderer = module.GetType("DynamicShader.Core.Rendering.DepthOfFieldRenderer");
        const string scaleName = "stardewDisplaySampleScale";
        if (renderer.Fields.Any(field => field.Name == scaleName)) return false;
        var scale = new FieldDefinition(scaleName, FieldAttributes.Private, module.TypeSystem.Single);
        var allocate = renderer.Methods.Single(method => method.Name == "EnsureTargets");
        var draw = renderer.Methods.Single(method => method.Name == "Draw");
        var prepare = renderer.Fields.Single(field => field.Name == "_prepare");
        var allocation = allocate.Body.Instructions;
        var checkTargets = allocation.First(i => i.OpCode == OpCodes.Ldfld &&
            i.Operand is FieldReference { Name: "_depth" }).Previous;
        var halfReady = allocation.Single(i => i.OpCode == OpCodes.Stloc_2).Next;
        var release = allocation.Single(i => i.Operand is MethodReference { Name: "ReleaseTargets" }).Previous;
        var levels = draw.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "Level" }).ToArray();
        var blurSteps = draw.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_R4 && Equals(i.Operand, 1.69f))
            .Select(i => i.Next).ToArray(); // combined half-resolution and separate quarter-resolution passes
        if (levels.Length != 2 || blurSteps.Length != 2 || blurSteps.Any(i => i.OpCode != OpCodes.Div)) return false;
        renderer.Fields.Add(scale);

        var size = module.ImportReference(typeof(PhoneDynamicShader).GetMethod(nameof(SizeForDisplay))!);
        var il = allocate.Body.GetILProcessor();
        var halfWidth = new VariableDefinition(module.TypeSystem.Int32);
        var halfHeight = new VariableDefinition(module.TypeSystem.Int32);
        allocate.Body.Variables.Add(halfWidth);
        allocate.Body.Variables.Add(halfHeight);
        void BeforeTargetCheck(Instruction instruction) => il.InsertBefore(checkTargets, instruction);
        BeforeTargetCheck(il.Create(OpCodes.Ldarg_1)); // graphics device
        BeforeTargetCheck(il.Create(OpCodes.Ldarg_2)); // logical world width and height
        BeforeTargetCheck(il.Create(OpCodes.Ldarg_3));
        BeforeTargetCheck(il.Create(OpCodes.Ldarg_0));
        BeforeTargetCheck(il.Create(OpCodes.Ldfld, prepare));
        BeforeTargetCheck(il.Create(OpCodes.Ldloca, halfWidth));
        BeforeTargetCheck(il.Create(OpCodes.Ldloca, halfHeight));
        BeforeTargetCheck(il.Create(OpCodes.Ldarg_0));
        BeforeTargetCheck(il.Create(OpCodes.Ldflda, scale));
        BeforeTargetCheck(il.Create(OpCodes.Call, size));
        BeforeTargetCheck(il.Create(OpCodes.Brfalse, release));

        // A pinch can change the logical world size without changing a single
        // intermediate texture. Update the world coordinates used for blur
        // regions and retain the mod's disposal, format and preservation checks.
        foreach (var (name, argument) in new[] { ("_width", OpCodes.Ldarg_2), ("_height", OpCodes.Ldarg_3) })
        {
            BeforeTargetCheck(il.Create(OpCodes.Ldarg_0));
            BeforeTargetCheck(il.Create(argument));
            BeforeTargetCheck(il.Create(OpCodes.Stfld, renderer.Fields.Single(field => field.Name == name)));
        }
        il.InsertBefore(halfReady, il.Create(OpCodes.Ldloc, halfWidth));
        il.InsertBefore(halfReady, il.Create(OpCodes.Stloc_1));
        il.InsertBefore(halfReady, il.Create(OpCodes.Ldloc, halfHeight));
        il.InsertBefore(halfReady, il.Create(OpCodes.Stloc_2));

        // Blur steps are expressed in texture pixels. Keep their width in world
        // space when the intermediate texture has fewer pixels per tile.
        var drawing = draw.Body.GetILProcessor();
        foreach (var anchor in levels.Concat(blurSteps.Select(i => i.Next)))
        {
            drawing.InsertBefore(anchor, drawing.Create(OpCodes.Ldarg_0));
            drawing.InsertBefore(anchor, drawing.Create(OpCodes.Ldfld, scale));
            drawing.InsertBefore(anchor, drawing.Create(OpCodes.Mul));
        }
        ApplyGlCompatibility(module);
        AdaptRepaintedBuildings(module);
        ApplyPerspectiveAcceleration(module, renderer);
        PrepareMapTileCandidates(module);
        OptimizeLargeWaterSurfaces(module);
        if (Environment.GetEnvironmentVariable("STARDUO_TRACE_LIGHTING") == "1")
            TraceLighting(module);
        return true;
    }

    // No probes in ordinary play. Batches 0..7 and samples 8..15 use the
    // original layer rule, 16..23 the post-classification projection kind.
    private static void TraceLighting(ModuleDefinition module)
    {
        var timeline = typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.HostedTimeline");
        if (timeline?.GetMethod("BeginShaderSample") is not { } start ||
            timeline.GetMethod("EndShaderSample") is not { } stop) return;
        var begin = module.ImportReference(start);
        var end = module.ImportReference(stop);
        foreach (var t in module.GetTypes())
        foreach (var method in t.Methods.Where(m => m.HasBody))
        {
            int id = (t.Name,method.Name) switch
            {
                ("PerspectiveBatchRewriter","RewriteItems") => 0,
                ("PerspectiveBatchRewriter","ClassifyQuad") => 8,
                ("PerspectiveBatchRewriter","ApplyProjection") => 16,
                ("PerspectiveBatchRewriter","TryClassifyTile") => 24,
                ("MapTileDrawPatches","Prefix") => 25,
                ("PerspectiveBatchRewriter","PlaceUprightTile") => 26,
                ("PerspectiveBatchRewriter","ClipAtUprightBelow") => 27,
                ("TileGroundResolver","TryGetBaseRows") when method.Parameters.Count == 8 => 28,
                ("PerspectiveBatchRewriter","ApplyBatchEdits") => 40,
                ("DepthOfFieldRenderer","Draw") => 41,
                ("PerspectiveRenderer","OnDrawBatch") => 42,
                _ => -1
            };
            if (id < 0) continue;
            var body = method.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var first = body.Instructions[0];
            var index = new VariableDefinition(module.TypeSystem.Int32);
            var stamp = new VariableDefinition(module.TypeSystem.Int64);
            body.Variables.Add(index);
            body.Variables.Add(stamp);
            void Put(Instruction step) => il.InsertBefore(first,step);
            Put(il.Create(OpCodes.Ldc_I4, id));
            if (id == 0 || id == 8 || id == 16)
            {
                var value = method.Parameters.Single(a => a.Name == (id == 16 ? "quad" : "rule"));
                Put(il.Create(OpCodes.Ldarg,value));
                if (id == 16)
                    Put(il.Create(OpCodes.Ldfld,value.ParameterType.Resolve().Fields.Single(f=>f.Name=="Kind")));
                Put(il.Create(OpCodes.Add));
            }
            Put(il.Create(OpCodes.Dup));
            Put(il.Create(OpCodes.Stloc,index));
            Put(il.Create(OpCodes.Call,begin));
            Put(il.Create(OpCodes.Stloc,stamp));
            foreach (var ret in body.Instructions.Where(i=>i.OpCode==OpCodes.Ret).ToArray())
            {
                // Preserve branches to the return and any value on its stack.
                ret.OpCode = OpCodes.Ldloc;
                ret.Operand = stamp;
                il.InsertAfter(ret,il.Create(OpCodes.Ret));
                il.InsertAfter(ret,il.Create(OpCodes.Call,end));
                il.InsertAfter(ret,il.Create(OpCodes.Ldloc,index));
            }
            body.OptimizeMacros();
        }
    }

    private static readonly System.Reflection.FieldInfo? OcclusionFlag = typeof(xTile.Tiles.Tile).GetField("__StarDuo_MayOcclude");

    // Tile objects can move between maps or be shared by layers. A flag only
    // means "ask the mod"; its current renderer remains authoritative.
    public static void MarkTownTiles(System.Collections.Generic.IEnumerable<xTile.Tiles.Tile> tiles)
    {
        foreach (var tile in tiles)
            if (tile is not null) OcclusionFlag!.SetValue(tile, true);
    }

    private static void PrepareMapTileCandidates(ModuleDefinition module)
    {
        var shoreFlag = typeof(xTile.Tiles.Tile).GetField("__StarDuo_ShorePass");
        if (OcclusionFlag is null || shoreFlag is null) return;
        var town = module.GetType("DynamicShader.Core.Rendering.Perspective.TownOcclusion");
        var ctor = town.Methods.Single(m => m.IsConstructor && !m.IsStatic);
        var replaced = town.Fields.Single(f => f.Name == "_replaced");
        var mark = module.ImportReference(typeof(PhoneDynamicShader).GetMethod(nameof(MarkTownTiles))!);
        ctor.Body.SimplifyMacros();
        var il = ctor.Body.GetILProcessor();
        foreach (var ret in ctor.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            ret.OpCode = OpCodes.Ldarg_0;
            var tiles = il.Create(OpCodes.Ldfld, replaced);
            var call = il.Create(OpCodes.Call, mark);
            il.InsertAfter(ret, tiles);
            il.InsertAfter(tiles, call);
            il.InsertAfter(call, il.Create(OpCodes.Ret));
        }
        ctor.Body.OptimizeMacros();

        var coast = module.GetType("DynamicShader.Core.Rendering.Water.Ocean.OceanShoreTileSuppression");
        var shoreTiles = coast.Fields.Single(f => f.Name == "_tiles");
        foreach (var method in coast.Methods.Where(m => m.HasBody))
        {
            var changes = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Stsfld && i.Operand == shoreTiles).ToArray();
            if (changes.Length == 0) continue;
            method.Body.SimplifyMacros();
            var code = method.Body.GetILProcessor();
            foreach (var change in changes)
            {
                var next = change.Next;
                code.InsertBefore(next, code.Create(OpCodes.Ldsfld, shoreTiles));
                code.InsertBefore(next, code.Create(OpCodes.Ldnull));
                code.InsertBefore(next, code.Create(OpCodes.Cgt_Un));
                code.InsertBefore(next, code.Create(OpCodes.Volatile));
                code.InsertBefore(next, code.Create(OpCodes.Stsfld, module.ImportReference(shoreFlag)));
            }
            method.Body.OptimizeMacros();
        }
        module.GetType("DynamicShader.Core.Patches.MapTileDrawPatches").Fields.Add(
            new FieldDefinition("__StarDuo_HasTileCandidates", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault,
                module.TypeSystem.Boolean) { Constant = true });
    }

    private static void AdaptRepaintedBuildings(ModuleDefinition module)
    {
        var heights = module.GetType("DynamicShader.Core.Rendering.Perspective.PerspectiveTileHeights");
        var build = heights.Methods.Single(m => m.Name == "Build" && m.Parameters.Count == 2);
        build.Body.SimplifyMacros();
        var find = build.Body.Instructions.Single(i => i.Operand is MethodReference
            { Name: "Find", DeclaringType.Name: "MapBuildingCatalog" });
        var catalog = module.GetType("DynamicShader.Core.Rendering.Perspective.MapBuildingCatalog");
        var il = build.Body.GetILProcessor();
        var next = find.Next;
        // Find has already rejected incompatible map layouts. Modify only its
        // per-map result, before the mod derives both wall meshes and roof depths.
        il.InsertBefore(next, il.Create(OpCodes.Dup));
        il.InsertBefore(next, il.Create(OpCodes.Isinst, module.ImportReference(typeof(System.Collections.IList))));
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(next, il.Create(OpCodes.Call, heights.Properties.Single(p => p.Name == "Buildings").GetMethod));
        il.InsertBefore(next, il.Create(OpCodes.Callvirt, catalog.Properties.Single(p => p.Name == "RoofsEnabled").GetMethod));
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(next, il.Create(OpCodes.Ldfld, heights.Fields.Single(f => f.Name == "_sheetIds")));
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(next, il.Create(OpCodes.Ldfld, heights.Fields.Single(f => f.Name == "_sheetSemantics")));
        il.InsertBefore(next, il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.Apply))!)));
        IncludePaintedRoofInserts(module);
        FitOasisGround(module, build);
        LightingMapReuse.LocationName = location => (location as StardewValley.GameLocation)?.NameOrUniqueName;
        LightingMapReuse.SameInserts = PhoneBuildingRoofs.SameInserts;
        LightingMapReuse.Bind(module, build);
        LightingMapReuse.BindScan(module, heights);

        var objects = build.Body.Instructions.Single(i => i.Operand is MethodReference m
            && m.DeclaringType.Name == "UprightCatalog" && m.Name == "Find");
        var found = (MethodReference)objects.Operand;
        var asset = new VariableDefinition(module.TypeSystem.String);
        build.Body.Variables.Add(asset);
        il.InsertBefore(objects, il.Create(OpCodes.Dup));
        il.InsertBefore(objects, il.Create(OpCodes.Stloc, asset));
        var add = objects.Next;
        il.InsertBefore(add, il.Create(OpCodes.Ldloc, asset));
        il.InsertBefore(add, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(add, il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.FilterUprights))!)));
        il.InsertBefore(add, il.Create(OpCodes.Castclass, found.ReturnType));
        build.Body.OptimizeMacros();
    }

    // Called only on the inspected module. Keep the cache local to the mod's
    // map builder; a changed map must never inherit a corrected grid merely
    // because its terrain signature is the same.
    private static void FitOasisGround(ModuleDefinition module, MethodDefinition build)
    {
        const string ns = "DynamicShader.Core.Rendering.Perspective.";
        var cache = module.GetType(ns + "TerrainElevationCache");
        var terrain = module.GetType(ns + "TerrainElevation");
        var profile = module.ImportReference(typeof(OasisGround));
        var cachedProfile = new FieldDefinition("stardewOasis", FieldAttributes.Assembly, profile);
        cache.Fields.Add(cachedProfile);
        var profileForMap = new VariableDefinition(profile);
        build.Body.Variables.Add(profileForMap);
        var il = build.Body.GetILProcessor();
        var next = build.Body.Instructions.Single(i => i.Operand is FieldReference { Name: "_terrainCache" }).Next;
        void Emit(Instruction i) => il.InsertBefore(next, i);
        // Stack already contains the cache argument for TileGroundResolver.Build.
        Emit(il.Create(OpCodes.Ldarg_1));
        Emit(il.Create(OpCodes.Ldarg_2));
        Emit(il.Create(OpCodes.Ldarg_0));
        Emit(il.Create(OpCodes.Call, build.DeclaringType.Properties.Single(p => p.Name == "UseTerrain").GetMethod));
        Emit(il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.BindOasis))!)));
        Emit(il.Create(OpCodes.Stloc, profileForMap));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Ldfld, cachedProfile));
        Emit(il.Create(OpCodes.Ldloc, profileForMap));
        Emit(il.Create(OpCodes.Beq, next));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Callvirt, cache.Methods.Single(m => m.Name == "Clear")));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Ldloc, profileForMap));
        Emit(il.Create(OpCodes.Stfld, cachedProfile));

        // Correct the corners once, after Solve and before caching. Both
        // the mod's Sample and the accelerated ground grid reference them.
        var fit = new MethodDefinition("stardewFitOasis", MethodAttributes.Assembly, module.TypeSystem.Void);
        fit.Parameters.Add(new ParameterDefinition(profile));
        terrain.Methods.Add(fit);
        var body = fit.Body.GetILProcessor();
        body.Emit(OpCodes.Ldarg_1);
        foreach (string name in new[] { "Width", "Height", "<GullyCells>k__BackingField", "_corners" })
        {
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldfld, terrain.Fields.Single(f => f.Name == name));
        }
        body.Emit(OpCodes.Call, module.ImportReference(typeof(OasisGround).GetMethod(nameof(OasisGround.Fit))!));
        body.Emit(OpCodes.Ret);

        var solve = cache.Methods.Single(m => m.Name == "GetOrSolve").Body;
        solve.SimplifyMacros();
        il = solve.GetILProcessor();
        next = solve.Instructions.Single(i => i.Operand is MethodReference { Name: "Solve", DeclaringType.Name: "TerrainElevation" }).Next;
        Emit(il.Create(OpCodes.Ldarg_0));
        Emit(il.Create(OpCodes.Ldfld, cachedProfile));
        Emit(il.Create(OpCodes.Brfalse, next));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Brfalse, next));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Ldarg_0));
        Emit(il.Create(OpCodes.Ldfld, cachedProfile));
        Emit(il.Create(OpCodes.Call, fit));
        solve.OptimizeMacros();

        var camera = module.GetType(ns + "PerspectiveCamera").Methods.Single(m => m.Name == "AfterUpdate").Body;
        camera.SimplifyMacros();
        var horizontal = camera.Instructions.Single(i => i.Operand is MethodReference { Name: "FollowHorizontally" });
        var vertical = camera.Instructions.Single(i => i.Operand is MethodReference { Name: "FollowBottom" });
        var projection = camera.Variables.Single(v => v.VariableType.Name == "PerspectiveProjection");
        var location = camera.Variables.Single(v => v.VariableType.FullName == "StardewValley.GameLocation");
        var x = (VariableDefinition)horizontal.Next.Operand;
        var y = (VariableDefinition)vertical.Next.Operand;
        var compare = horizontal.Next.Next;
        if (compare.OpCode != OpCodes.Ldloc || compare.Operand != x)
            throw new InvalidOperationException("Unexpected DynamicShader camera comparison.");
        // The wider-than-map branch also targets this instruction. Preserve
        // the branch target and let the mod record/restore its own camera.
        il = camera.GetILProcessor();
        next = compare.Next;
        compare.OpCode = OpCodes.Ldloc;
        compare.Operand = location;
        Emit(il.Create(OpCodes.Ldloca, projection));
        Emit(il.Create(OpCodes.Ldfld, projection.VariableType.Resolve().Fields.Single(f => f.Name == "Strength")));
        Emit(il.Create(OpCodes.Ldloca, x));
        Emit(il.Create(OpCodes.Ldloca, y));
        Emit(il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.FollowOasis))!)));
        Emit(il.Create(OpCodes.Ldloc, x));
        camera.OptimizeMacros();

        // Keep WorldToScreen and UnprojectGround on the same projection.
        var ctor = projection.VariableType.Resolve().Methods.Single(m => m.IsConstructor && !m.IsStatic);
        il = ctor.Body.GetILProcessor();
        // Both branches of the constructor end at this store. Apply the
        // shared framing before the mod derives its overscan and inverse.
        next = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference { Name: "Magnify" }).Next;
        Emit(il.Create(OpCodes.Ldarg, ctor.Parameters[0]));
        Emit(il.Create(OpCodes.Ldarg, ctor.Parameters[1]));
        Emit(il.Create(OpCodes.Ldarg, ctor.Parameters[3]));
        foreach (string name in new[] { "CenterX", "Magnify" })
        {
            Emit(il.Create(OpCodes.Ldarg_0));
            Emit(il.Create(OpCodes.Ldflda, ctor.DeclaringType.Fields.Single(f => f.Name == name)));
        }
        Emit(il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.FocusOasis))!)));
    }

    private static void IncludePaintedRoofInserts(ModuleDefinition module)
    {
        var pass = module.GetType("DynamicShader.Core.Rendering.Perspective.GroundResolution.AnnotatedAreaPass");
        var method = pass.Methods.Single(m => m.Name == "ApplyBuildings");
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var offset = body.Instructions.Single(i => i.Operand is MethodReference { Name: "OffsetOf" });
        var membership = body.Instructions.Single(i => i.Operand is MethodReference { Name: "IsBuildingPart" });
        var standing = body.Instructions.Single(i => i.Operand is MethodReference { Name: "StandingBase" });
        var roof = body.Instructions.First(i => i.Operand is MethodReference { Name: "get_RoofLine" });
        var sheet = body.Instructions.First(i => i.Operand is FieldReference { Name: "SheetId" });
        var tile = (FieldReference)membership.Previous.Previous.Previous.Operand;
        var regular = offset.Next.Next;
        var anchor = standing.Previous.Previous.Previous;
        if (offset.Next.OpCode != OpCodes.Stloc || membership.Next.OpCode != OpCodes.Stloc
            || tile.Name != "TileIndex" || anchor.OpCode != OpCodes.Ldarg ||
            roof.Previous.Operand is not VariableDefinition rect || sheet.Next.Next.Next.Operand is not VariableDefinition sheetId)
            throw new InvalidOperationException("Unexpected DynamicShader building membership loop.");

        // The mod already rejected Back layers and empty cells before OffsetOf.
        // Override the sheet's flat/terrain rule only for a verified facade insert.
        // Standing-base conflicts, loose objects, ownership, sorting and roof emission
        // still go through the same instructions as an ordinary annotated building tile.
        void Add(Instruction instruction) => il.InsertBefore(regular, instruction);
        Add(il.Create(OpCodes.Ldloca, rect));
        Add(il.Create(OpCodes.Call, (MethodReference)roof.Operand));
        Add(il.Create(OpCodes.Ldloc, (VariableDefinition)offset.Previous.Operand)); // cell
        Add(il.Create(OpCodes.Ldloc, sheetId));
        Add(il.Create(OpCodes.Ldloc, (VariableDefinition)offset.Previous.Previous.Operand)); // layer
        Add(il.Create(OpCodes.Ldfld, tile));
        Add(il.Create(OpCodes.Ldloc, (VariableDefinition)offset.Previous.Operand));
        Add(il.Create(OpCodes.Ldelem_I4));
        Add(il.Create(OpCodes.Call, module.ImportReference(typeof(PhoneBuildingRoofs).GetMethod(nameof(PhoneBuildingRoofs.IsRoofInsert))!)));
        Add(il.Create(OpCodes.Brfalse, regular));
        Add(il.Create(OpCodes.Ldc_I4_1));
        Add(il.Create(OpCodes.Stloc, (VariableDefinition)membership.Next.Operand));
        Add(il.Create(OpCodes.Br, anchor));
        body.OptimizeMacros();
    }

    private static void OptimizeLargeWaterSurfaces(ModuleDefinition module)
    {
        var type = module.GetType("DynamicShader.Core.Rendering.Water.WaterReflectionTargets");
        var ensure = type.Methods.Single(method => method.Name == "Ensure" && method.Parameters.Count == 4);
        var divisor = ensure.Parameters[3];
        var first = ensure.Body.Instructions[0];
        var il = ensure.Body.GetILProcessor();
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_3));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_S, divisor));
        il.InsertBefore(first, il.Create(OpCodes.Call,
            module.ImportReference(typeof(PhoneDynamicShader).GetMethod(nameof(WaterSurfaceDivisor))!)));
        il.InsertBefore(first, il.Create(OpCodes.Starg_S, divisor));
        // Read the actual allocations after Ensure returns, including a failed
        // allocation which may leave no surface. Keep its bool on the IL stack.
        foreach (var ret in ensure.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            ret.OpCode = OpCodes.Ldarg_0;
            var read = il.Create(OpCodes.Ldfld,type.Fields.Single(f => f.Name == "_surfaceOutput"));
            il.InsertAfter(ret,read);
            var report = il.Create(OpCodes.Call,module.ImportReference(typeof(PhoneDynamicShader).GetMethod(nameof(ObserveWater))!));
            il.InsertAfter(read,report);
            il.InsertAfter(report,il.Create(OpCodes.Ret));
        }
    }

    // The compositor maps its result using the actual texture dimensions.
    // Keep the world and reflection-source geometry at the original scale.
    public static int WaterSurfaceDivisor(int width, int height, int preferred)
    {
        var scene=StardewValley.Game1.game1?.screen;
        bool related=scene is not null && !StardewValley.Game1.game1.takingMapScreenshot &&
            ((width==scene.Width && height==scene.Height) || (width==scene.ActualWidth && height==scene.ActualHeight));
        int reference=related?Math.Max(scene!.Width,scene.Height):Math.Max(width,height);
        int divisor=reference<1600?Math.Max(1,preferred):preferred==1?2:Math.Max(3,preferred);
        if(!related)return divisor;
        return (int)Math.Ceiling(divisor*Math.Max((double)width/scene!.ActualWidth,(double)height/scene.ActualHeight)-1e-9);
    }

    public static void ObserveWater(RenderTarget2D? target) => RadiancePerformanceCompatibility.ObserveEffect(4,target);

    private static void ApplyGlCompatibility(ModuleDefinition module)
    {
        var converter = module.GetType("DynamicShader.Core.Rendering.SingleChannelTarget");
        var load = converter.Methods.Single(method => method.Name == "Load");
        var resolve = load.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "SDL_GL_GetProcAddress" });
        resolve.Operand = module.ImportReference(typeof(PhoneDynamicShader).GetMethod(nameof(ResolveShadowEntryPoint))!);

        // Only the lighting mask is safe to store as R8 on ANGLE. The world
        // shadow pass's single-channel blend leaves black tiles on this backend.
        var pool = module.GetType("DynamicShader.Core.Rendering.RenderTargetPool");
        var rebuild = pool.Methods.Single(method => method.Name == "RebuildShadowTargets");
        var singleChannelWorld = rebuild.Body.Instructions.Single(i =>
            i.Operand is MethodReference { Name: "get_SingleChannelShadows", HasThis: false });
        singleChannelWorld.OpCode = OpCodes.Ldc_I4_0;
        singleChannelWorld.Operand = null;
    }

    [DllImport("__Internal", EntryPoint = "starduo_gl_proc")]
    private static extern IntPtr GetGlProc(string name);

    public static IntPtr ResolveShadowEntryPoint(string name) => GetGlProc(name switch
    {
        "glTexParameteriv" => "StardewShadowTexParameteriv",
        "glBindFramebuffer" => "StardewShadowBindFramebuffer",
        _ => name,
    });

    private static void ApplyPerspectiveAcceleration(ModuleDefinition module, TypeDefinition depthRenderer)
    {
        const string modNamespace = "DynamicShader.Core.Rendering.Perspective.";
        var native = typeof(SpriteBatch).Assembly.GetType("Microsoft.Xna.Framework.Graphics.HostedDynamicShader");
        if (native is null)
            return;

        LightingMapReuse.BindSheetReads(module, native);
        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SHADOW_SURFACES") != "1" &&
            native.GetMethod("TryShadowSurface") is { IsStatic: true } surface)
            LightingKernelCompatibility.BindShadowSurface(module, module.ImportReference(surface));
        LightingKernelCompatibility.Apply(module,
            native.Assembly.GetType("Microsoft.Xna.Framework.Graphics.HostedLightingKernels"));

        // Use the same batch items and by-ref vertices directly. Avoid dispatch
        // through emitted delegates for each quad in the interpreted mod.
        var accessType = module.GetType(modNamespace + "SpriteBatcherAccess");
        if (native.GetMethod("WriteQuad") != null)
            BindBatchAccess(module, accessType, native);
        var rewriter = module.GetType(modNamespace + "PerspectiveBatchRewriter");
        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_TILE_INPUTS") != "1")
            LightingKernelCompatibility.BindTileInputs(module, rewriter, native);
        foreach (var method in rewriter.Methods.Concat(depthRenderer.Methods).Where(method => method.HasBody))
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.Operand is not MethodReference { Name: "Invoke", HasThis: true } invoke || invoke.Parameters.Count != 1 ||
                instruction.Previous?.Previous is not { Operand: FieldReference access } load || load.OpCode != OpCodes.Ldsfld ||
                access.DeclaringType.FullName != modNamespace + "SpriteBatcherAccess" ||
                access.Name is not ("TopLeft" or "TopRight" or "BottomLeft" or "BottomRight" or "GetTexture" or "GetSortKey"))
                continue;

            load.OpCode = OpCodes.Nop;
            load.Operand = null;
            instruction.OpCode = OpCodes.Call;
            instruction.Operand = module.ImportReference(native.GetMethod(access.Name)!);
        }

        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_FOREST_BATCHES") != "1" &&
            native.GetMethod("MergeTileEdit") is { } merge)
            MoveTileEditCopies(module, rewriter, merge);

        if (native.GetMethod("GetAtlasTile") is { } atlas)
            MoveAtlasLookup(module, rewriter, atlas);

        var projection = module.GetType(modNamespace + "PerspectiveProjection");
        void ReplaceProjection(string source, string target, params string[] fields)
        {
            var method = projection.Methods.Single(method => method.Name == source);
            method.Body = new MethodBody(method);
            var il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            foreach (var name in fields)
            {
                var field = projection.Fields.Single(field => field.Name == name);
                if (!field.IsStatic)
                    il.Emit(OpCodes.Ldarg_0);
                il.Emit(field.IsStatic ? OpCodes.Ldsfld : OpCodes.Ldfld, field);
            }
            il.Emit(OpCodes.Call, module.ImportReference(native.GetMethod(target)!));
            il.Emit(OpCodes.Ret);
        }
        ReplaceProjection("Apply", "ApplyProjection", "CenterX", "CenterY", "Strength", "Magnify", "EncodeDepth");
        ReplaceProjection("ApplyWithScale", "ApplyScale", "CenterX", "CenterY", "Magnify", "EncodeDepth");
        MovePerspectiveGeometry(module, native, rewriter, projection);
        if (native.Assembly.GetType("Microsoft.Xna.Framework.Graphics.HostedRoofMesh") is { } roofMesh)
        {
            BatchRoofTiles(module, rewriter, projection, roofMesh);
            if (roofMesh.GetMethod("BeginFacade") != null)
                PhoneBuildingProjection.Apply(module, rewriter, projection, roofMesh);
        }
        MoveDepthRecording(module, native, depthRenderer, projection);
        if ((native.GetMethod("MarkProjectedDepth") ?? native.GetMethod("MarkDepthVisibility")) is { } visibility)
            DeferDepthSurfaces(module, depthRenderer, visibility);
        if (native.GetMethod("PackDepthVertices") is { } packDepth)
            PackDepthBatches(module, depthRenderer, packDepth);
        CacheMapRows(module, native, module.GetType(modNamespace + "TileGroundResolver"));
        BatchDepthOfFieldRegions(module, native, depthRenderer);
        if (native.GetMethod("GetWorldScale") is { } worldScale)
            ApplyCompositeCamera(module, native, worldScale);
        var terrain = module.GetType(modNamespace + "TerrainElevation");
        if (native.GetMethod("ProjectBackgroundTiles") is { } projectTiles && native.GetMethod("SampleTerrain") is { } sampleTerrain)
        {
            var sample = terrain.Methods.Single(method => method.Name == "Sample" && method.Parameters.Count == 4);
            sample.Body = new MethodBody(sample);
            var il = sample.Body.GetILProcessor();
            foreach (var parameter in sample.Parameters)
                il.Emit(OpCodes.Ldarg, parameter);
            foreach (var field in new[] { "Width", "Height", "_corners", "_cellFloor", "_cellFloorBottom" })
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, terrain.Fields.Single(f => f.Name == field));
            }
            il.Emit(OpCodes.Call, module.ImportReference(sampleTerrain));
            il.Emit(OpCodes.Ret);
            BatchBackgroundTiles(module, rewriter, projection, terrain, projectTiles);
        }
    }

    // The supported rewriter walks the edit span twice. Leave the entire
    // emission loop (including its finally), span lifetime and index ordering
    // intact. Replace only the two copy runs and tail store in the second loop.
    private static void MoveTileEditCopies(ModuleDefinition module, TypeDefinition rewriter, System.Reflection.MethodInfo merge)
    {
        var method = rewriter.Methods.Single(m => m.Name == "ApplyBatchEdits");
        var body = method.Body;
        var copies = body.Instructions.Where(i => i.Operand is MethodReference
            { Name: "Copy", DeclaringType.FullName: "System.Array" }).ToArray();
        if (copies.Length != 4) return;
        var code = body.Instructions;
        var start = code.IndexOf(copies[0]) - 11;
        if (start < 0 || start + 52 >= code.Count) return;
        var loop = code.Skip(start).Take(52).ToArray();
        if (loop[1].Operand is not FieldReference { Name: "Index" } index ||
            loop[17].Operand is not FieldReference { Name: "OutputEnd" } outputEnd ||
            loop[8].Operand is not FieldReference { Name: "_batchOrder" } order ||
            loop[27] != copies[1] || loop[43].OpCode != OpCodes.Stelem_Ref ||
            code.Any(i => i.Operand is Instruction target && loop.Contains(target))) return;

        body.SimplifyMacros();
        // Resolve slots from the verified reads, including the managed ref
        // into the span. No extra edit list, temporary array or pinned object.
        if (loop[0].Operand is not VariableDefinition edit ||
            loop[5].Operand is not VariableDefinition items ||
            loop[2].Operand is not VariableDefinition source ||
            loop[18].Operand is not VariableDefinition replacement ||
            loop[9].Operand is not VariableDefinition write ||
            loop[34].Operand is not VariableDefinition recycled) return;
        var il = body.GetILProcessor();
        void Add(Instruction item) => il.InsertBefore(loop[0], item);
        Add(il.Create(OpCodes.Ldloc, items));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, order));
        Add(il.Create(OpCodes.Ldloc, edit));
        Add(il.Create(OpCodes.Ldfld, index));
        Add(il.Create(OpCodes.Ldloc, edit));
        Add(il.Create(OpCodes.Ldfld, outputEnd));
        foreach (var cursor in new[] { source, replacement, write, recycled })
            Add(il.Create(OpCodes.Ldloca, cursor));
        Add(il.Create(OpCodes.Call, module.ImportReference(merge)));
        foreach (var item in loop) il.Remove(item);
        body.OptimizeMacros();
    }

    private static void MoveAtlasLookup(ModuleDefinition module, TypeDefinition rewriter, System.Reflection.MethodInfo atlas)
    {
        var classify = rewriter.Methods.Single(m => m.Name == "TryClassifyTile");
        classify.Body.SimplifyMacros();
        var body = classify.Body.Instructions;
        var first = body.Single(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference { Name: "Cell" }).Next;
        var columns = body.Single(i => i.Operand is FieldReference { Name: "Columns" }).Next;
        var semantics = body.SkipWhile(i => i != first).First(i => i.Operand is FieldReference { Name: "Semantics" }).Previous;
        var index = body.SkipWhile(i => i != columns).First(i => i.Operand is FieldReference { Name: "Emission" }).Previous.Previous;
        if (columns.OpCode != OpCodes.Stloc || index.OpCode != OpCodes.Stloc)
            return;

        // Keep the mod's original columns selection, including its atlas-width
        // fallback. Compute the tile index from all four live UVs on the renderer.
        var minUv = body.SkipWhile(i => i != first).TakeWhile(i => i != semantics).ToArray();
        var arithmetic = body.SkipWhile(i => i != columns.Next).TakeWhile(i => i != index).ToArray();
        var il = classify.Body.GetILProcessor();
        foreach (var i in minUv.Concat(arithmetic)) il.Remove(i);
        void Add(Instruction i) => il.InsertBefore(index, i);
        Add(il.Create(OpCodes.Ldarg, classify.Parameters.Single(p => p.Name == "texture")));
        Add(il.Create(OpCodes.Ldloc, (VariableDefinition)columns.Operand));
        foreach (string name in new[] { "tl", "tr", "bl", "br" })
            Add(il.Create(OpCodes.Ldarg, classify.Parameters.Single(p => p.Name == name)));
        Add(il.Create(OpCodes.Call, module.ImportReference(atlas)));
        classify.Body.OptimizeMacros();
    }

    private static void BindBatchAccess(ModuleDefinition module, TypeDefinition access, Type native)
    {
        var init = access.Methods.Single(m => m.IsConstructor && m.IsStatic);
        var il = init.Body.GetILProcessor();
        var body = init.Body.Instructions;
        var first = body.Single(i => i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference { Name: "ItemType" }).Next;
        var end = body.Single(i => i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference { Name: "CreateItem" }).Next;
        if (end.OpCode != OpCodes.Ldtoken || end.Operand is not TypeReference { Name: "SpriteBatch" })
            return;

        // Preserve its type and reflection metadata. Only replace the construction
        // of its private field readers, writers and batch-item factory.
        var old = body.SkipWhile(i => i != first).TakeWhile(i => i != end).ToArray();
        var fields = old.Where(i => i.OpCode == OpCodes.Stsfld).Select(i => ((FieldReference)i.Operand).Resolve()).ToArray();
        if (fields.Length != 13 || fields.Any(f => native.GetMethod(f.Name) == null))
            return;
        foreach (var field in fields)
        {
            var target = native.GetMethod(field.Name)!;
            var create = new MethodReference(".ctor", module.TypeSystem.Void, field.FieldType) { HasThis = true };
            create.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            create.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
            il.InsertBefore(first, il.Create(OpCodes.Ldnull));
            il.InsertBefore(first, il.Create(OpCodes.Ldftn, module.ImportReference(target)));
            il.InsertBefore(first, il.Create(OpCodes.Newobj, create));
            il.InsertBefore(first, il.Create(OpCodes.Stsfld, field));
        }
        foreach (var instruction in old)
            il.Remove(instruction);

        var getBatcher = access.Methods.Single(m => m.Name == "GetBatcher");
        getBatcher.Body = new MethodBody(getBatcher);
        il = getBatcher.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, module.ImportReference(native.GetMethod("GetBatcher")!));
        il.Emit(OpCodes.Ret);
    }

    private static void ApplyCompositeCamera(ModuleDefinition module, Type native, System.Reflection.MethodInfo worldScale)
    {
        var method = module.GetType("DynamicShader.Core.Rendering.ScreenCompositeRenderer").Methods.Single(m => m.Name == "TryDraw");
        var il = method.Body.GetILProcessor();
        var instructions = method.Body.Instructions;
        var setHud = instructions.Single(i => i.Operand is FieldReference { Name: "_uiTexture" }).Next;
        var useHud = setHud.Next;
        var draw = instructions.Single(i => i.Operand is MethodReference { Name: "Draw", DeclaringType.Name: "SpriteBatch" });
        var begin = instructions.Single(i => i.Operand is MethodReference { Name: "Begin", DeclaringType.Name: "SpriteBatch" });
        var drawArguments = instructions.SkipWhile(i => i != begin).TakeWhile(i => i != draw).ToArray();
        var originalPosition = drawArguments.First(i => i.Operand is MethodReference { Name: "get_Zero", DeclaringType.Name: "Vector2" });
        var zoom = method.Parameters.Single(p => p.Name == "zoom");
        var originalScale = drawArguments.Single(i => i.Operand == zoom);
        var offset = new VariableDefinition(module.ImportReference(typeof(Microsoft.Xna.Framework.Vector2)));
        var scale = new VariableDefinition(module.TypeSystem.Single);
        method.Body.Variables.Add(offset);
        method.Body.Variables.Add(scale);
        il.InsertBefore(setHud, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(setHud, il.Create(OpCodes.Ldarg, zoom));
        il.InsertBefore(setHud, il.Create(OpCodes.Ldloca, offset));
        il.InsertBefore(setHud, il.Create(OpCodes.Call, module.ImportReference(worldScale)));
        il.InsertBefore(setHud, il.Create(OpCodes.Stloc, scale));
        il.InsertBefore(useHud, il.Create(OpCodes.Ldarg, zoom));
        il.InsertBefore(useHud, il.Create(OpCodes.Ldloc, scale));
        il.InsertBefore(useHud, il.Create(OpCodes.Call, module.ImportReference(native.GetMethod("CompositeHudTexture")!)));
        originalPosition.OpCode = originalScale.OpCode = OpCodes.Ldloc;
        originalPosition.Operand = offset;
        originalScale.Operand = scale;
        // The early return leaves the game's stock compositor in charge. The
        // successful return runs after the mod has restored all sampler states.
        var success = instructions.Last();
        if (success.OpCode != OpCodes.Ret || success.Previous.OpCode != OpCodes.Ldc_I4_1)
            throw new InvalidOperationException("Unexpected DynamicShader screen compositor return.");
        foreach (var parameter in new[] { method.Parameters[0], method.Parameters[2], method.Parameters[4], zoom })
            il.InsertBefore(success, il.Create(OpCodes.Ldarg, parameter));
        il.InsertBefore(success, il.Create(OpCodes.Ldloc, scale));
        il.InsertBefore(success, il.Create(OpCodes.Call, module.ImportReference(native.GetMethod("DrawZoomHud")!)));
    }

    private static void BatchBackgroundTiles(ModuleDefinition module, TypeDefinition rewriter, TypeDefinition projection,
        TypeDefinition terrain, System.Reflection.MethodInfo projectTiles)
    {
        var terrainDataType = projectTiles.GetParameters()[3].ParameterType;
        var terrainData = new FieldDefinition("stardewGroundTerrain", FieldAttributes.Assembly | FieldAttributes.InitOnly,
            module.ImportReference(terrainDataType));
        terrain.Fields.Add(terrainData);
        var ctor = terrain.Methods.Single(m => m.IsConstructor && !m.IsStatic);
        var ctorIl = ctor.Body.GetILProcessor();
        var ret = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
        void Capture(Instruction i) => ctorIl.InsertBefore(ret, i);
        Capture(ctorIl.Create(OpCodes.Ldarg_0));
        foreach (var name in new[] { "Width", "Height", "_corners", "_cellFloor", "_cellFloorBottom" })
        {
            Capture(ctorIl.Create(OpCodes.Ldarg_0));
            Capture(ctorIl.Create(OpCodes.Ldfld, terrain.Fields.Single(f => f.Name == name)));
        }
        Capture(ctorIl.Create(OpCodes.Ldarg_0));
        Capture(ctorIl.Create(OpCodes.Call, terrain.Properties.Single(p => p.Name == "GullyCells").GetMethod));
        Capture(ctorIl.Create(OpCodes.Newobj, module.ImportReference(terrainDataType.GetConstructors().Single())));
        Capture(ctorIl.Create(OpCodes.Stfld, terrainData));
        var rewrite = rewriter.Methods.Single(method => method.Name == "RewriteItems");
        var body = rewrite.Body;
        var il = body.GetILProcessor();
        // The inspected loop reads items[index] and compares index against the
        // active batch count. Keep its regular body for each exceptional sprite.
        var loop = body.Instructions.Single(i => i.OpCode == OpCodes.Blt &&
            i.Operand is Instruction { OpCode.Code: Code.Ldloc_1, Next.Operand: VariableDefinition });
        var regular = (Instruction)loop.Operand;
        var index = (VariableDefinition)regular.Next.Operand;
        var initialize = body.Instructions.Single(i => i.Operand == rewrite.Parameters[3] && i.Next.Operand == index);
        var hasAnchors = (VariableDefinition)initialize.Previous.Operand;
        var fast = new VariableDefinition(module.TypeSystem.Boolean);
        var heights = new VariableDefinition(terrainData.FieldType);
        body.Variables.Add(fast);
        body.Variables.Add(heights);
        FieldDefinition Field(string name) => rewriter.Fields.Single(f => f.Name == name);
        void Setup(Instruction i) => il.InsertBefore(initialize, i);
        Setup(il.Create(OpCodes.Ldc_I4_0));
        Setup(il.Create(OpCodes.Stloc, fast));
        Setup(il.Create(OpCodes.Ldloca, heights));
        Setup(il.Create(OpCodes.Initobj, heights.VariableType));
        // Sorted batches can interleave simple sprites, anchors, terrain, and
        // building edits. Prepare the camera once and resume the original loop
        // at each exception. Overlay batches have separate sort-key rules.
        var rule = rewrite.Parameters[2].ParameterType.Resolve();
        int Rule(string name) => (int)rule.Fields.Single(f => f.Name == name).Constant;
        var sorted = projectTiles.DeclaringType?.GetNestedType("SortedUprights");
        var sprites = sorted == null ? null : new VariableDefinition(module.ImportReference(sorted));
        var checkTint = il.Create(OpCodes.Ldsfld, Field("TintObjects"));
        if (sprites != null)
        {
            body.Variables.Add(sprites);
            Setup(il.Create(OpCodes.Ldarg, rewrite.Parameters[2]));
            Setup(il.Create(OpCodes.Ldc_I4, Rule("Sorted")));
            Setup(il.Create(OpCodes.Beq, checkTint));
        }
        Setup(il.Create(OpCodes.Ldarg, rewrite.Parameters[2]));
        Setup(il.Create(OpCodes.Ldc_I4, Rule("Ground")));
        Setup(il.Create(OpCodes.Bne_Un, initialize));
        Setup(il.Create(OpCodes.Ldloc, hasAnchors));
        Setup(il.Create(OpCodes.Brtrue, initialize));
        Setup(checkTint);
        Setup(il.Create(OpCodes.Brtrue, initialize));
        Setup(il.Create(OpCodes.Ldsfld, Field("DumpFrames")));
        Setup(il.Create(OpCodes.Ldc_I4_0));
        Setup(il.Create(OpCodes.Bgt, initialize));
        Setup(il.Create(OpCodes.Ldarg_0));
        Setup(il.Create(OpCodes.Ldflda, Field("Projection")));
        Setup(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == "Width")));
        Setup(il.Create(OpCodes.Ldc_I4_S, (sbyte)65));
        Setup(il.Create(OpCodes.Ble, initialize)); // retain the mod's full-screen overlay check on tiny targets
        Setup(il.Create(OpCodes.Ldc_I4_1));
        Setup(il.Create(OpCodes.Stloc, fast));
        Setup(il.Create(OpCodes.Ldarg_0));
        Setup(il.Create(OpCodes.Ldfld, Field("Terrain")));
        var prepare = il.Create(OpCodes.Ldarg, rewrite.Parameters[2]);
        Setup(il.Create(OpCodes.Brfalse, sprites == null ? initialize : prepare));
        Setup(il.Create(OpCodes.Ldarg_0));
        Setup(il.Create(OpCodes.Ldfld, Field("Terrain")));
        Setup(il.Create(OpCodes.Ldfld, terrainData));
        Setup(il.Create(OpCodes.Stloc, heights));

        void Camera(Action<Instruction> emit)
        {
            emit(il.Create(OpCodes.Ldloc, heights));
            foreach (var field in new[] { Field("PadX"), Field("PadTop"), Field("ViewportX"), Field("ViewportY") })
            {
                emit(il.Create(OpCodes.Ldarg_0));
                emit(il.Create(OpCodes.Ldfld, field));
            }
            foreach (var name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
            {
                emit(il.Create(OpCodes.Ldarg_0));
                emit(il.Create(OpCodes.Ldflda, Field("Projection")));
                emit(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == name)));
            }
            emit(il.Create(OpCodes.Ldarg_0));
            emit(il.Create(OpCodes.Ldfld, Field("ElevationReference")));
            emit(il.Create(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth")));
        }
        if (sprites != null)
        {
            Setup(prepare);
            Setup(il.Create(OpCodes.Ldc_I4, Rule("Sorted")));
            Setup(il.Create(OpCodes.Bne_Un, initialize));
            Camera(Setup);
            Setup(il.Create(OpCodes.Ldarg_0));
            Setup(il.Create(OpCodes.Ldfld, Field("GroundTextures")));
            Setup(il.Create(OpCodes.Ldarg_0));
            Setup(il.Create(OpCodes.Ldfld, Field("_uprightAnchors")));
            Setup(il.Create(OpCodes.Ldarg, rewrite.Parameters[1])); // SpriteSortMode
            Setup(il.Create(OpCodes.Newobj, module.ImportReference(sorted!.GetConstructors().Single())));
            Setup(il.Create(OpCodes.Stloc, sprites));
        }

        var first = il.Create(OpCodes.Ldloc, fast);
        il.InsertBefore(regular, first);
        loop.Operand = first;
        void Run(Instruction i) => il.InsertBefore(regular, i);
        Run(il.Create(OpCodes.Brfalse, regular));
        var ground = il.Create(OpCodes.Ldloc_1);
        var advance = il.Create(OpCodes.Stloc, index);
        if (sprites != null)
        {
            Run(il.Create(OpCodes.Ldarg, rewrite.Parameters[2]));
            Run(il.Create(OpCodes.Ldc_I4, Rule("Sorted")));
            Run(il.Create(OpCodes.Bne_Un, ground));
            Run(il.Create(OpCodes.Ldloca, sprites));
            Run(il.Create(OpCodes.Ldloc_1));
            Run(il.Create(OpCodes.Ldloc, index));
            Run(il.Create(OpCodes.Ldloc_0));
            Run(il.Create(OpCodes.Call, module.ImportReference(sorted!.GetMethod("Project")!)));
            Run(il.Create(OpCodes.Br, advance));
        }
        Run(ground); // SpriteBatchItem[]
        Run(il.Create(OpCodes.Ldloc, index));
        Run(il.Create(OpCodes.Ldloc_0)); // active count
        Camera(Run);
        Run(il.Create(OpCodes.Call, module.ImportReference(projectTiles)));
        Run(advance);
        Run(il.Create(OpCodes.Ldloc, index));
        Run(il.Create(OpCodes.Ldloc_0));
        Run(il.Create(OpCodes.Bge, loop.Next));
        if (projectTiles.DeclaringType?.GetMethod("TryDrawGroundGrid") is { } grid)
            BatchSubdividedGround(module, rewriter, projection, terrainData, grid);
    }

    private static void BatchSubdividedGround(ModuleDefinition module, TypeDefinition rewriter, TypeDefinition projection,
        FieldDefinition terrainData, System.Reflection.MethodInfo draw)
    {
        var emit = rewriter.Methods.Single(m => m.Name == "EmitSubdividedGround");
        var il = emit.Body.GetILProcessor();
        var original = emit.Body.Instructions[0];
        var heights = new VariableDefinition(terrainData.FieldType);
        emit.Body.Variables.Add(heights);
        void Add(Instruction instruction) => il.InsertBefore(original, instruction);
        void FromThis(string name)
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, rewriter.Fields.Single(f => f.Name == name)));
        }
        FromThis("_emissionSlot");
        Add(il.Create(OpCodes.Ldc_I4_0));
        Add(il.Create(OpCodes.Bge, original));
        Add(il.Create(OpCodes.Ldarg_3)); // held quads are released by the mod in a later draw
        Add(il.Create(OpCodes.Call, module.ImportReference(typeof(float).GetMethod(nameof(float.IsNaN), new[] { typeof(float) })!)));
        Add(il.Create(OpCodes.Brfalse, original));
        Add(il.Create(OpCodes.Ldloca, heights));
        Add(il.Create(OpCodes.Initobj, heights.VariableType));
        FromThis("Terrain");
        var batch = il.Create(OpCodes.Ldarg_1);
        Add(il.Create(OpCodes.Brfalse, batch));
        FromThis("Terrain");
        Add(il.Create(OpCodes.Ldfld, terrainData));
        Add(il.Create(OpCodes.Stloc, heights));
        Add(batch);
        var copy = emit.Parameters[1].ParameterType.GetElementType().Resolve();
        foreach (var name in new[] { "Texture", "SortKey", "TopLeft", "TopRight", "BottomLeft", "BottomRight" })
        {
            Add(il.Create(OpCodes.Ldarg_2));
            Add(il.Create(name == "SortKey" || name == "Texture" ? OpCodes.Ldfld : OpCodes.Ldflda, copy.Fields.Single(f => f.Name == name)));
        }
        Add(il.Create(OpCodes.Ldloc, heights));
        foreach (var name in new[] { "PadX", "PadTop", "ViewportX", "ViewportY" })
            FromThis(name);
        foreach (var name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldflda, rewriter.Fields.Single(f => f.Name == "Projection")));
            Add(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == name)));
        }
        FromThis("ElevationReference");
        Add(il.Create(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth")));
        Add(il.Create(OpCodes.Ldsflda, rewriter.Fields.Single(f => f.Name == "QuadsWithoutDepth")));
        Add(il.Create(OpCodes.Call, module.ImportReference(draw)));
        Add(il.Create(OpCodes.Brfalse, original));
        Add(il.Create(OpCodes.Ret));
    }

    private static void BatchDepthOfFieldRegions(ModuleDefinition module, Type native, TypeDefinition renderer)
    {
        var draw = renderer.Methods.Single(method => method.Name == "DrawRegions" && method.Parameters.Count == 7);
        var batch = native.GetMethod("TryDrawDepthOfFieldRegions");
        if (batch is null)
            return;

        var il = draw.Body.GetILProcessor();
        // The original renderer has already chosen its padded or final row list.
        var original = draw.Body.Instructions.First(i => i.OpCode == OpCodes.Stloc_0).Next;
        void Add(Instruction instruction) => il.InsertBefore(original, instruction);
        void Field(string name, bool isStatic = false)
        {
            if (!isStatic)
                Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(isStatic ? OpCodes.Ldsfld : OpCodes.Ldfld, renderer.Fields.Single(field => field.Name == name)));
        }
        Field("_batch");
        foreach (var argument in draw.Parameters.Take(6))
            Add(il.Create(OpCodes.Ldarg, argument));
        Add(il.Create(OpCodes.Ldloc_0));
        Field("_height");
        Field("Scissored", isStatic: true);
        Add(il.Create(OpCodes.Call, module.ImportReference(batch)));
        Add(il.Create(OpCodes.Brfalse, original));
        Add(il.Create(OpCodes.Ret));
    }

    private static void MovePerspectiveGeometry(ModuleDefinition module, Type native, TypeDefinition rewriter, TypeDefinition projection)
    {
        var bounds = rewriter.Methods.Single(method => method.Name == "ClassifyQuad");
        var boundsIl = bounds.Body.GetILProcessor();
        // The initial four locals are the extrema of the original positions.
        // Leave the classification, texture, terrain, tint and ordering logic intact.
        var anchor = bounds.Body.Instructions.First(instruction => instruction.OpCode == OpCodes.Stloc_3).Next;
        var original = bounds.Body.Instructions.TakeWhile(instruction => instruction != anchor).ToArray();
        foreach (var vertex in bounds.Parameters.Take(4))
            boundsIl.InsertBefore(anchor, boundsIl.Create(OpCodes.Ldarg, vertex));
        foreach (var local in bounds.Body.Variables.Take(4))
            boundsIl.InsertBefore(anchor, boundsIl.Create(OpCodes.Ldloca_S, local));
        boundsIl.InsertBefore(anchor, boundsIl.Create(OpCodes.Call, module.ImportReference(native.GetMethod("MeasureQuad")!)));
        foreach (var old in original)
            boundsIl.Remove(old);

        var layer = rewriter.Fields.Single(field => field.Name == "Projection");
        var depth = projection.Fields.Single(field => field.Name == "EncodeDepth");
        var upright = rewriter.Methods.Single(method => method.Name == "ApplyUprightQuad");
        upright.Body = new MethodBody(upright);
        var uprightIl = upright.Body.GetILProcessor();
        foreach (var argument in upright.Parameters)
            uprightIl.Emit(OpCodes.Ldarg, argument);
        foreach (var axis in new[] { "PadX", "PadTop" })
        {
            uprightIl.Emit(OpCodes.Ldarg_0);
            uprightIl.Emit(OpCodes.Ldfld, rewriter.Fields.Single(field => field.Name == axis));
        }
        foreach (var name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
        {
            uprightIl.Emit(OpCodes.Ldarg_0);
            uprightIl.Emit(OpCodes.Ldflda, layer);
            uprightIl.Emit(OpCodes.Ldfld, projection.Fields.Single(field => field.Name == name));
        }
        uprightIl.Emit(OpCodes.Ldsfld, depth);
        uprightIl.Emit(OpCodes.Call, module.ImportReference(native.GetMethod("ProjectUprightQuad")!));
        uprightIl.Emit(OpCodes.Ret);
        var prepareRow = AddCallback(module, rewriter, "stardewPrepareTerrainRow", "ProjectGroundRow", typeof(Action<int>));

        var grid = new[] { "_groundOriginX", "_groundOriginY", "_groundFirstColumn", "_groundFirstRow",
                           "_groundCornerColumns", "_groundCornerRows", "_groundCorners", "_groundRowsReady" }
            .Select(name => rewriter.Fields.Single(field => field.Name == name)).Append(prepareRow).ToArray();
        var tile = rewriter.Methods.Single(method => method.Name == "TryApplyGroundCorners");
        tile.Body = new MethodBody(tile);
        var tileIl = tile.Body.GetILProcessor();
        foreach (var argument in tile.Parameters)
            tileIl.Emit(OpCodes.Ldarg, argument);
        foreach (var field in grid)
        {
            tileIl.Emit(OpCodes.Ldarg_0);
            tileIl.Emit(OpCodes.Ldfld, field);
        }
        tileIl.Emit(OpCodes.Ldsfld, depth);
        tileIl.Emit(OpCodes.Call, module.ImportReference(native.GetMethod("ProjectTerrainTile")!));
        tileIl.Emit(OpCodes.Ret);
    }

    private static void BatchRoofTiles(ModuleDefinition module, TypeDefinition rewriter, TypeDefinition projection, Type mesh)
    {
        var resolver = rewriter.Fields.Single(f => f.Name == "Tiles").FieldType.Resolve();
        var profiles = resolver.Fields.Single(f => f.Name == "_roofs");
        var getProfiles = new MethodDefinition("StardewRoofProfiles", MethodAttributes.Assembly | MethodAttributes.HideBySig, profiles.FieldType);
        resolver.Methods.Add(getProfiles);
        var getter = getProfiles.Body.GetILProcessor();
        getter.Emit(OpCodes.Ldarg_0);
        getter.Emit(OpCodes.Ldfld, profiles);
        getter.Emit(OpCodes.Ret);


        if (mesh.GetMethod("ReadCornerDepths") is { } readCorners)
            GroupRoofDepths(module, rewriter, getProfiles, readCorners);

        // Classification, eave layout and detailed fallback meshes share the mod's
        // world-coordinate roof profile, including its handling of vertical end points.
        var depth = resolver.Methods.Single(m => m.Name == "RoofDepthAt");
        depth.Body = new MethodBody(depth);
        var sample = depth.Body.GetILProcessor();
        sample.Emit(OpCodes.Ldarg_0);
        sample.Emit(OpCodes.Ldfld, profiles);
        sample.Emit(OpCodes.Ldarg_1);
        sample.Emit(OpCodes.Ldarg_2);
        sample.Emit(OpCodes.Ldarg_3);
        sample.Emit(OpCodes.Call, module.ImportReference(mesh.GetMethod("DepthAt")!));
        sample.Emit(OpCodes.Ret);

        var holdDelegate = mesh.GetNestedType("HoldQuads")!;
        var holdMesh = new MethodDefinition("StardewHoldRoofMesh", MethodAttributes.Private, module.TypeSystem.Void);
        foreach (var parameter in holdDelegate.GetMethod("Invoke")!.GetParameters())
            holdMesh.Parameters.Add(new ParameterDefinition(module.ImportReference(parameter.ParameterType)));
        rewriter.Methods.Add(holdMesh);
        holdMesh.Body.InitLocals = true;
        var index = new VariableDefinition(module.TypeSystem.Int32);
        holdMesh.Body.Variables.Add(index);
        var append = holdMesh.Body.GetILProcessor();
        var test = append.Create(OpCodes.Ldloc_0);
        var loop = append.Create(OpCodes.Ldarg_0);
        append.Emit(OpCodes.Br, test);
        append.Append(loop);
        append.Emit(OpCodes.Ldarg_1); // texture and held row
        append.Emit(OpCodes.Ldarg_2);
        var vertex = module.ImportReference(typeof(VertexPositionColorTexture));
        for (int corner = 0; corner < 4; corner++)
        {
            append.Emit(OpCodes.Ldarg_3);
            append.Emit(OpCodes.Ldarg, holdMesh.Parameters[3]);
            append.Emit(OpCodes.Ldloc_0);
            if (corner != 0) { append.Emit(OpCodes.Ldc_I4, corner); append.Emit(OpCodes.Add); }
            append.Emit(OpCodes.Ldelem_U1);
            append.Emit(OpCodes.Ldelema, vertex);
        }
        append.Emit(OpCodes.Call, rewriter.Methods.Single(m => m.Name == "Hold"));
        append.Emit(OpCodes.Ldloc_0);
        append.Emit(OpCodes.Ldc_I4_4);
        append.Emit(OpCodes.Add);
        append.Emit(OpCodes.Stloc_0);
        append.Append(test);
        append.Emit(OpCodes.Ldarg, holdMesh.Parameters[4]);
        append.Emit(OpCodes.Blt, loop);
        append.Emit(OpCodes.Ret);
        var submit = AddCallback(module, rewriter, "stardewHoldRoofMesh", holdMesh.Name, holdDelegate);
        var grid = rewriter.Methods.Single(m => m.Name == "EmitRoofGrid");
        var il = grid.Body.GetILProcessor();
        var original = grid.Body.Instructions.First();
        void Add(Instruction instruction) => il.InsertBefore(original, instruction);
        void FromThis(string name)
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, rewriter.Fields.Single(f => f.Name == name)));
        }
        void FromArgument(int index, string name, bool byRef = false)
        {
            var arg = grid.Parameters[index];
            var field = arg.ParameterType.GetElementType().Resolve().Fields.Single(f => f.Name == name);
            Add(il.Create(OpCodes.Ldarg, arg));
            Add(il.Create(byRef ? OpCodes.Ldflda : OpCodes.Ldfld, field));
        }

        FromThis(submit.Name);
        Add(il.Create(OpCodes.Ldarg_1)); // batcher
        FromArgument(2, "RoofTexture");
        FromArgument(1, "Texture");
        FromArgument(1, "SortKey");
        FromArgument(2, "HoldRow");
        FromThis("_emissionSlot");
        foreach (string corner in new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" })
            FromArgument(1, corner, byRef: true);
        FromThis("Tiles");
        Add(il.Create(OpCodes.Callvirt, getProfiles));
        foreach (string field in new[] { "ReplacementIndex", "RoofLeftRow", "RoofRightRow", "EdgeLiftLeft", "EdgeLiftRight" })
            FromArgument(2, field);
        foreach (string field in new[] { "ViewportX", "ViewportY", "PadX", "PadTop" })
            FromThis(field);
        foreach (string field in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldflda, rewriter.Fields.Single(f => f.Name == "Projection")));
            Add(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == field)));
        }
        Add(il.Create(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth")));
        Add(il.Create(OpCodes.Call, module.ImportReference(mesh.GetMethod("TryDraw")!)));
        Add(il.Create(OpCodes.Brfalse, original));
        Add(il.Create(OpCodes.Ret));

    }

    private static void GroupRoofDepths(ModuleDefinition module, TypeDefinition rewriter, MethodReference getProfiles,
        System.Reflection.MethodInfo native)
    {
        var classify = rewriter.Methods.Single(m => m.Name == "TryClassifyTile");
        classify.Body.SimplifyMacros();
        var body = classify.Body.Instructions;
        var calls = body.Where(i => i.Operand is MethodReference { Name: "RoofDepth" }).ToArray();
        if (calls.Length != 4 || calls[^1].Next.Operand is not MethodReference { Name: ".ctor", DeclaringType.Name: "Vector4" })
            throw new InvalidOperationException("Unexpected roof depth classification.");
        var roof = (VariableDefinition)calls[0].Previous.Previous.Previous.Operand;
        var first = calls[0].Previous.Previous.Previous.Previous;
        // Keep the address of the original Vector4; a branch enters at that instruction.
        if (first.Previous.OpCode != OpCodes.Ldloca)
            throw new InvalidOperationException("Unexpected roof depth destination.");
        var end = calls[^1].Next.Next;
        var old = body.SkipWhile(i => i != first).TakeWhile(i => i != end).ToArray();
        var il = classify.Body.GetILProcessor();
        void Add(Instruction i) => il.InsertBefore(first, i);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, rewriter.Fields.Single(f => f.Name == "Tiles")));
        Add(il.Create(OpCodes.Callvirt, getProfiles));
        Add(il.Create(OpCodes.Ldloc, roof));
        foreach (string name in new[] { "tl", "tr", "bl", "br" })
            Add(il.Create(OpCodes.Ldarg, classify.Parameters.Single(p => p.Name == name)));
        foreach (string name in new[] { "PadX", "PadTop", "ViewportX", "ViewportY" })
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, rewriter.Fields.Single(f => f.Name == name)));
        }
        Add(il.Create(OpCodes.Call, module.ImportReference(native)));
        foreach (var instruction in old)
            il.Remove(instruction);
        classify.Body.OptimizeMacros();
    }

    private static FieldDefinition AddCallback(ModuleDefinition module, TypeDefinition type, string fieldName,
        string methodName, Type delegateType)
    {
        var field = new FieldDefinition(fieldName, FieldAttributes.Private, module.ImportReference(delegateType));
        type.Fields.Add(field);
        var constructor = type.Methods.Single(method => method.IsConstructor && !method.IsStatic);
        var ret = constructor.Body.Instructions.Last();
        var il = constructor.Body.GetILProcessor();
        il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(ret, il.Create(OpCodes.Ldftn, type.Methods.Single(method => method.Name == methodName)));
        il.InsertBefore(ret, il.Create(OpCodes.Newobj, module.ImportReference(delegateType.GetConstructors().Single())));
        il.InsertBefore(ret, il.Create(OpCodes.Stfld, field));
        return field;
    }

    private static void MoveDepthRecording(ModuleDefinition module, Type native, TypeDefinition renderer,
        TypeDefinition projection)
    {
        var method = renderer.Methods.Single(candidate => candidate.Name == "RecordItems");
        var next = method.Body.Instructions.First(i => i.OpCode == OpCodes.Stloc_1).Next;
        var callbackType = native.GetNestedType("DepthQuad")!;
        var copy = AddCallback(module, renderer, "stardewCopyDepth", "Copy", callbackType);
        var shadow = AddCallback(module, renderer, "stardewCopyShadow", "CopyShadowQuad", callbackType);
        var inputProjection = renderer.Fields.Single(field => field.Name == "_projection");
        var il = method.Body.GetILProcessor();
        var direct = native.GetMethod("RecordDepthBatchDirect");
        var guard = Type.GetType("StarDuo.ModRuntime.ManagedDetours, StarDuo.ModRuntime")?
            .GetProperty("CanStreamDepth")?.GetMethod;
        bool stream = direct != null && guard != null && native.GetMethod("MarkProjectedDepth") != null;
        void Add(Instruction instruction) => il.InsertBefore(next, instruction);
        void Field(FieldDefinition field)
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, field));
        }
        // Keep the diagnostic path, including its per-quad log entries.
        Field(renderer.Fields.Single(field => field.Name == "_lightDumpRecording"));
        Add(il.Create(OpCodes.Brtrue, next));
        if (stream)
        {
            Add(il.Create(OpCodes.Call, module.ImportReference(guard!)));
            Add(il.Create(OpCodes.Brfalse, next));
        }
        Add(il.Create(OpCodes.Ldloc_1)); // original batch items and count
        Add(il.Create(OpCodes.Ldloc_0));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Call, renderer.Properties.Single(property => property.Name == "SkipFlatGround").GetMethod));
        Field(renderer.Fields.Single(field => field.Name == "_shadowCapture"));
        Field(renderer.Fields.Single(field => field.Name == "_upperShadow"));
        Field(renderer.Fields.Single(field => field.Name == "_lowerShadow"));
        foreach (var name in new[] { "CenterY", "Magnify", "Strength" })
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldflda, inputProjection));
            Add(il.Create(OpCodes.Ldfld, projection.Fields.Single(field => field.Name == name)));
        }
        Field(copy);
        Field(shadow);
        if (stream)
        {
            // Pass the counter by reference so an original Copy, including a
            // resize, always sees all earlier quads from this same submission.
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldflda, renderer.Fields.Single(f => f.Name == "_quadCount")));
            foreach (string name in new[] { "_quadTextures", "_vertices", "_quadNearest", "_quadFarthest", "_quadTop", "_quadBottom" })
                Field(renderer.Fields.Single(f => f.Name == name));
        }
        Add(il.Create(OpCodes.Call, module.ImportReference(stream ? direct! : native.GetMethod("RecordDepthBatch")!)));
        Add(il.Create(OpCodes.Ret));
    }

    private static void DeferDepthSurfaces(ModuleDefinition module, TypeDefinition renderer, System.Reflection.MethodInfo visibility)
    {
        FieldDefinition Field(string name) => renderer.Fields.Single(field => field.Name == name);
        var dump = Field("_lightDumpRecording");
        var visible = new FieldDefinition("stardewVisibleDepth", FieldAttributes.Private, new ArrayType(module.TypeSystem.Byte));
        renderer.Fields.Add(visible);
        var setKind = renderer.Methods.Single(m => m.Name == "SetSurfaceKind");
        var copy = renderer.Methods.Single(m => m.Name == "Copy");
        var il = copy.Body.GetILProcessor();
        var classify = copy.Body.Instructions.Single(i => i.Operand is MethodReference method && method.Name == setKind.Name);
        var args = copy.Body.Instructions.TakeWhile(i => i != classify).Last(i => i.OpCode == OpCodes.Stelem_Ref).Next;
        // Keep every captured quad and its blur bounds. Only depth drawing reads
        // the encoded colors before a diagnostic dump, which stays on the original path.
        il.InsertBefore(args, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(args, il.Create(OpCodes.Ldfld, dump));
        il.InsertBefore(args, il.Create(OpCodes.Brtrue, args));
        var vertex = copy.Parameters[1];
        var position = module.ImportReference(typeof(VertexPositionColorTexture).GetField("Position")!);
        var z = module.ImportReference(typeof(Microsoft.Xna.Framework.Vector3).GetField("Z")!);
        foreach (var corner in copy.Parameters.Skip(2))
        {
            foreach (var arg in new[] { vertex, corner })
            {
                il.InsertBefore(args, il.Create(OpCodes.Ldarg, arg));
                il.InsertBefore(args, il.Create(OpCodes.Ldflda, position));
                il.InsertBefore(args, il.Create(OpCodes.Ldfld, z));
            }
            il.InsertBefore(args, il.Create(OpCodes.Bne_Un, classify.Next));
        }

        var draw = renderer.Methods.Single(m => m.Name == "DrawDepth");
        il = draw.Body.GetILProcessor();
        var first = draw.Body.Instructions[0];
        void Begin(Instruction i) => il.InsertBefore(first, i);
        Begin(il.Create(OpCodes.Ldarg_0));
        Begin(il.Create(OpCodes.Ldfld, dump));
        Begin(il.Create(OpCodes.Brtrue, first));
        foreach (var name in new[] { "_vertices", "_quadTextures", "_quadCount" })
        {
            Begin(il.Create(OpCodes.Ldarg_0));
            Begin(il.Create(OpCodes.Ldfld, Field(name)));
        }
        Begin(il.Create(OpCodes.Ldarg, draw.Parameters[2])); // actual projection width and height for this depth target
        Begin(il.Create(OpCodes.Ldarg, draw.Parameters[3]));
        Begin(il.Create(OpCodes.Ldarg_0));
        Begin(il.Create(OpCodes.Ldflda, visible));
        if (visibility.Name == "MarkProjectedDepth")
        {
            var projection = Field("_projection");
            foreach (string name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
            {
                Begin(il.Create(OpCodes.Ldarg_0));
                Begin(il.Create(OpCodes.Ldflda, projection));
                Begin(il.Create(OpCodes.Ldfld, projection.FieldType.Resolve().Fields.Single(f => f.Name == name)));
            }
        }
        Begin(il.Create(OpCodes.Call, module.ImportReference(visibility)));

        var textures = draw.Body.Instructions.First(i => i.OpCode == OpCodes.Ldfld && i.Operand == Field("_quadTextures") &&
            i.Next.Next.OpCode == OpCodes.Ldelem_Ref);
        var index = (VariableDefinition)textures.Next.Operand;
        var store = textures.Next.Next.Next;
        var texture = (VariableDefinition)store.Operand;
        var original = store.Next;
        var state = new VariableDefinition(module.TypeSystem.Byte);
        draw.Body.Variables.Add(state);
        // The new block sits inside the texture-grouping loop.
        foreach (var i in draw.Body.Instructions)
        {
            if (i.OpCode == OpCodes.Br_S) i.OpCode = OpCodes.Br;
            if (i.OpCode == OpCodes.Blt_S) i.OpCode = OpCodes.Blt;
        }
        void Add(Instruction i) => il.InsertBefore(original, i);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, dump));
        Add(il.Create(OpCodes.Brtrue, original));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, visible));
        Add(il.Create(OpCodes.Ldloc, index));
        Add(il.Create(OpCodes.Ldelem_U1));
        Add(il.Create(OpCodes.Stloc, state));
        Add(il.Create(OpCodes.Ldloc, state));
        var drawSurface = il.Create(OpCodes.Ldloc, state);
        Add(il.Create(OpCodes.Brtrue, drawSurface));
        Add(il.Create(OpCodes.Ldnull));
        Add(il.Create(OpCodes.Stloc, texture)); // null is the renderer's existing skip marker
        Add(il.Create(OpCodes.Br, original));
        Add(drawSurface);
        Add(il.Create(OpCodes.Ldc_I4_1));
        Add(il.Create(OpCodes.Beq, original));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldloc, index));
        Add(il.Create(OpCodes.Ldc_I4_4));
        Add(il.Create(OpCodes.Mul));
        Add(il.Create(OpCodes.Ldloc, texture));
        Add(il.Create(OpCodes.Call, setKind));
    }

    private static void PackDepthBatches(ModuleDefinition module, TypeDefinition renderer, System.Reflection.MethodInfo pack)
    {
        var draw = renderer.Methods.Single(method => method.Name == "DrawDepth");
        var body = draw.Body;
        body.SimplifyMacros();
        var groupCount = body.Instructions.First(i => i.OpCode == OpCodes.Ldfld &&
            i.Operand is FieldReference { Name: "_textureStarts" }).Previous.Previous;
        var ensure = body.Instructions.Single(i => i.Operand is MethodReference { Name: "EnsureIndices" });
        var total = ensure.Previous.Previous.Previous;
        var resume = total.Previous;
        if (groupCount.OpCode != OpCodes.Stloc || groupCount.Previous.Operand is not MethodReference { Name: "get_Count" }
            || groupCount.Previous.Previous.Operand is not FieldReference { Name: "_idTextures" }
            || total.OpCode != OpCodes.Ldloc || resume.OpCode != OpCodes.Ldarg && resume.OpCode != OpCodes.Ldarg_0)
            throw new InvalidOperationException("Unexpected depth grouping layout.");

        var il = body.GetILProcessor();
        var first = groupCount.Next;
        void LoadField(string name, bool address = false)
        {
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(address ? OpCodes.Ldflda : OpCodes.Ldfld, renderer.Fields.Single(f => f.Name == name)));
        }
        LoadField("_quadIds");
        LoadField("_quadCount");
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, (VariableDefinition)groupCount.Operand));
        LoadField("_vertices");
        LoadField("_textureStarts", true);
        LoadField("_drawVertices", true);
        il.InsertBefore(first, il.Create(OpCodes.Call, module.ImportReference(pack)));
        il.InsertBefore(first, il.Create(OpCodes.Stloc, (VariableDefinition)total.Operand));
        il.InsertBefore(first, il.Create(OpCodes.Br, resume));
        body.OptimizeMacros();
    }

    private static void CacheMapRows(ModuleDefinition module, Type native, TypeDefinition resolver)
    {
        // This overload reads the map's prepared row data without diagnostics.
        // The mod replaces the resolver when that data or terrain settings change.
        var lookup = resolver.Methods.Single(method => method.Name == "TryGetBaseRows" && method.Parameters.Count == 8);
        var body = lookup.Body;
        var first = body.Instructions[0];
        var ret = body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
        var result = new VariableDefinition(module.TypeSystem.Int32);
        body.Variables.Add(result);
        var il = body.GetILProcessor();
        void LoadArguments(Instruction anchor)
        {
            il.InsertBefore(anchor, il.Create(OpCodes.Ldarg_0));
            foreach (var parameter in lookup.Parameters)
                il.InsertBefore(anchor, il.Create(OpCodes.Ldarg, parameter));
        }

        LoadArguments(first);
        il.InsertBefore(first, il.Create(OpCodes.Call, module.ImportReference(native.GetMethod("ReadTileRows")!)));
        il.InsertBefore(first, il.Create(OpCodes.Stloc, result));
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, result));
        il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(first, il.Create(OpCodes.Blt, first));
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, result));
        il.InsertBefore(first, il.Create(OpCodes.Ret));

        il.InsertBefore(ret, il.Create(OpCodes.Stloc, result));
        LoadArguments(ret);
        il.InsertBefore(ret, il.Create(OpCodes.Ldloc, result));
        il.InsertBefore(ret, il.Create(OpCodes.Call, module.ImportReference(native.GetMethod("RememberTileRows")!)));
        il.InsertBefore(ret, il.Create(OpCodes.Ldloc, result));
    }

    public static bool SizeForDisplay(GraphicsDevice device, int width, int height, RenderTarget2D? current,
        out int halfWidth, out int halfHeight, out float sampleScale)
    {
        var output = device.PresentationParameters;
        double scale = output.BackBufferWidth > 0 && output.BackBufferHeight > 0 && width > 0 && height > 0
            ? Math.Min(1, Math.Min((double)output.BackBufferWidth / width, (double)output.BackBufferHeight / height))
            : 1;
        var scene=StardewValley.Game1.game1?.screen;
        if(scene != null && scene.Width==width && scene.Height==height && !StardewValley.Game1.game1.takingMapScreenshot)
            scale=Math.Min(scale,Math.Min((double)scene.ActualWidth/width,(double)scene.ActualHeight/height));
        RadiancePerformanceCompatibility.ObserveEffect(3,current);
        halfWidth = Math.Max(1, (int)Math.Ceiling(width * scale / 2));
        halfHeight = Math.Max(1, (int)Math.Ceiling(height * scale / 2));
        sampleScale = (float)scale;
        return current != null && !current.IsDisposed && !current.IsContentLost && ReferenceEquals(current.GraphicsDevice, device) &&
            current.Width == halfWidth && current.Height == halfHeight;
    }
}
