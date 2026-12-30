using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

// Called only after the existing version, MVID and input digest checks.
internal static class LightingKernelCompatibility
{
    private const string Rendering = "DynamicShader.Core.Rendering.";

    // Never use PlainProperties for water. A tile with zero rotation/flip can
    // still have a Water property. Only an unopened bag guarantees no custom keys.
    // Check it live, without a map cache or a dependency on tile identity.
    internal static int BindTileReads(ModuleDefinition module, Type component, bool dynamicShader)
    {
        const string probe = "__StarDuo_Unopened";
        if (Environment.GetEnvironmentVariable("STARDUO_EAGER_TILE_READS") == "1"
            || component.FullName != "xTile.ObjectModel.Component"
            || component.GetMethod(probe, Type.EmptyTypes) is not { IsStatic: false } check
            || check.ReturnType != typeof(bool))
            return 0;

        int count = 0;
        void Bind(string type, string method, string? next = null)
        {
            var m = module.GetType(type)?.Methods.FirstOrDefault(candidate => candidate.Name == method && candidate.IsStatic
                && candidate.HasBody && candidate.Parameters.Count == 1 && candidate.Parameters[0].ParameterType.FullName == "xTile.Tiles.Tile"
                && candidate.ReturnType.MetadataType is MetadataType.Boolean or MetadataType.Byte);
            if (m == null || m.Body.ExceptionHandlers.Any(h => h.TryStart == m.Body.Instructions[0] || next != null)) return;
            var body = m.Body.Instructions;
            var original = body[0];
            var bag = body.FirstOrDefault(i => i.Operand is MethodReference { Name: "get_Properties" })?.Operand as MethodReference;
            if (bag?.DeclaringType.FullName != component.FullName ||
                body.Any(i => i.Operand is MethodReference { Name: probe })) return;
            // Keep the real tile-index tests and every animation frame on the water path.
            var indexRead = next == null ? null : body.FirstOrDefault(i => i.Operand is MethodReference c && c.Name == next)?.Previous;
            if (next != null && indexRead?.OpCode != OpCodes.Ldarg_0) return;
            var unopened = new MethodReference(probe, module.TypeSystem.Boolean, bag.DeclaringType) { HasThis = true };
            var il = m.Body.GetILProcessor();
            void Prepend(Instruction i) => il.InsertBefore(original, i);
            Prepend(il.Create(OpCodes.Ldarg_0));
            Prepend(il.Create(OpCodes.Brfalse, original));
            Prepend(il.Create(OpCodes.Ldarg_0));
            Prepend(il.Create(OpCodes.Call, unopened));
            if (indexRead != null)
                Prepend(il.Create(OpCodes.Brtrue, indexRead));
            else
            {
                Prepend(il.Create(OpCodes.Brfalse, original));
                Prepend(il.Create(OpCodes.Ldc_I4_0));
                Prepend(il.Create(OpCodes.Ret));
            }
            count++;
        }
        if (dynamicShader)
        {
            Bind(Rendering + "Scene.MapSemantics.MapObjectTopologyBuilder", "IsHorizontallyFlipped");
            Bind(Rendering + "Water.WaterTopologyBuilder", "IsWaterSurfaceOverlay", "HasWaterIndexProperty");
        }
        else
        {
            Bind("SDVRadiance.MapLayers", "Orientation");
            Bind("SDVRadiance.MapTileNeighbours", "Turned");
            Bind("SDVRadiance.MapTileNeighbours", "IsWater", "get_TileIndexProperties");
        }
        return count;
    }

    internal static void Apply(ModuleDefinition module, Type? host)
    {
        if (host == null) return;
        BindCharacterFilter(module, host);
        if (Environment.GetEnvironmentVariable("STARDUO_SYNC_WATER_MASK") != "1")
            BindColdWaterMask(module);
        var terrain = module.GetType(Rendering + "Perspective.TerrainElevation");
        var method = terrain?.Methods.FirstOrDefault(m => m.Name == "SolveCorners");
        if (method != null && host.GetMethod("RelaxHeights", new[] { typeof(int), typeof(int),
            typeof(float[]), typeof(float[]), typeof(float[]), typeof(float[]), typeof(int),
            typeof(float), typeof(float) }) is { IsStatic: true } relax && relax.ReturnType == typeof(bool))
            BindHeightSweeps(method, module.ImportReference(relax), host);
        BindTransform(module, host, "Water.River.RiverShoreField", "TransformLine", "RiverLine",
            "Values", "Result", "Sites", "Boundaries");
        BindTransform(module, host, "Water.ShoreDistanceField", "TransformDistanceLine", "ShoreLine",
            "_edtValues", "_edtResult", "_edtSites", "_edtBoundaries");
        BindTransform(module, host, "Water.Ocean.CoastalFieldMap", "Transform", "CoastLine");
        BindTransform(module, host, "Water.Ocean.CoastalFieldMap", "SmoothOffshoreArrival", "SmoothOffshore");
        if (host.GetMethod("SmoothCoast", new[] { typeof(float[]), typeof(float[]), typeof(bool[]),
            typeof(bool[]), typeof(int), typeof(int), typeof(int) }) is { IsStatic: true } smooth && smooth.ReturnType == typeof(bool))
        {
            var filter = module.ImportReference(smooth);
            BindFilter(module, filter, swash: false);
            BindFilter(module, filter, swash: true);
        }
        if (host.GetNestedType("WaveFront") is { } front)
            BindWaveFront(module, front);
    }

