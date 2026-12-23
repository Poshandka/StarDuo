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
    // Two Int32 planes per layer. Bound their retained storage to 1 MiB per map.
    private const int MaxLayerCells = 1024 * 1024 / (2 * sizeof(int));
    private const string Ns = "DynamicShader.Core.Rendering.Perspective.";
    private sealed class Slots
    {
        internal Entry? Town, Farm;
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
        internal readonly int Width, Height;
        internal readonly bool Terrain;
        internal readonly Layer[] Layers;
        internal readonly object?[] Semantics;
        internal readonly IDictionary? Bases, Aliases;
        internal readonly IList? Buildings;
        internal object? Resolver;
        internal Entry(object map, int width, int height, bool terrain, IList layers, IList rules,
            IDictionary? bases, IList? buildings, IDictionary? aliases)
        {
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
                Layers[i] = new(group.GetValue(layer)!, (int[])sheets.GetValue(layer)!, (int[])tiles.GetValue(layer)!);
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

    public static void Clear(object owner) => Tables.Remove(owner);

    public static object? Find(object owner, object location, object map, int width, int height, object layers,
        object rules, object? bases, bool terrain, object? buildings, object? aliases, out object? ticket)
    {
        ticket = null;
        try
        {
            string? name = LocationName?.Invoke(location);
            if (name is not ("Town" or "Farm") || width <= 0 || height <= 0 || (long)width * height > 20000
                || layers is not IList { Count: > 0 and <= 8 } list || width * height * list.Count > MaxLayerCells
                || rules is not IList { Count: <= 256 } semantics || bases is not (null or IDictionary { Count: <= 20000 })
                || buildings is not (null or IList { Count: <= 1024 }) || aliases is not (null or IDictionary { Count: <= 20000 }))
                return null;
            var slots = Tables.GetValue(owner, _ => new Slots());
            ref var slot = ref (name == "Town" ? ref slots.Town : ref slots.Farm);
            var next = new Entry(map, width, height, terrain, list, semantics, (IDictionary?)bases,
                (IList?)buildings, (IDictionary?)aliases);
            if (slot?.Resolver != null && slot.Matches(next)) return slot.Resolver;
            // Publish a result only after Build succeeds. Nested calls or an
            // invalidation detach the pending ticket instead of reviving it.
            ticket = slot = next;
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

    internal static void BindScan(ModuleDefinition module, TypeDefinition owner)
    {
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

    internal static void BindSheetReads(ModuleDefinition module, Type native)
    {
        if (native.GetMethod("ReadLightingSheet") is not { IsStatic: true } read) return;
        var target = module.ImportReference(read);
        foreach (var type in module.GetTypes())
        {
            var outer = type;
            while (outer.DeclaringType != null) outer = outer.DeclaringType;
            if (outer.Name is not ("WaterTileArtMaskCache" or "NightEmission" or "GullyWallArt" or "UprightSheetCache"))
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
        var reset = owner.Methods.Single(m => m.Name == "Invalidate").Body;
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
