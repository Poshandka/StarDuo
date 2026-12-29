using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Only called from the inspected renderer. Keep the map scan, animated aliases,
/// painted building fitting, and all per-visit texture and shadow bindings live.</summary>
public static class LightingMapReuse
{
    // Two Int32 planes per layer. Share the original 2 MiB across both slots.
    private const int MaxLayerCells = 1024 * 1024 / (2 * sizeof(int));
    private const string Ns = "DynamicShader.Core.Rendering.Perspective.";
    private sealed class Slots
    {
        internal Entry? Recent, Other;
        internal void Trim()
        {
            if (Recent != null && Other != null && Recent.Cells + Other.Cells > 2 * MaxLayerCells)
                Other = null;
        }
    }
    private static readonly ConditionalWeakTable<object, Slots> Tables = new();
    internal static Func<float[], float[], bool>? SameInserts;
    internal static Func<object, string?>? LocationName;
    private sealed record Layer(object Group, int[] Sheets, int[] Tiles);

    // The inspected builder makes fresh arrays/dictionaries on each Build. Only
    // the semantics list is cleared and filled in place, so snapshot its contents.
    private sealed class Entry
    {
        internal readonly WeakReference<object> Map;
        internal readonly int Width, Height, Cells;
        internal readonly string Name;
        internal readonly bool Terrain;
        internal readonly Layer[] Layers;
        internal readonly object?[] Semantics;
        internal readonly IDictionary? Bases, Aliases;
        internal readonly IList? Buildings;
        internal object? Resolver;
        internal Entry(string name, object map, int width, int height, bool terrain, IList layers, IList rules,
            IDictionary? bases, IList? buildings, IDictionary? aliases)
        {
            Name = name;
            Cells = checked(width * height * layers.Count);
            Map = new(map);
            Width = width;
            Height = height;
            Terrain = terrain;
            Semantics = new object?[rules.Count];
            rules.CopyTo(Semantics, 0);
            Buildings = buildings;
            Bases = bases;
            Aliases = aliases;
            Layers = new Layer[layers.Count];
            var type = layers[0]!.GetType();
            var group = type.GetField("Group")!;
            var sheets = type.GetField("SheetId")!;
            var tiles = type.GetField("TileIndex")!;
            for (int i = 0; i < layers.Count; ++i)
            {
                var layer = layers[i]!;
                int[] ids = (int[])sheets.GetValue(layer)!, pixels = (int[])tiles.GetValue(layer)!;
                if (ids.Length != width * height || pixels.Length != ids.Length)
                    throw new ArgumentException("Unexpected layer plane size.");
                Layers[i] = new(group.GetValue(layer)!, ids, pixels);
            }
        }

        internal bool Matches(Entry other)
        {
            if (Width != other.Width || Height != other.Height || Terrain != other.Terrain
                || !Map.TryGetTarget(out var map) || !other.Map.TryGetTarget(out var current) || map != current
                || Semantics.Length != other.Semantics.Length || Layers.Length != other.Layers.Length)
                return false;
            for (int i = 0; i < Semantics.Length; ++i)
                if (!ReferenceEquals(Semantics[i], other.Semantics[i])) return false;
            for (int i = 0; i < Layers.Length; ++i)
            {
                var a = Layers[i];
                var b = other.Layers[i];
                if (!Equals(a.Group, b.Group) || !a.Sheets.AsSpan().SequenceEqual(b.Sheets)
                    || !a.Tiles.AsSpan().SequenceEqual(b.Tiles)) return false;
            }
            if (!SameTable(Bases, other.Bases) || !SameTable(Aliases, other.Aliases)
                || Buildings?.Count != other.Buildings?.Count) return false;
            for (int i = 0; i < Buildings?.Count; ++i)
                if (!SameBuilding(Buildings[i], other.Buildings![i])) return false;
            return true;
        }
    }