    // The pool knows the feature name, while its generic allocator receives
    // null for the resource name. Keep this inside the original try block.
    internal static void BindShadowSurface(ModuleDefinition module, MethodReference create)
    {
        var pool = module.GetType(Rendering + "RenderTargetPool");
        var method = pool?.Methods.FirstOrDefault(m => m.Name == "TryCreate" && m.HasBody && m.Parameters.Count == 4);
        if (method == null || method.ReturnType.FullName != create.ReturnType.FullName || create.Parameters.Count != 8 ||
            pool!.Fields.FirstOrDefault(f => f.Name == "_viewportWidth" && !f.IsStatic &&
                f.FieldType.MetadataType == MetadataType.Int32) is not { } width ||
            pool.Fields.FirstOrDefault(f => f.Name == "_viewportHeight" && !f.IsStatic &&
                f.FieldType.MetadataType == MetadataType.Int32) is not { } height)
            return;
        var code = method.Body.Instructions;
        if (code.Count < 11 || code[0].OpCode != OpCodes.Ldarg_0 ||
            code[1].Operand is not FieldReference { Name: "_graphicsDevice" } device ||
            code[2].OpCode != OpCodes.Ldarg_2 || code[3].OpCode != OpCodes.Ldarg_3 ||
            code[5].Operand is not MethodReference { Name: "get_MaxTextureSize" } max ||
            code[7].OpCode != OpCodes.Ldnull ||
            code[8].Operand is not MethodReference { Name: "CreateColorTarget" } ||
            code[9].OpCode != OpCodes.Stloc_0 || !method.Body.ExceptionHandlers.Any(h => h.TryStart == code[0])) return;

        var next = code[2];
        var store = code[9];
        var il = method.Body.GetILProcessor();
        void Add(Instruction op) => il.InsertBefore(next, op);
        Add(il.Create(OpCodes.Ldarg_1));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Ldarg_3));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Call, max));
        Add(il.Create(OpCodes.Ldarg, method.Parameters[3]));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, width));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, height));
        Add(il.Create(OpCodes.Call, create));
        Add(il.Create(OpCodes.Dup));
        Add(il.Create(OpCodes.Brtrue, store));
        Add(il.Create(OpCodes.Pop));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, device));
    }

    // Invoked before delegate substitution and only for the verified assembly.
    // Keep the copy struct, emission logic and finally block in the mod.
    internal static void MeasureBounds(MethodDefinition bounds, Type native)
    {
        var module = bounds.Module;
        var boundsIl = bounds.Body.GetILProcessor();
        // The initial four locals are the extrema of the original positions.
        // Leave the classification, texture, terrain, tint and ordering logic intact.
        var anchor = bounds.Body.Instructions.First(instruction => instruction.OpCode == OpCodes.Stloc_3).Next;
        var original = bounds.Body.Instructions.TakeWhile(instruction => instruction != anchor).ToArray();
        foreach (var vertex in bounds.Parameters.Take(4))
            boundsIl.InsertBefore(anchor, boundsIl.Create(OpCodes.Ldarg, vertex));
        foreach (var local in bounds.Body.Variables.Take(4))
            boundsIl.InsertBefore(anchor, boundsIl.Create(OpCodes.Ldloca_S, local));
        var measure = boundsIl.Create(OpCodes.Call, module.ImportReference(native.GetMethod("MeasureQuad")!));
        boundsIl.InsertBefore(anchor, measure);
        foreach (var old in original)
            boundsIl.Remove(old);

        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_QUAD_SIZE") == "1" ||
            native.GetMethod("MeasureTileQuad") is not { IsStatic: true } combined || combined.ReturnType != typeof(bool))
            return;

        // Move only the two extent checks to the existing renderer call. A miss
        // takes exactly the same branch as TryClassifyTile(false). Neither depth,
        // emission, cell lookup nor any edit/replacement is computed up front.
        var code = bounds.Body.Instructions;
        var call = code.FirstOrDefault(i => i.Operand is MethodDefinition { Name: "TryClassifyTile" });
        if (call?.Operand is not MethodDefinition { IsPrivate: true } classifier ||
            call.Next.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) ||
            call.Next.Operand is not Instruction reject || classifier.Parameters.Count != 12 ||
            classifier.DeclaringType.Methods.Where(m => m.HasBody)
                .Sum(m => m.Body.Instructions.Count(i => i.Operand == classifier)) != 1) return;
        var begin = code[code.IndexOf(call) - 13];
        if (begin.OpCode != OpCodes.Ldarg_0 || begin.Previous.OpCode.Code is not (Code.Beq or Code.Beq_S)
            || code.Any(i => i.Operand == begin)) return;
        var tests = classifier.Body.Instructions;
        var abs = tests.FirstOrDefault(i => i.Operand is MethodReference { Name: "Abs", DeclaringType.Name: "MathF" });
        if (abs == null || tests.IndexOf(abs) < 5) return;
        var part = tests.Skip(tests.IndexOf(abs) - 5).Take(16).ToArray();
        if (part.Length != 16 || part[7].OpCode.Code is not (Code.Bgt or Code.Bgt_S) ||
            part[15].OpCode.Code is not (Code.Bgt or Code.Bgt_S) || part[7].Operand != part[15].Operand ||
            part[13].Operand is not MethodReference { Name: "Abs", DeclaringType.Name: "MathF" } ||
            !Equals(part[3].Operand,64f) || !Equals(part[11].Operand,64f) ||
            !Equals(part[6].Operand,.02f) || !Equals(part[14].Operand,.02f) ||
            tests.Any(i => i.Operand is Instruction dest && part.Contains(dest))) return;

        var candidate = new VariableDefinition(module.TypeSystem.Boolean);
        bounds.Body.Variables.Add(candidate);
        measure.Operand = module.ImportReference(combined);
        boundsIl.InsertAfter(measure, boundsIl.Create(OpCodes.Stloc, candidate));
        boundsIl.InsertBefore(begin, boundsIl.Create(OpCodes.Ldloc, candidate));
        boundsIl.InsertBefore(begin, boundsIl.Create(OpCodes.Brfalse, reject));
        var il = classifier.Body.GetILProcessor();
        foreach (var check in part) il.Remove(check);
        bounds.Body.SimplifyMacros();
        bounds.Body.OptimizeMacros();
    }

    internal static void BindTileInputs(ModuleDefinition module, TypeDefinition owner, Type host)
    {
        if (host.GetMethod("ReadTileQuad") is { IsStatic: true } read &&
            owner.Methods.FirstOrDefault(m => m.Name == "ApplyBatchEdits" && m.HasBody) is { } edits)
            BindQuadSnapshot(edits, module.ImportReference(read));
        if (host.GetMethod("TileCell") is { IsStatic: true } cell &&
            owner.Methods.FirstOrDefault(m => m.Name == "TryClassifyTile" && m.HasBody) is { } classify)
            BindTileCell(classify, module.ImportReference(cell));
    }

    private static void BindQuadSnapshot(MethodDefinition method, MethodReference read)
    {
        var code = method.Body.Instructions;
        var init = code.FirstOrDefault(i => i.OpCode == OpCodes.Initobj && i.Operand is TypeReference { Name: "QuadCopy" });
        if (init?.Previous?.Operand is not VariableDefinition copy || read.Parameters.Count != 7 ||
            init.Next?.Next?.Next?.Operand is not VariableDefinition item || item.VariableType.MetadataType != MetadataType.Object)
            return;
        string[] fields = { "Texture", "SortKey", "TopLeft", "TopRight", "BottomLeft", "BottomRight" };
        var stores = new FieldReference[fields.Length];
        var cursor = init.Next;
        for (int n = 0; n < fields.Length; n++)
        {
            if (cursor?.Operand != copy || cursor.Next?.OpCode != OpCodes.Ldsfld ||
                cursor.Next.Operand is not FieldReference access ||
                access.Name != (n < 2 ? "Get" + fields[n] : fields[n]) ||
                cursor.Next.Next?.Operand != item || cursor.Next.Next.Next?.OpCode != OpCodes.Callvirt)
                return;
            var store = cursor.Next.Next.Next.Next;
            if (n >= 2 && store?.OpCode == OpCodes.Ldobj) store = store.Next;
            if (store?.OpCode != OpCodes.Stfld || store.Operand is not FieldReference dest ||
                dest.Name != fields[n] || dest.DeclaringType.FullName != copy.VariableType.FullName ||
                read.Parameters[n + 1].ParameterType.FullName != dest.FieldType.FullName + "&") return;
            stores[n] = dest;
            cursor = store.Next;
        }
        if (cursor?.Operand != copy) return;
        var replace = code.Skip(code.IndexOf(init) + 1).TakeWhile(i => i != cursor).ToArray();
        if (code.Any(i => i.Operand is Instruction target && replace.Contains(target))) return;
        var il = method.Body.GetILProcessor();
        il.InsertBefore(cursor, il.Create(OpCodes.Ldloc, item));
        foreach (var field in stores)
        {
            il.InsertBefore(cursor, il.Create(OpCodes.Ldloca, copy));
            il.InsertBefore(cursor, il.Create(OpCodes.Ldflda, field));
        }
        il.InsertBefore(cursor, il.Create(OpCodes.Call, read));
        foreach (var i in replace) il.Remove(i);
    }

    private static void BindTileCell(MethodDefinition method, MethodReference cell)
    {
        var code = method.Body.Instructions;
        var round = code.FirstOrDefault(i => i.Operand is MethodReference { Name: "Round", DeclaringType.Name: "MathF" });
        var start = round?.Previous?.Previous?.Previous;
        if (start?.OpCode != OpCodes.Ldloc_2 || cell.Parameters.Count != 4 ||
            method.Body.Variables.Count < 6 ||
            method.Body.Variables.Skip(2).Take(4).Any(v => v.VariableType.MetadataType != MetadataType.Single)) return;
        var part = code.Skip(code.IndexOf(start)).Take(26).ToArray();
        if (part.Length != 26 || part[5].OpCode != OpCodes.Ldloc_3 ||
            part[4].Operand is not VariableDefinition { Index: 4 } col ||
            part[9].Operand is not VariableDefinition { Index: 5 } row ||
            part[17].Operand != part[25].Next || part[25].OpCode != OpCodes.Ble_Un_S ||
            part[25].Operand is not Instruction success || success != part[25].Next?.Next?.Next ||
            part.Count(i => i.Operand is float f && f == 64f) != 4 ||
            part.Count(i => i.Operand is float f && f == .02f) != 2 ||
            code.Any(i => i.Operand is Instruction target && part.Contains(target))) return;
        var il = method.Body.GetILProcessor();
        il.InsertBefore(start, il.Create(OpCodes.Ldloc_2));
        il.InsertBefore(start, il.Create(OpCodes.Ldloc_3));
        il.InsertBefore(start, il.Create(OpCodes.Ldloca, col));
        il.InsertBefore(start, il.Create(OpCodes.Ldloca, row));
        il.InsertBefore(start, il.Create(OpCodes.Call, cell));
        il.InsertBefore(start, il.Create(OpCodes.Brtrue, success));
        foreach (var op in part) il.Remove(op);
    }

    private static void BindCharacterFilter(ModuleDefinition module, Type host)
    {
        if (module.Mvid != StarDuo.Compatibility.LightingModules.Dynamic ||
            host.GetMethod("FilterCharacter", new[] { typeof(float[]), typeof(int), typeof(int),
                typeof(int), typeof(float[]) }) is not { IsStatic: true } filter ||
            filter.ReturnType != typeof(float[])) return;
        var method = module.GetType(Rendering + "CharacterNormalBuilder")?.Methods.FirstOrDefault(m =>
            m.Name == "Gaussian" && m.IsStatic && m.HasBody && m.ReturnType.FullName == "System.Single[]" &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(new[] {
                "System.Single[]", "System.Int32", "System.Int32", "System.Single" }));
        if (method == null || method.Body.HasExceptionHandlers) return;
        var body = method.Body;
        if (body.Variables.Count < 5 || body.Variables[0].VariableType.MetadataType != MetadataType.Int32 ||
            body.Variables[1].VariableType.FullName != "System.Single[]") return;
        // Enter after weight normalization, just before the two scratch allocations.
        var resume = body.Instructions.FirstOrDefault(i => i.Offset == 0x73);
        if (resume == null || resume.Previous?.OpCode.Code != Code.Blt_S ||
            !body.Instructions.Skip(body.Instructions.IndexOf(resume)).Take(10).Select(i => i.OpCode.Code)
                .SequenceEqual(new[] { Code.Ldarg_0, Code.Ldlen, Code.Conv_I4, Code.Newarr, Code.Stloc_3,
                    Code.Ldarg_0, Code.Ldlen, Code.Conv_I4, Code.Newarr, Code.Stloc_S })) return;
        var il = body.GetILProcessor();
        void Add(Instruction op) => il.InsertBefore(resume, op);
        var fallback = il.Create(OpCodes.Pop);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldarg_1));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Ldloc_0));
        Add(il.Create(OpCodes.Ldloc_1));
        Add(il.Create(OpCodes.Call, module.ImportReference(filter)));
        Add(il.Create(OpCodes.Dup));
        Add(il.Create(OpCodes.Brfalse_S, fallback));
        Add(il.Create(OpCodes.Ret));
        Add(fallback);
    }

    // The verified renderer freezes map and tile art inputs in CollectInputs,
    // then either runs on the draw thread or schedules the same array-only
    // builder. Opt into its existing worker for a cold, full-location mask.
    // Keep the original moving-window, refresh, retry and upload policies.
    private static void BindColdWaterMask(ModuleDefinition module)
    {
        const string water = Rendering + "Water.";
        var window = module.GetType(water + "WaterMaskWindow");
        var builder = module.GetType(water + "WaterMaskBuilder");
        if (window == null || builder == null) return;
        var ensure = window.Methods.FirstOrDefault(m => m.Name == "Ensure" && m.HasBody && m.Parameters.Count == 7);
        var start = window.Methods.FirstOrDefault(m => m.Name == "StartBuild" && m.HasBody && m.Parameters.Count == 7);
        var wait = window.Methods.FirstOrDefault(m => m.Name.StartsWith("<Ensure>g__Waiting|", StringComparison.Ordinal) && m.HasBody);
        var run = builder.Methods.FirstOrDefault(m => m.Name == "Run" && m.HasBody && m.Parameters.Count == 1);
        if (ensure == null || start == null || wait == null || run == null ||
            start.Parameters[6].ParameterType.MetadataType != MetadataType.Boolean ||
            run.ReturnType.MetadataType != MetadataType.Void || run.IsStatic) return;

        var locals = ensure.Body.Variables;
        var code = ensure.Body.Instructions;
        var starts = code.Where(i => i.OpCode == OpCodes.Call && i.Operand == start).ToArray();
        var prepared = window.Fields.FirstOrDefault(f => f.Name == "_prepared" && f.FieldType.MetadataType == MetadataType.Boolean);
        var faulted = window.Fields.FirstOrDefault(f => f.Name == "_backgroundFaulted" && f.FieldType.MetadataType == MetadataType.Boolean);
        var surface = window.Fields.FirstOrDefault(f => f.Name == "_texture");
        var shore = window.Fields.FirstOrDefault(f => f.Name == "_shoreDistanceTexture");
        var cancelled = builder.Fields.FirstOrDefault(f => f.Name == "_cancelled" && f.FieldType is RequiredModifierType mod &&
            mod.ModifierType.FullName == "System.Runtime.CompilerServices.IsVolatile" && mod.ElementType.MetadataType == MetadataType.Boolean);
        if (prepared == null || faulted == null || surface == null || shore == null || cancelled == null ||
            locals.Count <= 13 || new[] { 4, 11, 13 }.Any(n => locals[n].VariableType.MetadataType != MetadataType.Boolean) ||
            starts.Length != 2 || starts[0].Previous?.Operand != locals[13] ||
            starts[1].Previous?.OpCode != OpCodes.Ldc_I4_0 ||
            !start.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "Run", DeclaringType.FullName: "System.Threading.Tasks.Task" }) ||
            !start.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "CollectInputs" })) return;

        var policy = code.Where(i => i.Operand == locals[13] && i.OpCode.Code is Code.Stloc_S or Code.Stloc).ToArray();
        var visible = wait.Body.Instructions.FirstOrDefault(i => i.Operand is MethodReference { Name: "get_HasVisibleWater" });
        if (policy.Length != 1 || policy[0].Next is not { } resume ||
            resume.Next?.Operand is not FieldReference { Name: "_activeTask" } ||
            visible?.Next is not { } test || test.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S)) return;

        // v4 includes the mod's entry preference, device size and pixel cap.
        // v11 means both old textures are valid. Do not reinterpret an
        // invalidated partial pair as a first visit or change the second,
        // synchronous StartBuild after a worker fault.
        var body = ensure.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        void Add(Instruction op) => il.InsertBefore(resume, op);
        Add(il.Create(OpCodes.Ldloc, locals[4]));
        Add(il.Create(OpCodes.Brfalse, resume));
        Add(il.Create(OpCodes.Ldloc, locals[11]));
        Add(il.Create(OpCodes.Brtrue, resume));
        foreach (var field in new[] { prepared, surface, shore, faulted })
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, field));
            Add(il.Create(OpCodes.Brtrue, resume));
        }
        Add(il.Create(OpCodes.Ldc_I4_1));
        Add(il.Create(OpCodes.Stloc, locals[13]));
        body.OptimizeMacros();

        // Keep visibility and revision tracking intact. Until the first
        // staged upload completes let the game's water draw normally.
        var pending = wait.Body.GetILProcessor();
        pending.InsertBefore(test, pending.Create(OpCodes.Ldarg_0));
        pending.InsertBefore(test, pending.Create(OpCodes.Ldfld, prepared));
        pending.InsertBefore(test, pending.Create(OpCodes.And));

        // A second warp may abandon a queued job before it gets CPU time.
        var first = run.Body.Instructions[0];
        var worker = run.Body.GetILProcessor();
        worker.InsertBefore(first, worker.Create(OpCodes.Ldarg_0));
        worker.InsertBefore(first, worker.Create(OpCodes.Volatile));
        worker.InsertBefore(first, worker.Create(OpCodes.Ldfld, cancelled));
        worker.InsertBefore(first, worker.Create(OpCodes.Brfalse, first));
        worker.InsertBefore(first, worker.Create(OpCodes.Ret));
    }

    // Only enter at the start of the existing box filter, after the solver
    // has chosen its seeds, propagated arrivals and cloned the result.
    private static void BindFilter(ModuleDefinition module, MethodReference filter, bool swash)
    {
        var shore = module.GetType(Rendering + "Water.Ocean.CoastalFieldMap");
        var method = shore?.Methods.FirstOrDefault(m => m.Name == (swash ? "BuildSwashArrival" : "BuildPropagation"));
        if (method == null || !method.IsStatic || !method.HasBody) return;
        var body = method.Body;
        var locals = body.Variables;
        var code = body.Instructions;
        if (code.Any(i => i.Operand is MethodReference op && op.FullName == filter.FullName)) return;
        var clone = code.Where(i => i.Operand is MethodReference callee &&
            callee.DeclaringType.FullName == "System.Array" && callee.Name == "Clone").ToArray();
        var copy = code.Where(i => i.Operand is MethodReference callee &&
            callee.DeclaringType.FullName == "System.Array" && callee.Name == "Copy").ToArray();
        if (clone.Length != 1 || copy.Length != 1 || clone[0].Next?.Next?.Next is not { } first ||
            first.OpCode != OpCodes.Ldc_I4_0 || first.Next?.Next?.Operand is not Instruction condition ||
            condition.Next?.OpCode != (swash ? OpCodes.Ldc_I4_6 : OpCodes.Ldc_I4_4) ||
            condition.Next.Next?.OpCode.Code is not (Code.Blt or Code.Blt_S) ||
            condition.Next.Next.Operand != first.Next.Next.Next || condition.Next.Next.Next is not { } after ||
            code.IndexOf(copy[0]) <= code.IndexOf(first) || code.IndexOf(copy[0]) >= code.IndexOf(condition))
            return;

        int field = swash ? 1 : 20, scratch = swash ? 6 : 29;
        if (locals.Count <= scratch || locals[field].VariableType.FullName != "System.Single[]" ||
            locals[scratch].VariableType.FullName != "System.Single[]" ||
            clone[0].Next.Next.Operand != locals[scratch] || copy[0].Previous?.Previous?.Previous?.Operand != locals[scratch])
            return;
        FieldDefinition? wet = null, mask = null;
        if (swash)
        {
            if (locals[2].VariableType.FullName != "System.Boolean[]" || method.Parameters.Count != 5 ||
                method.Parameters.Skip(3).Any(p => p.ParameterType.MetadataType != MetadataType.Int32) ||
                clone[0].Previous.OpCode != OpCodes.Ldloc_1) return;
        }
        else
        {
            if (locals[0].VariableType is not TypeDefinition state || !state.IsValueType ||
                locals[2].VariableType.MetadataType != MetadataType.Int32 ||
                locals[3].VariableType.MetadataType != MetadataType.Int32 || clone[0].Previous.Operand != locals[field]) return;
            wet = state.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == "water" && f.FieldType.FullName == "System.Boolean[]");
            mask = state.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == "reached" && f.FieldType.FullName == "System.Boolean[]");
            if (wet == null || mask == null) return;
        }

        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var at = first;
        void Emit(Instruction i) { il.InsertAfter(at, i); at = i; }
        at.OpCode = OpCodes.Ldloc;
        at.Operand = locals[field];
        Emit(il.Create(OpCodes.Ldloc, locals[scratch]));
        if (swash)
        {
            Emit(il.Create(OpCodes.Ldloc, locals[2]));
            Emit(il.Create(OpCodes.Ldnull));
            Emit(il.Create(OpCodes.Ldarg, method.Parameters[3]));
            Emit(il.Create(OpCodes.Ldarg, method.Parameters[4]));
        }
        else
        {
            Emit(il.Create(OpCodes.Ldloca, locals[0]));
            Emit(il.Create(OpCodes.Ldfld, mask!));
            Emit(il.Create(OpCodes.Ldloca, locals[0]));
            Emit(il.Create(OpCodes.Ldfld, wet!));
            Emit(il.Create(OpCodes.Ldloc, locals[2]));
            Emit(il.Create(OpCodes.Ldloc, locals[3]));
        }
        Emit(il.Create(OpCodes.Ldc_I4, swash ? 6 : 4));
        Emit(il.Create(OpCodes.Call, filter));
        Emit(il.Create(OpCodes.Brtrue, after));
        Emit(il.Create(OpCodes.Ldc_I4_0));
        body.OptimizeMacros();
    }

    // This heap never escapes the arrival-time solver. Bind the local and
    // all five call sites together, leaving the ocean model itself untouched.
    private static void BindWaveFront(ModuleDefinition module, Type native)
    {
        var type = module.GetType(Rendering + "Water.Ocean.CoastalFieldMap");
        var heap = type?.NestedTypes.FirstOrDefault(t => t.Name == "MinHeap");
        var method = type?.Methods.FirstOrDefault(m => m.Name == "BuildPropagation");
        if (heap == null || method == null || !method.HasBody) return;
        var locals = method.Body.Variables.Where(v => v.VariableType.FullName == heap.FullName).ToArray();
        var sites = method.Body.Instructions.Where(i => i.Operand is MemberReference m &&
            m.DeclaringType?.FullName == heap.FullName).ToArray();
        if (locals.Length != 1 || sites.Length != 5 || sites[0].OpCode != OpCodes.Newobj ||
            sites.Skip(1).Any(i => i.OpCode != OpCodes.Callvirt) ||
            native.GetConstructor(new[] { typeof(int) }) is not { } ctor ||
            native.GetMethod("Push") is not { } push || native.GetMethod("Pop") is not { } pop ||
            native.GetProperty("Count")?.GetMethod is not { } count)
            return;
        var bindings = new[] { module.ImportReference(ctor), module.ImportReference(push),
            module.ImportReference(pop), module.ImportReference(push), module.ImportReference(count) };
        for (int i = 0; i < sites.Length; ++i)
        {
            var target = bindings[i];
            if (sites[i].Operand is not MethodReference old || old.Name != target.Name ||
                !old.HasThis || !target.HasThis || old.ReturnType.FullName != target.ReturnType.FullName ||
                !old.Parameters.Select(p => p.ParameterType.FullName)
                    .SequenceEqual(target.Parameters.Select(p => p.ParameterType.FullName))) return;
        }
        locals[0].VariableType = bindings[0].DeclaringType;
        for (int i = 0; i < sites.Length; ++i) sites[i].Operand = bindings[i];
        BindPropagation(method, native, sites[2], sites[4]);
    }

    // Enter once between seed generation and the initial Count test. On a
    // missing kernel or an unexpected grid, keep the original traversal.
    private static void BindPropagation(MethodDefinition method, Type native, Instruction pop, Instruction count)
    {
        var body = method.Body;
        var v = body.Variables;
        if (!method.IsStatic || !method.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(new[]
            { "System.Byte[]", "System.Single[]", "System.Single[]", "System.Int32", "System.Int32", "System.Int32", "System.Int32" }) ||
            v.Count <= 24 || v[0].VariableType is not TypeDefinition capture || !capture.IsValueType ||
            capture.Fields.FirstOrDefault(f => f.Name == "water" && !f.IsStatic && f.FieldType.FullName == "System.Boolean[]") is not { } water ||
            v[2].VariableType.MetadataType != MetadataType.Int32 || v[3].VariableType.MetadataType != MetadataType.Int32 ||
            v[18].VariableType.MetadataType != MetadataType.Single || v[24].VariableType.MetadataType != MetadataType.Single ||
            new[] { 5, 19, 20, 21 }.Any(n => v[n].VariableType.FullName != "System.Single[]") ||
            v[22].VariableType.FullName != "System.Byte[]" ||
            native.GetMethod("Propagate", new[] { typeof(int), typeof(int), typeof(int), typeof(float), typeof(float),
                typeof(bool[]), typeof(float[]), typeof(float[]), typeof(float[]), typeof(float[]), typeof(byte[]) })
                is not { IsStatic: false } kernel || kernel.ReturnType != typeof(bool))
            return;

        if (pop.Previous?.Operand != v[23] || count.Previous?.Operand != v[23] ||
            pop.Previous.Previous is not { } enter || enter.OpCode.Code is not (Code.Br or Code.Br_S) ||
            enter.Operand != count.Previous || enter.Previous?.Operand != v[24] ||
            enter.Previous.Previous?.Operand is not .3f ||
            count.Next?.OpCode != OpCodes.Ldc_I4_0 || count.Next.Next?.OpCode.Code is not (Code.Bgt or Code.Bgt_S) ||
            count.Next.Next.Operand != pop.Previous || count.Next.Next.Next is not { } after ||
            after.Operand != v[20] || after.Next?.Next?.Operand != water || after.Next.Next.Next?.Operand != v[5])
            return;

        body.SimplifyMacros();
        var il = body.GetILProcessor();
        void Load(int slot) => il.InsertBefore(enter, il.Create(OpCodes.Ldloc, v[slot]));
        Load(23); // WaveFront
        Load(2);
        Load(3);
        il.InsertBefore(enter, il.Create(OpCodes.Ldarg, method.Parameters[6]));
        Load(18);
        Load(24);
        il.InsertBefore(enter, il.Create(OpCodes.Ldloca, v[0]));
        il.InsertBefore(enter, il.Create(OpCodes.Ldfld, water));
        foreach (int slot in new[] { 5, 19, 20, 21, 22 }) Load(slot);
        il.InsertBefore(enter, il.Create(OpCodes.Callvirt, method.Module.ImportReference(kernel)));
        il.InsertBefore(enter, il.Create(OpCodes.Brtrue, after));
        body.OptimizeMacros();
    }

    // Use the original per-worker scratch arrays. Only an exact parameter
    // layout can be bound. The original routine remains the fallback.
    private static void BindTransform(ModuleDefinition module, Type host, string typeName, string operation,
        string kernel, params string[] buffers)
    {
        var type = module.GetType(Rendering + typeName);
        var method = type?.Methods.FirstOrDefault(m => m.Name == operation);
        if (type == null || method == null || !method.HasBody || method.Body.HasExceptionHandlers ||
            method.ReturnType.MetadataType != MetadataType.Void || method.Parameters.Count == 0 ||
            method.Body.Instructions.Count == 0 || host.GetMethod(kernel) is not { IsStatic: true } native ||
            native.ReturnType != typeof(bool) || method.Body.Instructions.Any(i =>
                i.Operand is MethodReference installed && installed.Name == kernel && installed.DeclaringType.FullName == host.FullName))
            return;
        var parameters = method.Parameters.AsEnumerable();
        var fields = Array.Empty<FieldDefinition>();
        if (buffers.Length > 0)
        {
            var owner = type;
            if (method.IsStatic)
            {
                var receiver = method.Parameters[0].ParameterType;
                owner = type.NestedTypes.FirstOrDefault(t => t.FullName == receiver.FullName);
                if (owner == null || owner.IsValueType) return;
                parameters = parameters.Skip(1);
            }
            fields = buffers.Select(n => owner.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == n))
                .OfType<FieldDefinition>().ToArray();
            if (fields.Length != buffers.Length) return;
        }
        else if (!method.IsStatic) return;
        if (!fields.Select(f => f.FieldType.FullName).Concat(parameters.Select(p => p.ParameterType.FullName))
            .SequenceEqual(native.GetParameters().Select(p => p.ParameterType.FullName)))
            return;

        var il = method.Body.GetILProcessor();
        var fallback = method.Body.Instructions[0];
        foreach (var field in fields)
        {
            il.InsertBefore(fallback, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(fallback, il.Create(OpCodes.Ldfld, field));
        }
        foreach (var parameter in parameters)
            il.InsertBefore(fallback, il.Create(OpCodes.Ldarg, parameter));
        il.InsertBefore(fallback, il.Create(OpCodes.Call, module.ImportReference(native)));
        il.InsertBefore(fallback, il.Create(OpCodes.Brfalse, fallback));
        il.InsertBefore(fallback, il.Create(OpCodes.Ret));
    }

    // Keep the mod's classification, edge weights, initial grid, convergence
    // settings and outer reweighting. Only move the repeated inner relaxation.
    private static void BindHeightSweeps(MethodDefinition method, MethodReference relax, Type host)
    {
        if (!method.IsStatic || !method.HasBody || method.Body.HasExceptionHandlers ||
            method.ReturnType.FullName != "System.Single[]" ||
            !method.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(new[]
                { "System.Int32", "System.Int32", "System.Byte[]", "System.Single[]" }))
            return;
        var body = method.Body;
        var locals = body.Variables;
        if (locals.Count <= 5 || new[] { 1, 2, 3, 5 }.Any(n => locals[n].VariableType.FullName != "System.Single[]"))
            return;
        if (body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == relax.FullName))
            return;
        var limits = body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_I4 && i.Operand is 150).ToArray();
        if (limits.Length != 1 || limits[0].Next?.OpCode.Code is not (Code.Blt or Code.Blt_S) ||
            limits[0].Next.Operand is not Instruction loop ||
            loop.Previous?.OpCode.Code is not (Code.Br or Code.Br_S) || loop.Previous.Operand != limits[0].Previous ||
            loop.Previous.Previous?.Previous is not { } first || first.OpCode != OpCodes.Ldc_I4_0 ||
            limits[0].Next.Next is not { } done)
            return;
        var constants = body.Instructions.SkipWhile(i => i != loop).TakeWhile(i => i != done)
            .Where(i => i.OpCode == OpCodes.Ldc_R4).Select(i => (float)i.Operand).ToArray();
        if (!constants.SequenceEqual(new[] { 0f, 0f, 0f, 0f, 1.9f, .05f }))
            return;

        body.SimplifyMacros();
        var il = body.GetILProcessor();
        // Keep incoming edges, including the pass without reweighting.
        var at = first;
        void Emit(Instruction next) { il.InsertAfter(at, next); at = next; }
        at.OpCode = OpCodes.Ldarg_0;
        at.Operand = null;
        Emit(il.Create(OpCodes.Ldarg_1));
        foreach (int n in new[] { 1, 2, 3, 5 }) Emit(il.Create(OpCodes.Ldloc, locals[n]));
        Emit(il.Create(OpCodes.Ldc_I4, (int)limits[0].Operand));
        Emit(il.Create(OpCodes.Ldc_R4, constants[4]));
        Emit(il.Create(OpCodes.Ldc_R4, constants[5]));
        Emit(il.Create(OpCodes.Call, relax));
        Emit(il.Create(OpCodes.Brtrue, done));
        Emit(il.Create(OpCodes.Ldc_I4_0));

        // Only extend the verified pure method with one terminal return.
        // Never cache the enclosing terrain builder, location or gully state.
        var ret = body.Instructions.Last();
        var types = new[] { typeof(int), typeof(int), typeof(byte[]), typeof(float[]) };
        if (ret.OpCode == OpCodes.Ret && body.Instructions.Count(i => i.OpCode == OpCodes.Ret) == 1 &&
            !body.Instructions.Any(i => i.Operand == ret || i.Operand is Instruction[] edges && edges.Contains(ret)) &&
            host.GetMethod("FindCorners", types) is { IsStatic: true } find && find.ReturnType == typeof(float[]) &&
            host.GetMethod("SaveCorners", new[] { typeof(float[]) }.Concat(types).ToArray()) is { IsStatic: true } save &&
            save.ReturnType == typeof(float[]))
        {
            var start = body.Instructions[0];
            void Load(Instruction before)
            {
                foreach (var parameter in method.Parameters)
                    il.InsertBefore(before, il.Create(OpCodes.Ldarg, parameter));
            }
            Load(start);
            il.InsertBefore(start, il.Create(OpCodes.Call, method.Module.ImportReference(find)));
            il.InsertBefore(start, il.Create(OpCodes.Dup));
            il.InsertBefore(start, il.Create(OpCodes.Brtrue, ret));
            il.InsertBefore(start, il.Create(OpCodes.Pop));
            Load(ret);
            il.InsertBefore(ret, il.Create(OpCodes.Call, method.Module.ImportReference(save)));
        }
        body.OptimizeMacros();
    }
}
