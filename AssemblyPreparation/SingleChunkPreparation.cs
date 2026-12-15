using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;

internal static class SingleChunkPreparation
{
    // These loops ask for a fresh logical count before and after each draw.
    // Never hoist across a draw call: a Mod can remove or add chunks there.
    // A single physical slot has count 0 or 1 even when marked for removal.
    private static void PrepareCounts(ModuleDefinition module, TypeDefinition list, FieldReference array,
        MethodReference count, MethodReference get)
    {
        var target = new MethodDefinition("__StarDuo_DropCount",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, module.TypeSystem.Int32);
        list.Methods.Add(target);
        var code = target.Body.GetILProcessor();
        var stock = code.Create(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity)
            .GetProperty(nameof(DebrisCapacity.SingleCountEnabled))!.GetMethod!));
        code.Emit(OpCodes.Brfalse_S, stock);
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Ldfld, array);
        code.Emit(OpCodes.Callvirt, count);
        code.Emit(OpCodes.Ldc_I4_1);
        code.Emit(OpCodes.Bne_Un_S, stock);
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Ldfld, array);
        code.Emit(OpCodes.Ldc_I4_0);
        code.Emit(OpCodes.Callvirt, get);
        code.Emit(OpCodes.Box, list.GenericParameters[0]);
        code.Emit(OpCodes.Ldnull);
        code.Emit(OpCodes.Cgt_Un);
        code.Emit(OpCodes.Ret);
        code.Append(stock);
        code.Emit(OpCodes.Call, new MethodReference("get_Count", module.TypeSystem.Int32, array.DeclaringType) { HasThis = true });
        code.Emit(OpCodes.Ret);

        foreach (var caller in new[] { module.GetType("StardewValley.GameLocation").Methods.Single(m => m.Name == "drawDebris"),
            module.GetType("StardewValley.Debris").Methods.Single(m => m.Name == "updateChunks") })
            foreach (var call in caller.Body.Instructions)
                if (call.OpCode == OpCodes.Callvirt && call.Operand is MethodReference { Name:"get_Count",
                    DeclaringType.FullName:"Netcode.NetObjectShrinkList`1<StardewValley.Chunk>" } old)
                    call.Operand = new MethodReference(target.Name, old.ReturnType, old.DeclaringType) { HasThis = true };
    }

    internal static void Insert(MethodDefinition position)
    {
        var module = position.Module;
        if (!PreparedEntry.SupportsDrops(module) || position.ReturnType.FullName != "Microsoft.Xna.Framework.Vector2") return;
        var list = module.GetType("Netcode.NetObjectShrinkList`1");
        if (list == null || list.Methods.Any(m => m.Name == "__StarDuo_OnlyPhysicalSlot")) return;
        // NetObjectShrinkList.Count and this[0] both scan for non-null entries.
        // Use the actual backing NetArray's accessors only for a one-slot list.
        var source = list.Methods.Single(m => m.Name == "get_Item").Body.Instructions;
        var array = source.Select(i => i.Operand).OfType<FieldReference>().First(f => f.Name == "array");
        var count = source.Select(i => i.Operand).OfType<MethodReference>().Single(m => m.Name == "get_Count");
        var get = source.Select(i => i.Operand).OfType<MethodReference>().Single(m => m.Name == "get_Item");
        var element = list.GenericParameters[0];
        var single = new MethodDefinition("__StarDuo_OnlyPhysicalSlot",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, element);
        list.Methods.Add(single);
        single.Body.InitLocals = true;
        single.Body.Variables.Add(new VariableDefinition(element));
        var il = single.Body.GetILProcessor();
        var miss = il.Create(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, array);
        il.Emit(OpCodes.Callvirt, count);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un_S, miss);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, array);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, get);
        il.Emit(OpCodes.Ret);
        il.Append(miss);
        il.Emit(OpCodes.Ret);

        // Bind one non-generic static entry for AOT hosts. Its body performs
        // the same closed generic call as the stock list. No chunk is cached.
        var chunk = module.GetType("StardewValley.Chunk");
        var chunks = new GenericInstanceType(list);
        chunks.GenericArguments.Add(chunk);
        var reader = new MethodDefinition("__StarDuo_ReadSingleChunk",
            MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig, chunk);
        reader.Parameters.Add(new ParameterDefinition(chunks));
        position.DeclaringType.Methods.Add(reader);
        il = reader.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, new MethodReference(single.Name, element, chunks) { HasThis = true });
        il.Emit(OpCodes.Ret);

        PrepareCounts(module, list, array, count, get);
        var body = position.Body;
        il = body.GetILProcessor();
        var first = body.Instructions[0];
        var value = new VariableDefinition(position.ReturnType);
        body.Variables.Add(value);
        void Add(Instruction i) => il.InsertBefore(first, i);
        Add(il.Create(OpCodes.Ldarg_0));
        foreach (string axis in new[] { "X", "Y" })
        {
            Add(il.Create(OpCodes.Ldloca, value));
            Add(il.Create(OpCodes.Ldflda, new FieldReference(axis, module.TypeSystem.Single, position.ReturnType)));
        }
        Add(il.Create(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity).GetMethod(nameof(DebrisCapacity.TryCentre))!)));
        Add(il.Create(OpCodes.Brfalse, first));
        Add(il.Create(OpCodes.Ldloc, value));
        Add(il.Create(OpCodes.Ret));
    }
}
