using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

public static class PhoneDynamicShader
{
    // Only the inspected DynamicShader 1.1.0 binary uses this allocation and sampling layout.
    private static readonly Guid SupportedModule = new("6b63dc89-d491-44aa-82d2-1b05d375cb8e");

    internal static bool TryApply(string modId, ModuleDefinition module)
    {
        if (modId != "Nook.DynamicShader" || module.Mvid != SupportedModule || !OperatingSystem.IsIOS())
            return false;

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
        ApplyPerspectiveAcceleration(module, renderer);
        OptimizeLargeWaterSurfaces(module);
        return true;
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
    }

    // The compositor maps its result using the actual texture dimensions.
    // Keep the world and reflection-source geometry at the original scale.
    public static int WaterSurfaceDivisor(int width, int height, int preferred)
        => Math.Max(width, height) < 1600 ? preferred : preferred == 1 ? 2 : Math.Max(3, preferred);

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

        // Use the same batch items and by-ref vertices directly. Avoid dispatch
        // through emitted delegates for each quad in the interpreted mod.
        var rewriter = module.GetType(modNamespace + "PerspectiveBatchRewriter");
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
        MoveDepthRecording(module, native, depthRenderer, projection);
        if (native.GetMethod("MarkDepthVisibility") is { } visibility)
            DeferDepthSurfaces(module, depthRenderer, visibility);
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
        Setup(il.Create(OpCodes.Ldarg, rewrite.Parameters[2]));
        var rule = rewrite.Parameters[2].ParameterType.Resolve();
        Setup(il.Create(OpCodes.Ldc_I4, (int)rule.Fields.Single(f => f.Name == "Ground").Constant));
        Setup(il.Create(OpCodes.Bne_Un, initialize));
        Setup(il.Create(OpCodes.Ldloc, hasAnchors));
        Setup(il.Create(OpCodes.Brtrue, initialize));
        Setup(il.Create(OpCodes.Ldsfld, Field("TintObjects")));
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
        Setup(il.Create(OpCodes.Brfalse, initialize));
        Setup(il.Create(OpCodes.Ldarg_0));
        Setup(il.Create(OpCodes.Ldfld, Field("Terrain")));
        Setup(il.Create(OpCodes.Ldfld, terrainData));
        Setup(il.Create(OpCodes.Stloc, heights));

        var first = il.Create(OpCodes.Ldloc, fast);
        il.InsertBefore(regular, first);
        loop.Operand = first;
        void Run(Instruction i) => il.InsertBefore(regular, i);
        Run(il.Create(OpCodes.Brfalse, regular));
        Run(il.Create(OpCodes.Ldloc_1)); // SpriteBatchItem[]
        Run(il.Create(OpCodes.Ldloc, index));
        Run(il.Create(OpCodes.Ldloc_0)); // active count
        Run(il.Create(OpCodes.Ldloc, heights));
        foreach (var field in new[] { Field("PadX"), Field("PadTop"), Field("ViewportX"), Field("ViewportY") })
        {
            Run(il.Create(OpCodes.Ldarg_0));
            Run(il.Create(OpCodes.Ldfld, field));
        }
        foreach (var name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
        {
            Run(il.Create(OpCodes.Ldarg_0));
            Run(il.Create(OpCodes.Ldflda, Field("Projection")));
            Run(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == name)));
        }
        Run(il.Create(OpCodes.Ldarg_0));
        Run(il.Create(OpCodes.Ldfld, Field("ElevationReference")));
        Run(il.Create(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth")));
        Run(il.Create(OpCodes.Call, module.ImportReference(projectTiles)));
        Run(il.Create(OpCodes.Stloc, index));
        Run(il.Create(OpCodes.Ldloc, index));
        Run(il.Create(OpCodes.Ldloc_0));
        Run(il.Create(OpCodes.Bge, loop.Next));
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
        void Add(Instruction instruction) => il.InsertBefore(next, instruction);
        void Field(FieldDefinition field)
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, field));
        }
        // Keep the diagnostic path, including its per-quad log entries.
        Field(renderer.Fields.Single(field => field.Name == "_lightDumpRecording"));
        Add(il.Create(OpCodes.Brtrue, next));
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
        Add(il.Create(OpCodes.Call, module.ImportReference(native.GetMethod("RecordDepthBatch")!)));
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
        halfWidth = Math.Max(1, (int)Math.Ceiling(width * scale / 2));
        halfHeight = Math.Max(1, (int)Math.Ceiling(height * scale / 2));
        sampleScale = (float)scale;
        return current != null && !current.IsDisposed && !current.IsContentLost && ReferenceEquals(current.GraphicsDevice, device) &&
            current.Width == halfWidth && current.Height == halfHeight;
    }
}
