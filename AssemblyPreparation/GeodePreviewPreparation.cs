using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class GeodePreviewPreparation
{
    // Generate private, preview-only entry points. The original roll, ItemRegistry
    // and constructors used by gameplay and other Mods must stay byte-for-byte
    // independent of this optimization. Only copy these two audited Steam bodies.
    internal static void Prepare(ModuleDefinition module)
    {
        if (!PreparedEntry.SupportsOptimizedCore(module)) return;
        var utility = module.GetType("StardewValley.Utility");
        var obj = module.GetType("StardewValley.Object");
        var roll = utility?.Methods.FirstOrDefault(m => m.FullName ==
            "StardewValley.Item StardewValley.Utility::getTreasureFromGeode(StardewValley.Item)");
        var init = obj?.Methods.FirstOrDefault(m => m.FullName ==
            "System.Void StardewValley.Object::.ctor(System.String,System.Int32,System.Boolean,System.Int32,System.Int32)");
        const string factory = "StardewValley.Item StardewValley.ItemRegistry::Create(System.String,System.Int32,System.Int32,System.Boolean)";
        if (roll is not { HasBody:true, IsStatic:true } || init is not { HasBody:true, IsStatic:false }
            || init.Body.Instructions[1].Operand is not MethodReference { FullName: "System.Void StardewValley.Object::.ctor()" }
            || utility!.Methods.Any(m => m.Name == "__StarDuo_RollPreview")
            || obj!.Methods.Any(m => m.Name == "__StarDuo_RefreshPreview")) return;

        // This range is the stock fallback table only, after all special orders,
        // content queries and custom drops. Never redirect a query result.
        var sites = roll.Body.Instructions.Where(i => i.Offset is >= 0xa12 and < 0xcb6 &&
            i.OpCode == OpCodes.Call && i.Operand is MethodReference { FullName: factory }).ToArray();
        if (sites.Length != 18) return;
        var prediction = Copy(roll, "__StarDuo_RollPreview", out var words);
        var make = module.ImportReference(typeof(GeodePreviewBridge).GetMethod(nameof(GeodePreviewBridge.MakeIcon))!);
        var il = prediction.Body.GetILProcessor();
        foreach (var site in sites)
        {
            words[site].Operand = make;
            il.InsertAfter(words[site], il.Create(OpCodes.Castclass, roll.ReturnType));
        }
        prediction.Body.SimplifyMacros();
        prediction.Body.OptimizeMacros();

        // Re-run the real five-argument constructor on an exclusively held
        // icon of the SAME ID, after its parameterless field initialization.
        // This preserves the global random draw and the live object hooks.
        var refresh = Copy(init, "__StarDuo_RefreshPreview", out _);
        refresh.Body.Instructions.RemoveAt(0);
        refresh.Body.Instructions.RemoveAt(0);
        utility.Methods.Add(prediction);
        obj.Methods.Add(refresh);
    }

    private static MethodDefinition Copy(MethodDefinition source, string name, out Dictionary<Instruction,Instruction> words)
    {
        var method = new MethodDefinition(name, MethodAttributes.Private | MethodAttributes.HideBySig |
            (source.Attributes & MethodAttributes.Static), source.ReturnType);
        // The delegates supply every argument. Copying HasDefault without a
        // Constant row makes Mono abort in GetParameterInfo during iOS startup.
        foreach (var parameter in source.Parameters)
            method.Parameters.Add(new ParameterDefinition(parameter.Name, ParameterAttributes.None, parameter.ParameterType));
        var body = method.Body;
        body.InitLocals = source.Body.InitLocals;
        body.MaxStackSize = source.Body.MaxStackSize;
        foreach (var variable in source.Body.Variables) body.Variables.Add(new VariableDefinition(variable.VariableType));
        var map = words = new Dictionary<Instruction,Instruction>();
        foreach (var word in source.Body.Instructions)
        {
            var copy = Instruction.Create(OpCodes.Nop);
            copy.OpCode = word.OpCode;
            map.Add(word, copy);
            body.Instructions.Add(copy);
        }
        foreach (var word in source.Body.Instructions)
            map[word].Operand = word.Operand switch
            {
                Instruction target => map[target],
                Instruction[] cases => cases.Select(t => map[t]).ToArray(),
                VariableDefinition v => body.Variables[v.Index],
                ParameterDefinition p => method.Parameters[p.Index],
                _ => word.Operand
            };
        Instruction? Point(Instruction? original) => original == null ? null : map[original];
        foreach (var e in source.Body.ExceptionHandlers)
            body.ExceptionHandlers.Add(new ExceptionHandler(e.HandlerType) {
                CatchType = e.CatchType, FilterStart = Point(e.FilterStart),
                TryStart = Point(e.TryStart), TryEnd = Point(e.TryEnd),
                HandlerStart = Point(e.HandlerStart), HandlerEnd = Point(e.HandlerEnd)
            });
        return method;
    }
}
