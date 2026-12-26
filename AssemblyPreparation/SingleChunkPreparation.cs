using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class SingleChunkPreparation
{
    // In the MVID-pinned core NetArray[i] is elements[i].Get(), Count is
    // elements.Count and Fields returns the same readonly list. Read that
    // list once per expression, never across a callback or another step.
    private static void ReadOnlySlot(MethodDefinition target, FieldReference array, Instruction miss)
    {
        var buffer = (GenericInstanceType)array.FieldType;
        var definition = buffer.ElementType.Resolve();
        var fields = definition.Methods.Single(m => m.Name == "get_Fields");
        var field = buffer.GenericArguments[1];
        var list = fields.ReturnType.GetElementType().MakeGenericInstanceType(field);
        var access = definition.Methods.Single(m => m.Name == "get_Item").Body.Instructions
            .Select(i => i.Operand).OfType<MethodReference>().ToArray();
        var at = access.Single(m => m.Name == "get_Item");
        var read = access.Single(m => m.Name == "Get");
        var netField = read.DeclaringType.GetElementType().MakeGenericInstanceType(buffer.GenericArguments[0], field);
        var il = target.Body.GetILProcessor();
        var slots = new VariableDefinition(list);
        target.Body.Variables.Add(slots);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, array);
        il.Emit(OpCodes.Callvirt, new MethodReference(fields.Name, fields.ReturnType, buffer) { HasThis = true });
        il.Emit(OpCodes.Stloc, slots);
        il.Emit(OpCodes.Ldloc, slots);
        il.Emit(OpCodes.Callvirt, new MethodReference("get_Count", target.Module.TypeSystem.Int32, list) { HasThis = true });
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un, miss);
        il.Emit(OpCodes.Ldloc, slots);
        il.Emit(OpCodes.Ldc_I4_0);
        var get = new MethodReference(at.Name, at.ReturnType, list) { HasThis = true };
        get.Parameters.Add(new ParameterDefinition(target.Module.TypeSystem.Int32));
        il.Emit(OpCodes.Callvirt, get);
        il.Emit(OpCodes.Callvirt, new MethodReference(read.Name, read.ReturnType, netField) { HasThis = true });
    }

    // These loops ask for a fresh logical count before and after each draw.
    // Never hoist across a draw call: a Mod can remove or add chunks there.
    // A single physical slot has count 0 or 1 even when marked for removal.
    private static void PrepareCounts(ModuleDefinition module, TypeDefinition list, FieldReference array)
    {
        var target = new MethodDefinition("__StarDuo_DropCount",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, module.TypeSystem.Int32);
        list.Methods.Add(target);
        var code = target.Body.GetILProcessor();
        var stock = code.Create(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity)
            .GetProperty(nameof(DebrisCapacity.SingleCountEnabled))!.GetMethod!));
        code.Emit(OpCodes.Brfalse_S, stock);
        ReadOnlySlot(target, array, stock);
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

    // updateChunks indexes the live list again after Count, including
    // on catch-up steps. Only index zero of a populated single slot is
    // equivalent. Preserve stock null skipping and all invalid-index errors.
    private static void PrepareIndex(ModuleDefinition module, TypeDefinition list, FieldReference array)
    {
        var update = module.GetType("StardewValley.Debris").Methods.Single(m => m.Name == "updateChunks");
        var site = update.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name:"get_Item",
                DeclaringType.FullName:"Netcode.NetObjectShrinkList`1<StardewValley.Chunk>" });
        if (site?.Operand is not MethodReference old) return;
        var target = new MethodDefinition("__StarDuo_DropAt", MethodAttributes.Assembly | MethodAttributes.HideBySig,
            list.GenericParameters[0]);
        target.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        list.Methods.Add(target);
        var code = target.Body.GetILProcessor();
        var stock = code.Create(OpCodes.Ldarg_0);
        var found = code.Create(OpCodes.Ret);
        code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Brtrue, stock);
        code.Emit(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity)
            .GetProperty(nameof(DebrisCapacity.SingleCountEnabled))!.GetMethod!));
        code.Emit(OpCodes.Brfalse, stock);
        ReadOnlySlot(target, array, stock);
        code.Emit(OpCodes.Dup);
        code.Emit(OpCodes.Box, list.GenericParameters[0]);
        code.Emit(OpCodes.Brtrue, found);
        code.Emit(OpCodes.Pop);
        code.Append(stock);
        code.Emit(OpCodes.Ldarg_1);
        MethodReference Indexer(string name, TypeReference owner)
        {
            var method = new MethodReference(name, old.ReturnType, owner) { HasThis = true };
            method.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
            return method;
        }
        code.Emit(OpCodes.Call, Indexer(old.Name, array.DeclaringType));
        code.Append(found);
        target.Body.OptimizeMacros();
        site.Operand = Indexer(target.Name, old.DeclaringType);
    }

    internal static void Insert(MethodDefinition position)
    {
        var module = position.Module;
        if (!PreparedEntry.SupportsDrops(module) || position.ReturnType.FullName != "Microsoft.Xna.Framework.Vector2") return;
        var list = module.GetType("Netcode.NetObjectShrinkList`1");
        if (list == null || list.Methods.Any(m => m.Name == "__StarDuo_OnlyPhysicalSlot")) return;
        // NetObjectShrinkList.Count and this[0] both scan for non-null entries.
        var source = list.Methods.Single(m => m.Name == "get_Item").Body.Instructions;
        var array = source.Select(i => i.Operand).OfType<FieldReference>().First(f => f.Name == "array");
        var element = list.GenericParameters[0];
        var single = new MethodDefinition("__StarDuo_OnlyPhysicalSlot",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, element);
        list.Methods.Add(single);
        single.Body.InitLocals = true;
        single.Body.Variables.Add(new VariableDefinition(element));
        var il = single.Body.GetILProcessor();
        var miss = il.Create(OpCodes.Ldloc_0);
        ReadOnlySlot(single, array, miss);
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

        PrepareCounts(module, list, array);
        PrepareIndex(module, list, array);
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