    private static bool SameTable(IDictionary? a, IDictionary? b)
    {
        if (a == null || b == null) return a == b;
        if (a.Count != b.Count) return false;
        foreach (DictionaryEntry item in a)
            if (!b.Contains(item.Key) || !Equals(item.Value, b[item.Key])) return false;
        return true;
    }

    // Painted roofs and wall bands may be rebuilt as new arrays. Compare their
    // contents including the auxiliary roof insert set, never just their hash.
    private static bool SameBuilding(object? a, object? b)
    {
        if (Equals(a, b)) return true;
        if (a == null || b == null || a.GetType() != b.GetType()) return false;
        if (a is Array x && b is Array y)
            return StructuralComparisons.StructuralEqualityComparer.Equals(x, y)
                && (x is not float[] roof || SameInserts?.Invoke(roof, (float[])y) == true);
        if (a.GetType().Name is not ("MapBuildingRect" or "BuildingSideWallDefinition")) return false;
        foreach (var property in a.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            if (!SameBuilding(property.GetValue(a), property.GetValue(b))) return false;
        return true;
    }

    public static void Clear(object owner)
    {
        Tables.Remove(owner);
        if (Stats != null) Stats[4]++;
    }

    private static bool IsExpansion(string? name)
        => name is "Custom_BlueMoonVineyard" or "Custom_Ridgeside_RidgesideVillage";

    // RenderRuntime invalidates location data even for an unrelated Maps/ asset.
    // Still force the renderer to rescan. Keep only completed candidates for the
    // two expansion maps, subject to the full Matches check on the next Build.
    // An outstanding ticket must not be able to republish after invalidation.
    public static void RefreshAssets(object owner)
    {
        if (!Tables.TryGetValue(owner, out var slots)) return;
        if (LowMemory?.Invoke() == true) { Clear(owner); return; }
        static Entry? Keep(Entry? e) => e?.Resolver != null && IsExpansion(e.Name) ? e : null;
        slots.Recent = Keep(slots.Recent);
        slots.Other = Keep(slots.Other);
        if (slots.Recent == null && slots.Other == null) Clear(owner);
    }

    public static object? Find(object owner, object location, object map, int width, int height, object layers,
        object rules, object? bases, bool terrain, object? buildings, object? aliases, out object? ticket)
    {
        ticket = null;
        try
        {
            if (LowMemory?.Invoke() == true)
            {
                Clear(owner);
                return null;
            }
            string? name = LocationName?.Invoke(location);
            // The two large expansion maps can share the same layer budget
            // as Farm/Town. Don't generalize to arbitrary scripted maps.
            bool expansion = IsExpansion(name);
            if (name == null || (!expansion && name is not ("Town" or "Farm")) || width <= 0 || height <= 0
                || (long)width * height > (expansion ? 30000 : 20000)
                || layers is not IList { Count: > 0 and <= 12 } list || (!expansion && list.Count > 8)
                || width * height * list.Count > (expansion ? 2 : 1) * MaxLayerCells
                || rules is not IList { Count: <= 256 } semantics || bases is not (null or IDictionary { Count: <= 20000 })
                || buildings is not (null or IList { Count: <= 1024 }) || aliases is not (null or IDictionary { Count: <= 20000 }))
                return null;
            if (Stats != null) Stats[1]++;
            var slots = Tables.GetValue(owner, _ => new Slots());
            var next = new Entry(name, map, width, height, terrain, list, semantics, (IDictionary?)bases,
                (IList?)buildings, (IDictionary?)aliases);
            if (slots.Recent?.Name != name)
            {
                var previous = slots.Other;
                slots.Other = slots.Recent;
                slots.Recent = previous?.Name == name ? previous : null;
            }
            if (slots.Recent?.Resolver != null && slots.Recent.Matches(next))
            {
                if (Stats != null) Stats[2]++;
                return slots.Recent.Resolver;
            }
            // Publish a result only after Build succeeds. Nested calls or an
            // invalidation detach the pending ticket instead of reviving it.
            ticket = slots.Recent = next;
            slots.Trim();
            if (Stats != null) Stats[3] = (next.Cells + (slots.Other?.Cells ?? 0)) * 8;
        }
        catch (Exception) { Clear(owner); }
        return null;
    }

    public static void Remember(object resolver, object? ticket)
    {
        if (ticket is Entry entry) entry.Resolver = resolver;
    }

    private static readonly Func<object, int, int, ulong, ulong>? ScanRange =
        AppContext.GetData("StarDuo.LightingMapScan") as Func<object, int, int, ulong, ulong>;

    public static ulong MixRange(object layer, int first, int last, ulong hash) => ScanRange!(layer, first, last, hash);

    private static readonly Action<object, int, int, int, object, object, int[], int[]>? PopulateLayer =
        AppContext.GetData("StarDuo.FillLightingLayer") as Action<object, int, int, int, object, object, int[], int[]>;
    private static readonly Func<bool>? LowMemory = AppContext.GetData("StarDuo.LightingMemoryHold") as Func<bool>;
    private static readonly int[]? Stats = AppContext.GetData("StarDuo.LightingVisits") as int[];

    public static void Populate(object source, int group, int width, int height,
        object lookup, object aliases, int[] sheets, int[] indices)
    {
        PopulateLayer!(source, group, width, height, lookup, aliases, sheets, indices);
        if (Stats != null) Stats[0]++;
    }

    // BindScan is reached only for the verified MVID. Keep the constructor,
    // including its initial contents. If the bridge is absent keep Scan intact.
    private static void BindLayer(ModuleDefinition module, TypeDefinition owner)
    {
        if (PopulateLayer == null) return;
        var method = owner.Methods.SingleOrDefault(m => m.Name == "Scan" && m.Parameters.Count == 4);
        if (method == null || !method.HasBody || method.IsStatic || method.Body.HasExceptionHandlers ||
            method.ReturnType.FullName != Ns + "TileLayerData" || method.Parameters[0].ParameterType.FullName != "xTile.Layers.Layer") return;
        var result = module.GetType(Ns + "TileLayerData");
        var indices = result.Fields.SingleOrDefault(f => f.Name == "TileIndex" && f.FieldType.FullName == "System.Int32[]");
        var sheets = result.Fields.SingleOrDefault(f => f.Name == "SheetId" && f.FieldType.FullName == "System.Int32[]");
        var lookup = owner.Fields.SingleOrDefault(f => f.Name == "_sheetIds");
        var aliases = owner.Fields.SingleOrDefault(f => f.Name == "_frameAliases");
        if (sheets == null || indices == null || lookup == null || aliases == null) return;
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        if (code.Count < 7 || code[4].OpCode != OpCodes.Newobj || code[4].Operand is not MethodReference ctor ||
            ctor.DeclaringType != result || code[5].OpCode != OpCodes.Stloc || code[5].Operand is not VariableDefinition data ||
            !code.Any(i => i.Operand is MethodReference { Name: "IdentityIndex" }) ||
            !code.Any(i => i.Operand is MethodReference { Name: "TileKey" })) return;
        var il = body.GetILProcessor();
        while (code.Count > 6) il.Remove(code[^1]);
        foreach (var arg in method.Parameters) il.Emit(OpCodes.Ldarg, arg);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, lookup);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, aliases);
        il.Emit(OpCodes.Ldloc, data); il.Emit(OpCodes.Ldfld, sheets);
        il.Emit(OpCodes.Ldloc, data); il.Emit(OpCodes.Ldfld, indices);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(Populate))!));
        il.Emit(OpCodes.Ldloc, data); il.Emit(OpCodes.Ret);
        body.OptimizeMacros();
    }

    internal static void BindScan(ModuleDefinition module, TypeDefinition owner)
    {
        BindLayer(module, owner);
        if (ScanRange == null) return;
        // Retain the outer loops and the mod's scan cursor. Replace only the
        // inspected Mix loop, with its original start, limit and seed.
        foreach (var method in owner.Methods.Where(m => m.Name is "Signature" or "ScanFoundChange"))
        {
            var body = method.Body;
            body.SimplifyMacros();
            var code = body.Instructions;
            int mix = code.IndexOf(code.Single(i => i.Operand is MethodReference { Name: "Mix" }));
            var top = code[mix - 11];
            var branch = code[mix + 8];
            if (top.OpCode == OpCodes.Br && top.Operand == code[mix + 6] && branch.OpCode == OpCodes.Blt
                && branch.Operand == top.Next && code[mix - 9].Operand is VariableDefinition layer
                && layer.VariableType.FullName == "xTile.Layers.Layer"
                && code[mix + 1].Operand is VariableDefinition seed && seed.VariableType.MetadataType == MetadataType.UInt64
                && code[mix + 6].Operand is VariableDefinition first && code[mix + 7].Operand is VariableDefinition last)
            {
                var il = body.GetILProcessor();
                var resume = branch.Next;
                top.OpCode = OpCodes.Ldloc;
                top.Operand = layer;
                while (top.Next != resume) il.Remove(top.Next);
                il.InsertBefore(resume, il.Create(OpCodes.Ldloc, first));
                il.InsertBefore(resume, il.Create(OpCodes.Ldloc, last));
                il.InsertBefore(resume, il.Create(OpCodes.Ldloc, seed));
                il.InsertBefore(resume, il.Create(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(MixRange))!)));
                il.InsertBefore(resume, il.Create(OpCodes.Stloc, seed));
            }
            body.OptimizeMacros();
        }
    }

    // NightEmission.Build consults a large map sheet before looking at any
    // catalog rectangles. Defer that one read to the existing in-bounds branch.
    // The two local sheet consumers can use a compact tile. EnglishPixels and
    // the map's separate day/night pairs keep their original sheets and rects.
    private static void BindCatalog(ModuleDefinition module, MethodReference tile)
    {
        var build = module.GetType(Ns + "NightEmission")?.Methods.FirstOrDefault(m => m.Name == "Build" && m.HasBody);
        if (build == null || tile.Parameters.Count != 5) return;
        var body = build.Body;
        var v = body.Variables;
        var code = body.Instructions;
        if (v.Count < 32 || v[20].VariableType.FullName != tile.Parameters[0].ParameterType.FullName ||
            v[21].VariableType.FullName != tile.ReturnType.FullName ||
            v[29].VariableType.FullName != tile.Parameters[2].ParameterType.FullName ||
            tile.Parameters[3].ParameterType.FullName != "System.Int32&" ||
            tile.Parameters[4].ParameterType.FullName != v[29].VariableType.FullName + "&") return;

        var field = code.Select(i => i.Operand).OfType<FieldReference>().FirstOrDefault(f => f.Name == "sheetPixels");
        if (field == null || field.FieldType.FullName != tile.Parameters[1].ParameterType.FullName ||
            field.DeclaringType.FullName != v[0].VariableType.FullName) return;
        body.SimplifyMacros();
        try
        {
            var reads = code.Where(i => i.Operand is MethodReference m && m.Name.StartsWith("<Build>g__PixelsOf|", StringComparison.Ordinal)).ToArray();
            var uses = code.Where(i => i.OpCode == OpCodes.Ldloc && i.Operand == v[21]).ToArray();
            var inside = code.FirstOrDefault(i => i.Operand is MethodReference { Name: "Contains" } &&
                i.Previous?.Operand == v[29] && i.Next?.OpCode == OpCodes.Brfalse)?.Next?.Next;
            if (inside == null || reads.Length != 2 || uses.Length != 2 ||
                reads[0].Previous?.Previous?.Operand != v[20] || reads[0].Previous.Operand != v[0] ||
                reads[0].Next?.OpCode != OpCodes.Stloc || reads[0].Next.Operand != v[21] ||
                code.IndexOf(inside) >= code.IndexOf(uses[0]) ||
                uses.Any(u => u.Next?.Operand != v[20] || u.Next.Next?.Operand is not MethodReference { Name: "get_Width" }
                    || u.Next.Next.Next?.Operand != v[29])) return;

            var stride = new VariableDefinition(module.TypeSystem.Int32);
            var local = new VariableDefinition(v[29].VariableType);
            v.Add(stride);
            v.Add(local);
            // Keep branch targets entering the original sheet lookup valid.
            for (var op = reads[0].Previous.Previous; op != reads[0].Next.Next; op = op.Next)
            {
                op.OpCode = OpCodes.Nop;
                op.Operand = null;
            }
            var il = body.GetILProcessor();
            void Emit(Instruction i) => il.InsertBefore(inside, i);
            Emit(il.Create(OpCodes.Ldloc, v[20]));
            Emit(il.Create(OpCodes.Ldloca, v[0]));
            Emit(il.Create(OpCodes.Ldfld, field));
            Emit(il.Create(OpCodes.Ldloc, v[29]));
            Emit(il.Create(OpCodes.Ldloca, stride));
            Emit(il.Create(OpCodes.Ldloca, local));
            Emit(il.Create(OpCodes.Call, tile));
            Emit(il.Create(OpCodes.Stloc, v[21]));
            foreach (var use in uses)
            {
                use.Next.Operand = stride;
                use.Next.Next.OpCode = OpCodes.Nop;
                use.Next.Next.Operand = null;
                use.Next.Next.Next.Operand = local;
            }
        }
        finally { body.OptimizeMacros(); }
    }

    // Only accelerate the pure comparison. Preserve the original call site,
    // alternate-language lookup, and the mod's own glow/slot construction.
    private static void BindArtMatch(ModuleDefinition module, Type native)
    {
        if (module.Mvid != StarDuo.Compatibility.LightingModules.Dynamic ||
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_ART_MATCH") == "1" ||
            native.GetMethod("MatchCatalogArt") is not { IsStatic: true } helper ||
            helper.ReturnType != typeof(int)) return;
        var method = module.GetType(Ns + "NightEmission")?.Methods.FirstOrDefault(m =>
            m.Name == "MatchesArt" && m.HasBody && m.IsStatic && !m.HasGenericParameters &&
            m.ReturnType.MetadataType == MetadataType.Boolean && !m.Body.HasExceptionHandlers &&
            m.Parameters.Count == 4 && m.Parameters.Select(p => p.ParameterType.FullName)
                .SequenceEqual(helper.GetParameters().Select(p => p.ParameterType.FullName)));
        if (method == null) return;
        var body = method.Body;
        var code = body.Instructions;
        if (code.Count == 0 || code.Any(i => i.Operand is MethodReference { Name: "MatchCatalogArt" }) ||
            code.Count(i => i.Operand is MethodReference { Name: "Luma255" }) != 2 ||
            !code.Any(i => i.Operand is MethodReference { Name: "PopCount" })) return;
        var il = body.GetILProcessor();
        var original = code[0];
        var fallback = il.Create(OpCodes.Pop);
        foreach (var p in method.Parameters) il.InsertBefore(original, il.Create(OpCodes.Ldarg, p));
        il.InsertBefore(original, il.Create(OpCodes.Call, module.ImportReference(helper)));
        il.InsertBefore(original, il.Create(OpCodes.Dup));
        il.InsertBefore(original, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(original, il.Create(OpCodes.Blt_S, fallback));
        il.InsertBefore(original, il.Create(OpCodes.Ret));
        il.InsertBefore(original, fallback);
    }

    internal static void BindSheetReads(ModuleDefinition module, Type native, bool radiance = false)
    {
        if (native.GetMethod("ReadLightingSheet") is not { IsStatic: true } read) return;
        if (!radiance) BindArtMatch(module, native);
        // Already restricted to the inspected DynamicShader assembly. Both
        // writes create output layers. Neither is the source of the split.
        if (!radiance && Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SHEET_UPLOADS") != "1"
            && native.GetMethod("UploadUpright") is { IsStatic: true } upload
            && module.GetType("DynamicShader.Core.Rendering.Perspective.UprightSheetCache")?
                .Methods.FirstOrDefault(m => m.Name == "TryGet" && m.HasBody) is { } split)
        {
            var writes = split.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt
                && i.Operand is GenericInstanceMethod
                { Name: "SetData", DeclaringType.FullName: "Microsoft.Xna.Framework.Graphics.Texture2D",
                  Parameters.Count: 1, GenericArguments.Count: 1 } call
                && call.GenericArguments[0].FullName == "Microsoft.Xna.Framework.Color").ToArray();
            if (writes.Length == 2 && writes[0].Previous?.Operand is VariableDefinition { Index: 5 }
                && writes[1].Previous?.Operand is VariableDefinition { Index: 6 })
            {
                var destination = module.ImportReference(upload);
                foreach (var write in writes)
                {
                    write.OpCode = OpCodes.Call;
                    write.Operand = destination;
                }
            }
        }
        if (!radiance && native.GetMethod("ReadCatalogTile") is { IsStatic: true } tile)
            BindCatalog(module, module.ImportReference(tile));
        var target = module.ImportReference(read);
        foreach (var type in module.GetTypes())
        {
            var outer = type;
            while (outer.DeclaringType != null) outer = outer.DeclaringType;
            if (radiance
                ? outer.FullName is not ("SDVRadiance.SheetReadback" or "SDVRadiance.WaterPaths")
                : outer.Name is not ("WaterTileArtMaskCache" or "NightEmission" or "GullyWallArt" or "UprightSheetCache"))
                continue;
            foreach (var method in type.Methods.Where(m => m.HasBody))
                foreach (var site in method.Body.Instructions)
                    if (site.OpCode == OpCodes.Callvirt && site.Operand is GenericInstanceMethod
                        { Name: "GetData", DeclaringType.FullName: "Microsoft.Xna.Framework.Graphics.Texture2D",
                          Parameters.Count: 1, GenericArguments.Count: 1 } call
                        && call.GenericArguments[0].FullName == "Microsoft.Xna.Framework.Color")
                    {
                        site.OpCode = OpCodes.Call;
                        site.Operand = target;
                    }
        }
    }

    // Only the verified renderer's blanket asset notification may retain a
    // candidate. Config changes, explicit resets and session end still call
    // Invalidate and drop everything. Refuse a changed reset body.
    private static void BindAssetRefresh(ModuleDefinition module, MethodDefinition invalidate)
    {
        var body = invalidate.Body;
        if (body.HasExceptionHandlers || body.Instructions.Count != 4 ||
            body.Instructions[0].OpCode != OpCodes.Ldarg_0 || body.Instructions[1].OpCode != OpCodes.Ldnull ||
            body.Instructions[2].OpCode != OpCodes.Stfld || body.Instructions[3].OpCode != OpCodes.Ret ||
            body.Instructions[2].Operand is not FieldReference { Name: "_map", FieldType.FullName: "xTile.Map" } map)
            return;
        var handler = module.GetType(Ns + "PerspectiveRenderer")?.Methods
            .FirstOrDefault(m => m.Name == "InvalidateLocationData" && m.HasBody);
        var call = handler?.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Callvirt && i.Operand == invalidate);
        if (call == null) return;
        var refresh = new MethodDefinition("stardewRefreshAssets", MethodAttributes.Assembly, module.TypeSystem.Void);
        invalidate.DeclaringType.Methods.Add(refresh);
        var il = refresh.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stfld, map);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(RefreshAssets))!));
        il.Emit(OpCodes.Ret);
        call.Operand = refresh;
    }

    internal static void Bind(ModuleDefinition module, MethodDefinition build)
    {
        var owner = build.DeclaringType;
        var site = build.Body.Instructions.Single(i => i.Operand is MethodReference
            { Name: "Build", DeclaringType.Name: "TileGroundResolver" });
        var original = (MethodReference)site.Operand;
        var terrain = module.GetType(Ns + "TerrainElevationCache");
        var oasis = terrain.Fields.Single(f => f.Name == "stardewOasis");
        var resolver = module.GetType(Ns + "TileGroundResolver");
        var wrap = new MethodDefinition("stardewResolveGround", MethodAttributes.Private | MethodAttributes.Static, resolver);
        owner.Methods.Add(wrap);
        foreach (var p in original.Parameters) wrap.Parameters.Add(new ParameterDefinition(p.ParameterType));
        for (int i = 0; i < 3; ++i) wrap.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        var caller = build.Body.GetILProcessor();
        site.OpCode = OpCodes.Ldarg_0;
        site.Operand = null;
        var tail = site;
        foreach (var op in new[] { caller.Create(OpCodes.Ldarg_1), caller.Create(OpCodes.Ldarg_2), caller.Create(OpCodes.Call, wrap) })
        {
            caller.InsertAfter(tail, op);
            tail = op;
        }
        var invalidate = owner.Methods.Single(m => m.Name == "Invalidate");
        BindAssetRefresh(module, invalidate);
        var reset = invalidate.Body;
        var entry = reset.Instructions[0];
        var before = reset.GetILProcessor();
        before.InsertBefore(entry, before.Create(OpCodes.Ldarg_0));
        before.InsertBefore(entry, before.Create(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(Clear))!)));

        // Give the renderer a fresh identity. GroundObjectSource uses reference
        // changes to refresh the shadow objects and must not skip a visit.
        var copy = new MethodDefinition("stardewPerVisit", MethodAttributes.Assembly, resolver);
        resolver.Methods.Add(copy);
        var clone = copy.Body.GetILProcessor();
        clone.Emit(OpCodes.Ldarg_0);
        clone.Emit(OpCodes.Call, new MethodReference("MemberwiseClone", module.TypeSystem.Object, module.TypeSystem.Object) { HasThis = true });
        clone.Emit(OpCodes.Castclass, resolver);
        clone.Emit(OpCodes.Ret);

        wrap.Body.InitLocals = true;
        var ticket = new VariableDefinition(module.TypeSystem.Object);
        wrap.Body.Variables.Add(ticket);
        var il = wrap.Body.GetILProcessor();
        void Arg(int index) => il.Emit(OpCodes.Ldarg, wrap.Parameters[index]);
        var slow = il.Create(OpCodes.Ldarg_0);
        var miss = il.Create(OpCodes.Pop);
        Arg(9); il.Emit(OpCodes.Brtrue, slow); // non-default perspective options
        Arg(6); il.Emit(OpCodes.Brfalse, slow);
        Arg(6); il.Emit(OpCodes.Ldfld, oasis); il.Emit(OpCodes.Brtrue, slow);
        foreach (int arg in new[] { 10, 11, 12, 0, 1, 2, 3, 4, 5, 7, 8 }) Arg(arg);
        il.Emit(OpCodes.Ldloca, ticket);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(Find))!));
        il.Emit(OpCodes.Dup); il.Emit(OpCodes.Brfalse, miss);
        il.Emit(OpCodes.Castclass, resolver); il.Emit(OpCodes.Call, copy); il.Emit(OpCodes.Ret);
        il.Append(miss);
        il.Append(slow);
        for (int i = 1; i < 10; i++) Arg(i);
        il.Emit(OpCodes.Call, original);
        var done = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldloc, ticket); il.Emit(OpCodes.Brfalse, done);
        // Keep mutable gully face data out of the mod's cross-map terrain cache.
        Arg(6); il.Emit(OpCodes.Callvirt, terrain.Methods.Single(m => m.Name == "Clear"));
        il.Emit(OpCodes.Dup); il.Emit(OpCodes.Ldloc, ticket);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(LightingMapReuse).GetMethod(nameof(Remember))!));
        il.Append(done);
        wrap.Body.OptimizeMacros();
    }
}
