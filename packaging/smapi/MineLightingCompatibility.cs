using System;
using System.Linq;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StardewValley;
using StardewValley.Locations;

namespace StardewModdingAPI.Framework.ModLoading;

public static class MineLightingCompatibility
{
    // Evaluate the active screen at draw time, including a save loaded directly into a mine.
    public static bool UseGameLighting()
    {
        var location = Game1.currentLocation;
        return location is MineShaft || location?.NameOrUniqueName is "Mine" or "SkullCave";
    }

    // Set by the performance recorder before gameplay. Only count actual guards
    // taken in a mine, separately from successful IL preparation.
    private static int[]? hits;
    private static bool checkedRecording;
    public static bool EnabledHere(bool configured) => configured && !SkipRadiance();
    public static bool SkipDynamic() => Skip(0);
    public static bool SkipRadiance() => Skip(1);
    private static bool Skip(int index)
    {
        if (!UseGameLighting()) return false;
        if (!checkedRecording)
        {
            hits = AppDomain.CurrentDomain.GetData("StarDuo.MineLightingHits") as int[];
            checkedRecording = true;
        }
        if (hits != null) hits[index]++;
        return true;
    }

    internal static string Rewrite(ModuleDefinition module, bool dynamic)
    {
        if (!RadiancePerformanceCompatibility.Verified(module) ||
            module.Mvid != (dynamic ? PhoneDynamicShader.SupportedModule : RadianceWeatherCompatibility.SupportedModule))
            return "unverified-entry";

        return dynamic ? RewriteDynamic(module) : RewriteRadiance(module);
    }

    private static string RewriteDynamic(ModuleDefinition module)
    {
        const string rendering = "DynamicShader.Core.Rendering.";
        const string frame = rendering + "Pipeline.FramePipeline";
        // Keep BeginWorld/EndWorld, warp invalidation and device recovery paired. Declining
        // a replacement pass lets the upstream hook draw the game's lightmap, water or scene.
        (string Type, string Name, MetadataType Result)[] passes = {
            (frame, "OnRendering", MetadataType.Void), (frame, "OnRenderedStep", MetadataType.Void),
            (frame, "OnRenderedWorld", MetadataType.Void), (frame, "OnWorldComposed", MetadataType.Void),
            (frame, "OnResolvedScene", MetadataType.Void), (frame, "RunScreenshotChunk", MetadataType.Void),
            (rendering + "Perspective.PerspectiveRenderer", "ShouldEnable", MetadataType.Boolean),
            (rendering + "Perspective.PerspectiveRenderer", "get_IsProjectionActive", MetadataType.Boolean),
            (rendering + "SpriteLightingRenderer", "PrepareWorld", MetadataType.Boolean),
            (rendering + "ShadowRenderer", "CanRenderShadow", MetadataType.Boolean),
            (rendering + "SceneLightingRenderer", "TryDrawNightLightmap", MetadataType.Boolean),
            (rendering + "Water.WaterReflectionRenderer", "TryDrawSurface", MetadataType.Boolean),
            (rendering + "Water.WaterReflectionRenderer", "DrawPrepared", MetadataType.Void),
            ("DynamicShader.Core.Patches.ScreenCompositePatches", "TryComposite", MetadataType.Boolean),
            ("DynamicShader.Core.Patches.ScreenBufferPatches", "NeedsWorldBuffer", MetadataType.Boolean),
            ("DynamicShader.Core.Wind.GrassWindAnimator", "GetRotationOffset", MetadataType.Single)
        };
        var methods = passes.Select(p => module.GetType(p.Type)?.Methods.SingleOrDefault(m =>
            m.Name == p.Name && m.HasBody && m.ReturnType.MetadataType == p.Result)).ToArray();
        if (methods.Any(m => m == null)) return "unexpected-dynamic-pass";
        foreach (var method in methods) ReturnInMine(method!);
        return "applied";
    }

    private static string RewriteRadiance(ModuleDefinition module)
    {
        var entry = module.GetType("SDVRadiance.ModEntry");
        var standingAside = module.GetType("SDVRadiance.HarmonyPatcher")?.Methods.SingleOrDefault(m => m.Name == "get_StandingAside");
        if (entry == null || standingAside?.HasBody != true) return "unexpected-radiance-entry";

        // Only mask reads in the render/update path. Config editors, hotkeys, presets,
        // diagnostics and serializers continue to read and write the actual user preference.
        var reads = new List<(MethodDefinition Method, Instruction[] Sites)>();
        foreach (var type in module.Types.Where(t => t.Namespace == "SDVRadiance"))
        foreach (var method in type.Methods.Where(m => m.HasBody))
        {
            bool usesSettings = type == entry
                ? method.Name is "get_EffectsActive" or "OnRenderedWorld" or "OnRenderingWorld" or "OnUpdateTicked" or "OnRenderingStep" or "OnRenderedStep"
                : type.Name is "ShadowRenderer" or "HorseArtShadow" or "RenderPipeline" or "ScreenEdgeDrops" or "LightningEffects" or "PowerSaver";
            var sites = method.Body.Instructions.Where(i =>
                (usesSettings && i.Operand is MethodReference getter && getter.Name == "get_Enabled" &&
                 getter.DeclaringType.FullName == "SDVRadiance.ModConfig") ||
                (i.OpCode == OpCodes.Ldsfld && i.Operand is FieldReference field && ReadCachedSwitch(method, field))).ToArray();
            if (sites.Length != 0) reads.Add((method, sites));
        }
        string[] required = { "get_EffectsActive", "OnRenderedWorld", "OnRenderingWorld", "OnUpdateTicked", "OnRenderingStep", "OnRenderedStep" };
        if (required.Any(name => !reads.Any(r => r.Method.DeclaringType == entry && r.Method.Name == name)))
            return "unexpected-radiance-switch";

        var effective = module.ImportReference(typeof(MineLightingCompatibility).GetMethod(nameof(EnabledHere))!);
        foreach (var (method, sites) in reads)
        {
            method.Body.SimplifyMacros();
            var il = method.Body.GetILProcessor();
            foreach (var site in sites) il.InsertAfter(site, il.Create(OpCodes.Call, effective));
            method.Body.OptimizeMacros();
        }
        // Includes original shadow suppression, screenshot/dump overrides and native lightmap ownership.
        ReturnInMine(standingAside, true);
        AddSpriteHookPredicate(module);
        return "applied";
    }

