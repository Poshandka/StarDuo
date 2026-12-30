using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class SingleChunkPreparation
{
    // In the MVID-pinned core NetArray[i] is elements[i].Get(), Count
    // is elements.Count and Fields returns the same readonly list. Keep the
    // private field private. Only the field accessor has an open type: doing
    // List<T> dispatch inside a shared generic on each catch-up step still
    // enters the Mono generic resolver for both Count and get_Item.
    private static MethodDefinition PrepareReader(TypeDefinition debris, GenericInstanceType chunks,
        FieldReference array)
    {
        var module = debris.Module;
        var chunk = chunks.GenericArguments[0];
        var list = chunks.ElementType.Resolve();
        var buffer = (GenericInstanceType)array.FieldType;
        var definition = buffer.ElementType.Resolve();
        var getFields = definition.Methods.Single(m => m.Name == "get_Fields");
        var openField = buffer.GenericArguments[1];
        var openSlots = getFields.ReturnType.GetElementType().MakeGenericInstanceType(openField);
        var accessor = new MethodDefinition("__StarDuo_LiveSlots",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, openSlots);
        list.Methods.Add(accessor);
        var il = accessor.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, array);
        il.Emit(OpCodes.Callvirt, new MethodReference(getFields.Name, getFields.ReturnType, buffer) { HasThis = true });
        il.Emit(OpCodes.Ret);

        var reader = new MethodDefinition("__StarDuo_ReadSingleChunk",
            MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig, chunk);
        reader.Parameters.Add(new ParameterDefinition(chunks));
        debris.Methods.Add(reader);
        var field = openField.GetElementType().MakeGenericInstanceType(chunk);
        var slots = openSlots.GetElementType().MakeGenericInstanceType(field);
        var methods = definition.Methods.Single(m => m.Name == "get_Item").Body.Instructions
            .Select(i => i.Operand).OfType<MethodReference>().ToArray();
        var at = methods.Single(m => m.Name == "get_Item");
        var read = methods.Single(m => m.Name == "Get");
        var netField = read.DeclaringType.GetElementType().MakeGenericInstanceType(chunk, field);
        var live = new VariableDefinition(slots);
        reader.Body.Variables.Add(live);
        il = reader.Body.GetILProcessor();
        var miss = il.Create(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, new MethodReference(accessor.Name, openSlots, chunks) { HasThis = true });
        il.Emit(OpCodes.Stloc, live);
        il.Emit(OpCodes.Ldloc, live);
        il.Emit(OpCodes.Callvirt, new MethodReference("get_Count", module.TypeSystem.Int32, slots) { HasThis = true });
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Bne_Un_S, miss);
        il.Emit(OpCodes.Ldloc, live);
        il.Emit(OpCodes.Ldc_I4_0);
        var get = new MethodReference(at.Name, at.ReturnType, slots) { HasThis = true };
        get.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        il.Emit(OpCodes.Callvirt, get);
        il.Emit(OpCodes.Callvirt, new MethodReference(read.Name, read.ReturnType, netField) { HasThis = true });
        il.Emit(OpCodes.Ret);
        il.Append(miss);
        il.Emit(OpCodes.Ret);
        return reader;
    }

    // Read afresh at each original call, including after callbacks. Fall
    // through for sparse lists, cleared slots and invalid indices so the
    // game's null skipping and index exceptions are unchanged.
    private static void PrepareLookup(MethodDefinition reader, bool index)
    {
        var module = reader.Module;
        var update = reader.DeclaringType.Methods.Single(m => m.Name == "updateChunks");
        var draw = module.GetType("StardewValley.GameLocation").Methods.Single(m => m.Name == "drawDebris");
        var sites = (index ? new[] { update } : new[] { update, draw })
            .SelectMany(m => m.Body.Instructions).Where(i => i.OpCode == OpCodes.Callvirt &&
                i.Operand is MethodReference old && old.DeclaringType.FullName == reader.Parameters[0].ParameterType.FullName &&
                old.Name == (index ? "get_Item" : "get_Count")).ToArray();
        if (sites.Length == 0) return;
        var target = new MethodDefinition(index ? "__StarDuo_DropAt" : "__StarDuo_DropCount",
            MethodAttributes.Static | MethodAttributes.Assembly | MethodAttributes.HideBySig,
            index ? reader.ReturnType : module.TypeSystem.Int32);
        target.Parameters.Add(new ParameterDefinition(reader.Parameters[0].ParameterType));
        if (index) target.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        reader.DeclaringType.Methods.Add(target);
        var code = target.Body.GetILProcessor();
        var stock = code.Create(OpCodes.Ldarg_0);
        if (index)
        {
            code.Emit(OpCodes.Ldarg_1);
            code.Emit(OpCodes.Brtrue_S, stock);
        }
        code.Emit(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity)
            .GetProperty(nameof(DebrisCapacity.SingleCountEnabled))!.GetMethod!));
        code.Emit(OpCodes.Brfalse_S, stock);
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Call, reader);
        if (index)
        {
            var found = code.Create(OpCodes.Ret);
            code.Emit(OpCodes.Dup);
            code.Emit(OpCodes.Brtrue_S, found);
            code.Emit(OpCodes.Pop);
            code.Emit(OpCodes.Br_S, stock);
            code.Append(found);
        }
        else
        {
            code.Emit(OpCodes.Brfalse_S, stock);
            code.Emit(OpCodes.Ldc_I4_1);
            code.Emit(OpCodes.Ret);
        }
        code.Append(stock);
        if (index) code.Emit(OpCodes.Ldarg_1);
        code.Emit(OpCodes.Callvirt, (MethodReference)sites[0].Operand);
        code.Emit(OpCodes.Ret);
        foreach (var site in sites)
        {
            site.OpCode = OpCodes.Call;
            site.Operand = target;
        }
    }

    internal static void Insert(MethodDefinition position)
    {
        var module = position.Module;
        if (!PreparedEntry.SupportsOptimizedCore(module) || position.ReturnType.FullName != "Microsoft.Xna.Framework.Vector2") return;
        var list = module.GetType("Netcode.NetObjectShrinkList`1");
        if (list == null || list.Methods.Any(m => m.Name == "__StarDuo_LiveSlots")) return;
        var source = list.Methods.Single(m => m.Name == "get_Item").Body.Instructions;
        var array = source.Select(i => i.Operand).OfType<FieldReference>().First(f => f.Name == "array");
        var chunks = list.MakeGenericInstanceType(module.GetType("StardewValley.Chunk"));
        var reader = PrepareReader(position.DeclaringType, chunks, array);
        PrepareLookup(reader, index: false);
        PrepareLookup(reader, index: true);
        var body = position.Body;
        var il = body.GetILProcessor();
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
