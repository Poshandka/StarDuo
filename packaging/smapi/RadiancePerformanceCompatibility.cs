using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

public static class RadiancePerformanceCompatibility
{
    // Keep the identity of the module read by Cecil. A later replacement of the
    // file on disk cannot bless different bytes or leak this Cecil module.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDefinition,object> Inputs = new();
    internal static bool Verified(ModuleDefinition module) => Inputs.TryGetValue(module,out _);
    internal static void RecordInput(ModuleDefinition module, byte[] original)
    {
        SpriteDrawCompatibility.RecordInput(module, original);
        string? id = StarDuo.Compatibility.LightingModules.Owner(module.Name);
        if (id is null || !StarDuo.Compatibility.LightingModules.Matches(id,module.Name,module.Mvid)) return;
        using var stream = new MemoryStream(original,false);
        if (StarDuo.Compatibility.LightingModules.MatchesImage(id,stream)) Inputs.GetValue(module,static _ => new object());
    }

    private static readonly Type? Metrics = typeof(Game).Assembly.GetType("Microsoft.Xna.Framework.HostedFrameMetrics");
    private static readonly Func<double,double>? ReadWork = Bind<Func<double,double>>("ReadRadianceWork");
    private static readonly Action<float,float,int,int,bool,string>? Publish = Bind<Action<float,float,int,int,bool,string>>("SetRadianceQuality");
    private static readonly Func<double,bool>? AllowCut = Bind<Func<double,bool>>("AllowRadianceCut");
    private static readonly Func<bool>? Trial = Bind<Func<bool>>("MissedDeadlineTrial");
    private static readonly Action? Begin = Bind<Action>("BeginRadianceProbe");
    private static readonly Func<double,double,int>? Judge = Bind<Func<double,double,int>>("JudgeRadianceProbe");
    private static readonly Func<bool>? Raise = Bind<Func<bool>>("AllowRadianceRaise");
    private static readonly Action<bool,bool>? Control = Bind<Action<bool,bool>>("SetRadianceControl");
    private static readonly Action<int,int,bool>? Target = Bind<Action<int,int,bool>>("SetRadianceTarget");
    private static readonly Action<float>? WorldBasis=Bind<Action<float>>("SetRadianceWorldBasis");
    private static readonly Action<int,int,int>? Effect = Bind<Action<int,int,int>>("SetEffectTarget");
    internal static void ObserveEffect(int kind,Microsoft.Xna.Framework.Graphics.RenderTarget2D? t)
        => Effect?.Invoke(kind,t?.ActualWidth??0,t?.ActualHeight??0);

    public static void BoundWorldChain(Microsoft.Xna.Framework.Graphics.RenderTarget2D target,int width,int height,float requestedScale,ref float scale)
    {
        float basis=1;
        if(ReferenceEquals(target,StardewValley.Game1.game1?.screen) && !StardewValley.Game1.game1.takingMapScreenshot &&
            width==target.Width && height==target.Height && width>0 && height>0)
        {
            basis=Math.Min((float)target.ActualWidth/width,(float)target.ActualHeight/height);
            // Keep the Mod's relative setting and its separate screenshot/zoom limit.
            scale=Math.Min(scale,requestedScale*basis);
        }
        WorldBasis?.Invoke(basis);
    }
    private static T? Bind<T>(string name) where T : Delegate => Metrics?.GetMethod(name)?.CreateDelegate<T>();

    internal static string Apply(ModuleDefinition module)
    {
        if (!OperatingSystem.IsIOS()) return "platform";
        if (module.Mvid != RadianceWeatherCompatibility.SupportedModule) return "unknown-mvid";
        if (ReadWork is null || Publish is null || Begin is null || Judge is null || Raise is null || Control is null || Target is null || Trial is null || AllowCut is null) return "host-metrics-unavailable";
        return RewriteController(module);
    }