    private static void AddSpriteHookPredicate(ModuleDefinition module)
    {
        var recorder = module.GetType("SDVRadiance.SpriteDrawRecorder");
        var location = module.GetType("SDVRadiance.LocationDrawHook");
        var recording = recorder?.Fields.SingleOrDefault(f => f.IsStatic && f.Name == "_recording"
            && f.FieldType.MetadataType == MetadataType.Boolean);
        var depth = location?.Fields.SingleOrDefault(f => f.IsStatic && f.Name == "_drawDepth"
            && f.FieldType.MetadataType == MetadataType.Int32);
        var baseDepth = location?.Fields.SingleOrDefault(f => f.IsStatic && f.Name == "_baseDrawDepth"
            && f.FieldType.MetadataType == MetadataType.Int32);
        if (recording == null || depth == null || baseDepth == null ||
            location!.Methods.Any(m => m.Name == "__StarDuo_FloatDrawIdle")) return;
        const MethodAttributes flags = MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig;
        var recordingNow = new MethodDefinition("__StarDuo_RecordingSprites", flags, module.TypeSystem.Boolean);
        recorder!.Methods.Add(recordingNow);
        var il = recordingNow.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, recording);
        il.Emit(OpCodes.Ret);

        // In this exact module the recorder prefix AND finalizer are inert when
        // recording is false. Both location prefixes return at depth zero
        // or inside LocationDrawHook's base draw (including nested calls).
        // Consult the live fields on the calling thread, including nested batches.
        var idle = new MethodDefinition("__StarDuo_FloatDrawIdle", flags, module.TypeSystem.Boolean);
        location.Methods.Add(idle);
        il = idle.Body.GetILProcessor();
        var active = il.Create(OpCodes.Ldc_I4_0);
        var checkRecorder = il.Create(OpCodes.Call, recordingNow);
        il.Emit(OpCodes.Ldsfld, depth);
        il.Emit(OpCodes.Brfalse_S, checkRecorder);
        il.Emit(OpCodes.Ldsfld, baseDepth);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ble_S, active);
        il.Append(checkRecorder);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        il.Append(active);
        il.Emit(OpCodes.Ret);

        var sheets = module.GetType("SDVRadiance.SheetUpscaler")?.Methods
            .SingleOrDefault(m => m.Name == "__StarDuo_SheetsIdle");
        if (sheets == null) return;
        il = SpriteDrawCompatibility.Predicate(location, "__StarDuo_VectorDrawIdle").Body.GetILProcessor();
        active = il.Create(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, idle);
        il.Emit(OpCodes.Brfalse_S, active);
        il.Emit(OpCodes.Call, sheets);
        il.Emit(OpCodes.Ret);
        il.Append(active);
        il.Emit(OpCodes.Ret);
    }

    private static bool ReadCachedSwitch(MethodDefinition method, FieldReference field)
    {
        // Water and recording flags describe the previous draw on the first frame after a warp.
        return (field.DeclaringType.FullName, field.Name) switch {
            ("SDVRadiance.WaterDrawHook" or "SDVRadiance.LocationDrawHook", "Enabled") =>
                method.DeclaringType.FullName == field.DeclaringType.FullName,
            ("SDVRadiance.SpriteDrawRecorder", "Wanted") => method.Name == "BeginWorldSorted",
            ("SDVRadiance.HarmonyPatcher", "FreezeGameWater" or "LampGlowFromBulb" or "HoistCastMeter" or "HoistMineFloorNumber") => true,
            ("SDVRadiance.CameraSmoother", "Available") => method.Name == "Update",
            _ => false
        };
    }

    private static void ReturnInMine(MethodDefinition method, bool result = false)
    {
        var il = method.Body.GetILProcessor();
        var first = method.Body.Instructions[0];
        var check = method.Module.ImportReference(typeof(MineLightingCompatibility).GetMethod(result ? nameof(SkipRadiance) : nameof(SkipDynamic))!);
        // Fall through to the original first instruction even if it starts a protected region.
        var resume = il.Create(OpCodes.Nop);
        il.InsertBefore(first, il.Create(OpCodes.Call, check));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, resume));
        if (method.ReturnType.MetadataType == MetadataType.Boolean)
            il.InsertBefore(first, il.Create(result ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        else if (method.ReturnType.MetadataType == MetadataType.Single)
            il.InsertBefore(first, il.Create(OpCodes.Ldc_R4, 0f));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
        il.InsertBefore(first, resume);
    }
}
