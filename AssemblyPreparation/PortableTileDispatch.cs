using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

// Only used by the offline packers, after verifying the owner's Steam files.
// Inline the unpatched tile path from that installation, never from a bundled map
// library. Harmony still sees the same original and the very same detour slot.
internal static class PortableTileDispatch
{
    internal static bool TryFold(ModuleDefinition module)
    {
        var device = module.GetType("xTile.Display.XnaDisplayDevice");
        var draw = device.Methods.Single(m => m.Name == "DrawTile");
        var dispatch = device.Methods.Single(m => m.Name == "__StarDuo_DrawTileContent");
        var entry = draw.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodDefinition m && m.DeclaringType == device && m.Name.StartsWith("__StarDuo_Original_", StringComparison.Ordinal));
        if (entry?.Operand is not MethodDefinition original || original.Body.HasExceptionHandlers ||
            draw.Body.HasVariables || draw.Body.HasExceptionHandlers || dispatch.Body.HasVariables ||
            dispatch.Body.HasExceptionHandlers || original.Body.Variables.Count != 2 ||
            original.Body.Variables[1].VariableType.FullName != dispatch.Parameters[3].ParameterType.FullName)
            return false;

        // The call sites must be terminal and pass this and the unchanged
        // arguments. Only the final texture comes from a local in DrawTile.
        static bool Tail(Instruction call, bool texture)
        {
            if (call.Next?.OpCode != OpCodes.Ret) return false;
            if (texture && call.Previous?.OpCode != OpCodes.Ldloc_1) return false;
            var p = texture ? call.Previous.Previous : call.Previous;
            for (int i = 2; i >= 0; --i, p = p.Previous)
                if (!(p.OpCode == OpCodes.Ldarg && p.Operand is ParameterDefinition a && a.Index == i) &&
                    p.OpCode.Code != (Code)((int)Code.Ldarg_1 + i)) return false;
            return p.OpCode == OpCodes.Ldarg_0;
        }
        var ops = original.Body.Instructions;
        var forward = ops.SingleOrDefault(i => i.OpCode == OpCodes.Call && i.Operand == dispatch);
        if (forward == null || !Tail(forward,true) || !Tail(entry,false) ||
            forward.Next != ops.Last() || draw.Body.Instructions.Any(i => i.Operand == entry)) return false;

        // Four mutable struct reads per tile. Accept only trivial field getters
        // with accessible fields. Keep the exact values even for live map edits.
        var reads = new Dictionary<Instruction,Instruction[]>();
        foreach (var i in ops)
        {
            if (i.OpCode != OpCodes.Call || i.Operand is not MethodReference { DeclaringType.FullName: "xTile.Dimensions.Rectangle" } getter
                || getter.Name is not ("get_X" or "get_Y" or "get_Width" or "get_Height")) continue;
            var g = getter.Resolve();
            if (g.Module != module || !g.HasBody || g.Body.HasExceptionHandlers || g.IsVirtual || g.Body.Instructions.Count != 4) return false;
            var body = g.Body.Instructions;
            if (body[0].OpCode != OpCodes.Ldarg_0 || body[1].OpCode != OpCodes.Ldflda ||
                body[2].OpCode != OpCodes.Ldfld || body[3].OpCode != OpCodes.Ret ||
                body[1].Operand is not FieldDefinition { IsPublic:true } ||
                body[2].Operand is not FieldDefinition { IsPublic:true }) return false;
            reads.Add(i, [body[1],body[2]]);
        }
        if (reads.Count != 4) return false;
        int cutoff = ops.IndexOf(forward)-5;
        var prefix = ops.Take(cutoff).ToArray();
        var included = prefix.Concat(dispatch.Body.Instructions).ToArray();
        if (included.Any(i => i.Operand is Instruction[] || (i.Operand is Instruction target &&
              target != forward.Next && !included.Contains(target)))) return false;

        var locals = original.Body.Variables.Select(v => new VariableDefinition(v.VariableType)).ToArray();
        var replacements = included.ToDictionary(i => i, i => Instruction.Create(OpCodes.Nop));
        replacements[forward.Next] = entry.Next;
        var il = draw.Body.GetILProcessor();
        var first = entry.Previous.Previous.Previous.Previous;
        foreach (var variable in locals) draw.Body.Variables.Add(variable);
        draw.Body.InitLocals = original.Body.InitLocals;
        foreach (var i in included)
        {
            var copy = replacements[i];
            if (reads.TryGetValue(i, out var loads))
            {
                copy.OpCode = loads[0].OpCode;
                copy.Operand = loads[0].Operand;
                il.InsertBefore(first,copy);
                il.InsertBefore(first,Instruction.Create(loads[1].OpCode,(FieldReference)loads[1].Operand));
                continue;
            }
            copy.OpCode = i.OpCode;
            copy.Operand = i.Operand switch
            {
                Instruction target => replacements[target],
                VariableDefinition v => locals[v.Index],
                ParameterDefinition { Index: 3 } => null,
                ParameterDefinition p => draw.Parameters[p.Index],
                _ => i.Operand
            };
            if (i.Operand is ParameterDefinition { Index: 3 }) copy.OpCode = OpCodes.Ldloc_1;
            il.InsertBefore(first,copy);
        }
        for (var p = first; p != entry.Next; )
        {
            var next = p.Next;
            il.Remove(p);
            if (p == entry) break;
            p = next;
        }
        // New branch distances can exceed the short form in the source method.
        draw.Body.SimplifyMacros();
        draw.Body.OptimizeMacros();
        return true;
    }
}