    private static string RewriteController(ModuleDefinition module)
    {
        var pipeline = module.GetType("SDVRadiance.RenderPipeline");
        var steer = pipeline?.Methods.SingleOrDefault(m => m.Name == "AutoRenderScale");
        var judge = pipeline?.Methods.SingleOrDefault(m => m.Name == "JudgeLastStep");
        var choose = pipeline?.Methods.SingleOrDefault(m => m.Name == "ChooseRenderSize");
        if (steer is null || judge is null || choose is null) return "unexpected-method-layout";
        var ema = steer.Body.Instructions.SingleOrDefault(i => i.Operand is MethodReference { Name: "get_SmoothedFocusedFrameMs" });
        var getBudget = steer.Body.Instructions.SingleOrDefault(i => i.Operand is MethodReference { Name: "TargetFrameMs" });
        var overBudget = steer.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldc_R8 && Equals(i.Operand,1.15))?.Next;
        if (overBudget?.OpCode != OpCodes.Mul || overBudget.Next.OpCode.Code is not (Code.Ble_Un or Code.Ble_Un_S or Code.Bgt or Code.Bgt_S))
            return "unexpected-overrun-branch";
        var pending = pipeline!.Fields.Single(f => f.Name == "_autoProbePending");
        var probe = steer.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Stfld && i.Operand == pending && i.Previous.OpCode == OpCodes.Ldc_I4_1);
        var bounds = choose.Body.Instructions.SingleOrDefault(i => i.OpCode==OpCodes.Stfld && i.Operand is FieldReference {Name:"_scaledByZoom"});
        var relativeRequest=choose.Body.Instructions.SingleOrDefault(i=>i.Operand is MethodReference {Name:"AutoRenderScale"});
        if (WorldBasis is null || relativeRequest is null || bounds is null || ema is null || getBudget is null || probe is null || choose.Body.Instructions.Count(i => i.OpCode == OpCodes.Ret) != 1)
            return "unexpected-controller-layout";

        var under = steer.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Ldc_R8 && Equals(i.Operand,1.02))?.Next;
        var judgeCut = judge.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldc_R8 && Equals(i.Operand,.98));
        var soft = pipeline.Methods.SingleOrDefault(m => m.Name == "SoftEffectsLowered" && m.Parameters.Count == 1);
        if (under?.OpCode != OpCodes.Mul || under.Next.OpCode.Code is not (Code.Bgt_Un or Code.Bgt_Un_S) ||
            judgeCut?.Previous?.Operand is not FieldReference {Name:"_autoProbeBeforeMs"} ||
            judgeCut.Next.OpCode != OpCodes.Mul || judgeCut.Next.Next.OpCode.Code is not (Code.Ble_Un or Code.Ble_Un_S) ||
            soft is null || steer.Body.Variables.Take(2).Count(v => v.VariableType.MetadataType == MetadataType.Boolean) != 2)
            return "unexpected-quality-branches";

        MethodReference Hook(string name) => module.ImportReference(typeof(RadiancePerformanceCompatibility).GetMethod(name)!);
        steer.Body.SimplifyMacros();
        var budget = getBudget.Next.Operand as VariableDefinition;
        if (getBudget.Next.OpCode != OpCodes.Stloc || budget is null) return "unexpected-budget-layout";
        var il = steer.Body.GetILProcessor();
        // BudgetOverrideMs, manual quality, benchmark ownership and the original
        // controller's hold times remain authoritative in the pinned module.
        // These are the native controller's two resolved ownership flags. This point
        // is unreachable for a manual, unfocused or benchmark-owned controller.
        il.InsertBefore(ema,il.Create(OpCodes.Ldloc_0));
        il.InsertBefore(ema,il.Create(OpCodes.Ldloc_1));
        il.InsertBefore(ema,il.Create(OpCodes.Call,Hook(nameof(Controller))));
        ema.OpCode = OpCodes.Ldloc;
        ema.Operand = budget;
        il.InsertAfter(ema, il.Create(OpCodes.Call, Hook(nameof(Work))));
        var overBranch = overBudget.Next;
        bool branchOnOver = overBranch.OpCode == OpCodes.Bgt;
        il.InsertBefore(overBranch,il.Create(OpCodes.Call,Hook(nameof(OverBudget))));
        overBranch.OpCode = branchOnOver ? OpCodes.Brtrue : OpCodes.Brfalse;
        il.InsertBefore(under.Next,il.Create(OpCodes.Call,Hook(nameof(UnderBudget))));
        under.Next.Next.OpCode = OpCodes.Brfalse;
        il.InsertAfter(probe, il.Create(OpCodes.Call, Hook(nameof(BeginProbe))));
        steer.Body.OptimizeMacros();

        judge.Body.SimplifyMacros();
        il = judge.Body.GetILProcessor();
        // The Mod has already cleared pending here. Insufficient evidence retains
        // its step; a measured improvement follows its own success bookkeeping.
        var verdict = new VariableDefinition(module.TypeSystem.Int32);
        judge.Body.Variables.Add(verdict);
        var thresholdBranch = judgeCut.Next.Next;
        var inconclusive = il.Create(OpCodes.Ret);
        // Stack order from the original method: after, before.
        judgeCut.OpCode = OpCodes.Call; judgeCut.Operand = Hook(nameof(Evidence));
        judgeCut.Next.OpCode = OpCodes.Stloc; judgeCut.Next.Operand = verdict;
        foreach (var op in new[] { il.Create(OpCodes.Ldloc,verdict), il.Create(OpCodes.Ldc_I4_0),
            il.Create(OpCodes.Blt,inconclusive), il.Create(OpCodes.Ldloc,verdict) }) il.InsertBefore(thresholdBranch,op);
        thresholdBranch.OpCode = OpCodes.Brtrue;
        il.Append(inconclusive);
        judge.Body.OptimizeMacros();

        choose.Body.SimplifyMacros();
        il = choose.Body.GetILProcessor();
        var requestedScale=new VariableDefinition(module.TypeSystem.Single);
        choose.Body.Variables.Add(requestedScale);
        var keep=il.Create(OpCodes.Dup);
        il.InsertAfter(relativeRequest,keep);
        il.InsertAfter(keep,il.Create(OpCodes.Stloc,requestedScale));
        var sized=bounds.Next;
        foreach(var name in new[]{"target","width","height"})
            il.InsertBefore(sized,il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name==name)));
        il.InsertBefore(sized,il.Create(OpCodes.Ldloc,requestedScale));
        il.InsertBefore(sized,il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name=="renderScale")));
        il.InsertBefore(sized,il.Create(OpCodes.Call,Hook(nameof(BoundWorldChain))));
        var ret = choose.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
        ret.OpCode = OpCodes.Ldarg_0; // preserve branches targeting the original return
        Instruction cursor = ret;
        void Add(Instruction instruction) { il.InsertAfter(cursor,instruction); cursor=instruction; }
        Add(il.Create(OpCodes.Ldfld,pipeline.Fields.Single(f=>f.Name=="_autoScale")));
        foreach (var name in new[]{"renderScale","scaledWidth","scaledHeight"})
        {
            Add(il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name==name)));
            Add(il.Create(name=="renderScale" ? OpCodes.Ldind_R4 : OpCodes.Ldind_I4));
        }
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld,pipeline.Fields.Single(f=>f.Name=="_autoSoftEffectsLowered")));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld,pipeline.Fields.Single(f=>f.Name=="_autoWhy")));
        Add(il.Create(OpCodes.Call,Hook(nameof(Quality))));
        Add(il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name=="width")));
        Add(il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name=="height")));
        Add(il.Create(OpCodes.Ldarg_0)); Add(il.Create(OpCodes.Ldarg,choose.Parameters.Single(p=>p.Name=="config")));
        Add(il.Create(OpCodes.Call,soft)); Add(il.Create(OpCodes.Call,Hook(nameof(EffectiveTarget))));
        Add(il.Create(OpCodes.Ret));
        choose.Body.OptimizeMacros();
        // The controller is installed only for the verified iOS module.
        // Share immutable atlas copies with DynamicShader. Metering, render
        // targets, partial strips and other readbacks remain live.
        if (typeof(Game).Assembly.GetType("Microsoft.Xna.Framework.Graphics.HostedDynamicShader") is { } native)
            LightingMapReuse.BindSheetReads(module, native, radiance: true);
        return "applied";
    }

    public static double Work(double budget) => ReadWork!(budget);
    // A missed deadline at the full target can ask for an experiment; it does
    // not replace the measured cost saved as the before/after evidence.
    public static bool OverBudget(double work, double threshold) => (work > threshold || Trial!()) && AllowCut!(work);
    public static void BeginProbe() => Begin!();
    public static bool Comparable(double before,double after) => Judge!(before,after) == 1 && after <= before * .98;
    public static int Evidence(double after,double before) => Judge!(before,after);
    public static bool UnderBudget(double work, double threshold) => work <= threshold && Raise!();
    public static void Controller(bool scale,bool soft) => Control!(scale,soft);
    public static void EffectiveTarget(int width,int height,bool soft) => Target!(width,height,soft);
    public static void Quality(float controller, float actual, int width, int height, bool soft, string why)
        => Publish!(controller,actual,width,height,soft,why);

    // The inspected distance texture encodes "far" as four 0xff bytes per texel.
    // Let the runtime fill valid spans in bulk. Leave unusual ranges to the mod.
    public static bool TryFillFarWaterTexels(byte[]? pixels, int first, int count)
    {
        if (pixels is null || first < 0 || count < 0 || first > pixels.Length / 4 ||
            count > pixels.Length / 4 - first) return false;
        pixels.AsSpan(first * 4, count * 4).Fill(byte.MaxValue);
        return true;
    }

    private static string RewriteFarWaterFill(ModuleDefinition module)
    {
        var fill = module.GetType("SDVRadiance.RenderPipeline")?.Methods.SingleOrDefault(m =>
            m.Name == "FillFallDistanceFar" && m.IsStatic && m.HasBody && m.ReturnType.MetadataType == MetadataType.Void &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(new[] { "System.Byte[]", "System.Int32", "System.Int32" }));
        if (fill is null) return "unexpected-water-fill-method";
        var body = fill.Body;
        var stores = body.Instructions.Where(i => i.OpCode == OpCodes.Stelem_I1).ToArray();
        if (stores.Length != 4 || stores.Any(i => i.Previous.OpCode != OpCodes.Ldc_I4 || !Equals(i.Previous.Operand, 255)) ||
            body.Instructions.Any(i => i.Operand is MethodReference))
            return "unexpected-water-fill-body";

        var il = body.GetILProcessor();
        var original = body.Instructions[0];
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_2));
        var bulkFill = typeof(RadiancePerformanceCompatibility).GetMethod(nameof(TryFillFarWaterTexels))!;
        il.InsertBefore(original, il.Create(OpCodes.Call, module.ImportReference(bulkFill)));
        il.InsertBefore(original, il.Create(OpCodes.Brfalse, original));
        il.InsertBefore(original, il.Create(OpCodes.Ret));
        return "applied";
    }

    internal static bool Report(string id, string version, string? entry, ModuleDefinition module, bool dynamicApplied, bool weatherApplied)
    {
        if (id is not ("Nook.DynamicShader" or "phuicmt.SDVRadiance") ||
            !string.Equals(module.Name,Path.GetFileName(entry?.Replace('\\', '/')),StringComparison.OrdinalIgnoreCase)) return false;
        bool dynamic = id == "Nook.DynamicShader";
        string skipped = !OperatingSystem.IsIOS() ? "platform" : module.Mvid != (dynamic ? PhoneDynamicShader.SupportedModule : RadianceWeatherCompatibility.SupportedModule) ? "unknown-mvid" : "unexpected-layout-or-already-rewritten";
        if (OperatingSystem.IsIOS() && !Verified(module) && skipped != "unknown-mvid")
            skipped = "unverified-entry-bytes";
        string rendering = (dynamic ? dynamicApplied : weatherApplied) ? "applied" : skipped;
        string pacing = dynamic ? "not-applicable" : !Verified(module) ? skipped : Apply(module);
        string screen = !OperatingSystem.IsIOS() ? "platform" : !Verified(module) ? skipped : dynamic ? RadianceScreenSpaceCompatibility.RewriteDynamic(module) : RadianceScreenSpaceCompatibility.Rewrite(module);
        // Published once for the entry DLL, including an unsupported module. Never
        // send the package path or the player's game state to the performance log.
        string[] status = {version,module.Mvid.ToString(),rendering,pacing,screen};
        string? waterFill = null;
        if (!dynamic)
        {
            waterFill = OperatingSystem.IsIOS() && Verified(module) ? RewriteFarWaterFill(module) : skipped;
            status = status.Append(waterFill).ToArray();
        }
        string mineLighting = OperatingSystem.IsIOS() && Verified(module) ? MineLightingCompatibility.Rewrite(module, dynamic) : skipped;
        if (dynamic) status = status.Append("not-applicable").ToArray();
        AppDomain.CurrentDomain.SetData("StarDuo.Optimization."+id,status.Append(mineLighting).ToArray());
        return pacing == "applied" || screen == "applied" || waterFill == "applied" || mineLighting == "applied";
    }
}
