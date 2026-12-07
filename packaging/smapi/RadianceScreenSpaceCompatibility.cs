using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

// DynamicShader chooses its rule inside SpriteBatcher.DrawBatch, at submission.
// The pending SMAPI world, an offscreen tile map and a screen copy can all
// be submitted from the same Radiance callback.
public static class RadianceScreenSpaceCompatibility
{
    private enum Submission { None, World, Screen, MirrorMap, MirrorCopy }
    [ThreadStatic] private static object? submitting;
    [ThreadStatic] private static Submission kind;
    private static readonly Func<SpriteBatch,object>? GetBatcher = typeof(SpriteBatch).Assembly
        .GetType("Microsoft.Xna.Framework.Graphics.HostedDynamicShader")?.GetMethod("GetBatcher")?.CreateDelegate<Func<SpriteBatch,object>>();
    private static readonly long[] resolved = new long[5];
    private static bool observed;
    private static long deferredReleases;
    private static bool IsTextureCopy => kind is Submission.Screen or Submission.MirrorCopy;

    // Called after DS has selected its own rule, before its original switch.
    // Rule zero leaves the copy in texture space. Its bookkeeping stays with
    // the Mod; a world queue can only be drained by a compatible submission.
    public static int SubmissionRule(int originalRule, object batcher)
    {
        if (submitting is null || !ReferenceEquals(batcher, submitting)) return originalRule;
        resolved[(int)kind]++;
        if (!observed)
        {
            observed = true;
            AppDomain.CurrentDomain.SetData("StarDuo.Radiance.DeferredReleases", (Func<long>)(() => deferredReleases));
            AppDomain.CurrentDomain.SetData("StarDuo.Radiance.ScreenSpace","matched-batch-submission");
            AppDomain.CurrentDomain.SetData("StarDuo.Radiance.BatchCounts", (Func<long[]>)(() => (long[])resolved.Clone()));
        }
        return IsTextureCopy ? 0 : originalRule;
    }

    // Called only after DS has matched the nonempty queue to this batcher. Two
    // passes may share a SpriteBatch without sharing a render target or space.
    public static bool DeferWorldRelease(object batcher)
    {
        if (!IsTextureCopy || !ReferenceEquals(batcher, submitting)) return false;
        deferredReleases++;
        return true;
    }

    private static void Submit(SpriteBatch batch, Submission next)
    {
        var previous = submitting;
        var priorKind = kind;
        submitting = GetBatcher?.Invoke(batch);
        kind = next;
        try { batch.End(); }
        finally { submitting = previous; kind = priorKind; }
    }
    public static void EndWorld(SpriteBatch batch) => Submit(batch, Submission.World);
    public static void EndScreen(SpriteBatch batch) => Submit(batch, Submission.Screen);
    public static void EndMirrorMap(SpriteBatch batch) => Submit(batch, Submission.MirrorMap);
    public static void EndMirrorCopy(SpriteBatch batch) => Submit(batch, Submission.MirrorCopy);

    private static bool Call(Instruction? i, string type, string method) =>
        i?.Operand is MethodReference m && m.DeclaringType.FullName == type && m.Name == method;
    private static bool AlreadyPatched(MethodDefinition m) => m.Body.Instructions.Any(i =>
        i.Operand is MethodReference hook && hook.DeclaringType.FullName == typeof(RadianceScreenSpaceCompatibility).FullName);

    internal static string RewriteDynamic(ModuleDefinition module)
    {
        if (!StarDuo.Compatibility.LightingModules.Matches("Nook.DynamicShader",module.Name,module.Mvid)) return "unknown-mvid";
        var method = module.GetType("DynamicShader.Core.Rendering.Perspective.PerspectiveRenderer")?.Methods
            .SingleOrDefault(m => m.Name == "OnDrawBatch" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "System.Object");
        if (method?.HasBody != true) return "missing-dynamic-submit";
        if (AlreadyPatched(method)) return "already-wrapped";
        var foreign = method.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldfld && i.Operand is FieldReference {Name:"_foreignRule"});
        var rule = foreign?.Next?.Next;
        while (rule?.OpCode == OpCodes.Nop) rule = rule.Next;
        if (foreign?.Next?.OpCode != OpCodes.Stloc_0 || rule?.OpCode != OpCodes.Ldloc_0 ||
            rule.Next.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S) || method.Body.Variables[0].VariableType.Name != "PerspectiveBatchRule")
            return "unexpected-dynamic-rule-join";
        var release = module.GetType("DynamicShader.Core.Rendering.Perspective.PerspectiveBatchRewriter")?.Methods
            .SingleOrDefault(m => m.Name == "ReleaseHeld" && m.Parameters.Count == 3 && m.Parameters[2].ParameterType.FullName == "System.Int32");
        // ReleaseHeld first rejects an empty/foreign queue, then clamps the count.
        // Branch here before a single quad is emitted or its queue indices change.
        var clamp = release?.Body.Instructions.SingleOrDefault(i => Call(i,"System.Math","Min") &&
            i.Previous?.Operand is FieldReference { Name:"_heldCount" });
        if (release == null || clamp?.Next?.OpCode.Code is not (Code.Starg or Code.Starg_S) ||
            clamp.Next.Operand != release.Parameters[2] || clamp.Next.Next is not { } emit ||
            !release.Body.Instructions.Any(i => i.Operand is FieldReference { Name:"_heldBatcher" } &&
                i.Next?.OpCode.Code is Code.Beq or Code.Beq_S && i.Next.Operand == clamp.Previous.Previous.Previous))
            return "unexpected-held-release";
        var heldIL = release.Body.GetILProcessor();
        heldIL.InsertBefore(emit, heldIL.Create(OpCodes.Ldarg_1));
        heldIL.InsertBefore(emit, heldIL.Create(OpCodes.Call,module.ImportReference(typeof(RadianceScreenSpaceCompatibility)
            .GetMethod(nameof(DeferWorldRelease))!)));
        heldIL.InsertBefore(emit, heldIL.Create(OpCodes.Brfalse_S,emit));
        heldIL.InsertBefore(emit, heldIL.Create(OpCodes.Ret));

        var il = method.Body.GetILProcessor();
        var arg = il.Create(OpCodes.Ldarg_1);
        var select = il.Create(OpCodes.Call,module.ImportReference(typeof(RadianceScreenSpaceCompatibility).GetMethod(nameof(SubmissionRule))!));
        il.InsertAfter(rule,arg); il.InsertAfter(arg,select);
        var save = il.Create(OpCodes.Stloc_0); il.InsertAfter(select,save); il.InsertAfter(save,il.Create(OpCodes.Ldloc_0));
        return "applied";
    }

    internal static string Rewrite(ModuleDefinition module)
    {
        if (!StarDuo.Compatibility.LightingModules.Matches("phuicmt.SDVRadiance",module.Name,module.Mvid)) return "unknown-mvid";
        var pipe = module.GetType("SDVRadiance.RenderPipeline");
        var apply = pipe?.Methods.SingleOrDefault(m => m.Name == "Apply" && m.Parameters.Count == 2 && m.Parameters[0].ParameterType.Name == "SpriteBatch");
        if (pipe is null || apply?.HasBody != true) return "missing-world-flush";
        if (AlreadyPatched(apply)) return "already-wrapped";
        const string batch = "Microsoft.Xna.Framework.Graphics.SpriteBatch";
        static bool End(Instruction i) => Call(i,"Microsoft.Xna.Framework.Graphics.SpriteBatch","End");
        var sites = new List<(Instruction Site,string Hook)>();
        var world = apply.Body.Instructions.Where(End).ToArray();
        if (world.Length != 1 || !apply.Body.Instructions.Any(i => Call(i,batch,"Begin"))) return "unexpected-world-ownership";
        sites.Add((world[0],nameof(EndWorld)));
        // These are deferred screen/texture-space passes. Recovery methods also
        // contain a cleanup End whose pending contents are unknown: leave it alone.
        var copies = new (string Method,int Count)[] {
            ("CaptureSceneForChain",1), ("UpscaleToWindow",1), ("FinishFrame",1),
            ("PassAdd",1), ("DrawFull",2), ("BlendBackSource",1), ("DrawFullReadBack",1),
            ("DrawFloodInBands",1), ("UpdateAutoExposure",1), ("KeepTunerBackdrop",3),
            ("PassOverFailedStage",1), ("RecoverFromChainFailure",1), ("DrawRainbowsBehindSprites",2),
            ("RedrawEventSkipButton",1), ("CaptureBurstFrame",1), ("WriteDump",1)
        };
        foreach (var (name,count) in copies)
        {
            var ends = pipe.Methods.Where(m => m.Name == name && m.HasBody).SelectMany(m => m.Body.Instructions)
                .Where(i => End(i) && Call(i.Previous?.Previous,batch,"Draw")).ToArray();
            if (ends.Length != count) return "unexpected-screen-submit-"+name;
            foreach (var site in ends) sites.Add((site,nameof(EndScreen)));
        }
        foreach (var (typeName,name,count) in new[] { ("SDVRadiance.LightningEffects","DrawAfterglow",1), ("SDVRadiance.ScreenEdgeDrops","Draw",4) })
        {
            var method = module.GetType(typeName)?.Methods.SingleOrDefault(m => m.Name == name && m.HasBody);
            var ends = method?.Body.Instructions.Where(End).ToArray();
            if (ends?.Length != count) return "unexpected-overlay-submit-"+name;
            foreach (var site in ends) sites.Add((site,nameof(EndScreen)));
        }
        var mirror = pipe.Methods.SingleOrDefault(m => m.Name == "BakeSceneryReflectionCore");
        var endsMirror = mirror?.Body.Instructions.Where(End).ToArray();
        if (endsMirror?.Length != 3 ||
            endsMirror[0].Previous?.Previous.Operand is not MethodReference {Name:"EndScene"} ||
            !Call(endsMirror[1].Previous?.Previous,batch,"Draw")) return "unexpected-mirror-map-or-copy";
        sites.Add((endsMirror[0],nameof(EndMirrorMap)));
        sites.Add((endsMirror[1],nameof(EndMirrorCopy)));
        // No inserted End, Begin or changes to exception regions. The existing
        // cleanup End, final target restoration and SMAPI-owned reopened batch survive.
        foreach (var (site,hook) in sites)
        {
            site.OpCode = OpCodes.Call;
            site.Operand = module.ImportReference(typeof(RadianceScreenSpaceCompatibility).GetMethod(hook)!);
        }
        return "applied";
    }
}
