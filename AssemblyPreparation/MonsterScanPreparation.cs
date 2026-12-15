using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

internal static class MonsterScanPreparation
{
    // The game also checks monsters in locations the player isn't visiting.
    // The stock NetArray iterator wraps List<TField>.Enumerator and yields
    // field.Get(). Keep the live enumerator (including its mutation checks),
    // but avoid allocating a state machine for every 15-slot breath scan.
    internal static void Prepare(ModuleDefinition module)
    {
        if (module.Mvid != new Guid("e2d77e0c-417e-41ec-b5ab-ab6e915ce317")) return;
        var dino = module.GetType("StardewValley.Monsters.DinoMonster");
        var dispatch = dino?.Methods.SingleOrDefault(m => m.Name == "ShouldMonsterBeRemoved" && !m.HasParameters);
        var site = dispatch?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodDefinition m && m.Name.StartsWith("__StarDuo_Original_", StringComparison.Ordinal));
        if (site?.Operand is not MethodDefinition original || original.DeclaringType != dino) return;
        var body = original.Body.Instructions;
        if (body.Count != 27 || body[1].Operand is not FieldReference { Name: "projectiles" } shots ||
            body[2].Operand is not MethodReference { Name: "GetEnumerator", DeclaringType: GenericInstanceType array } ||
            array.ElementType.FullName != "Netcode.NetArray`2" ||
            body[7].Operand is not FieldReference { Name: "active" } active ||
            body[8].Operand is not MethodReference { Name: "get_Value" } readBool ||
            body[20].Operand is not MethodReference { Name: "Dispose" } dispose ||
            body[23].OpCode != OpCodes.Call || body[23].Operand is not MethodReference
                { Name: "ShouldMonsterBeRemoved", DeclaringType.FullName: "StardewValley.Monsters.Monster" } checkBase)
            return;

        var definition = array.ElementType.Resolve();
        var fields = definition.Methods.Single(m => m.Name == "get_Fields");
        var iterator = definition.NestedTypes.Single(t => t.Name == "<GetEnumerator>d__33")
            .Methods.Single(m => m.Name == "MoveNext");
        var calls = iterator.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        var getIterator = calls.Single(m => m.Name == "GetEnumerator");
        var getCurrent = calls.Single(m => m.Name == "get_Current");
        var getValue = calls.Single(m => m.Name == "Get");
        var next = calls.Single(m => m.Name == "MoveNext");
        var item = array.GenericArguments[0];
        var field = array.GenericArguments[1];
        var list = getIterator.DeclaringType.GetElementType().MakeGenericInstanceType(field);
        var cursor = getCurrent.DeclaringType.GetElementType().MakeGenericInstanceType(field);
        var netField = getValue.DeclaringType.GetElementType().MakeGenericInstanceType(item, field);
        static MethodReference Bind(MethodReference open, TypeReference owner) =>
            new(open.Name, open.ReturnType, owner) { HasThis = true };

        // Only the empty detour slot takes this route. Harmony still sees the
        // original method body and the base check still goes through dispatch.
        var fast = new MethodDefinition("__StarDuo_CheckBreath", MethodAttributes.Private | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        dino.Methods.Add(fast);
        fast.Body.InitLocals = true;
        var it = new VariableDefinition(cursor);
        fast.Body.Variables.Add(it);
        var il = fast.Body.GetILProcessor();
        var step = il.Create(OpCodes.Ldloca, it);
        var read = il.Create(OpCodes.Ldloca, it);
        var keep = il.Create(OpCodes.Ldc_I4_0);
        var finish = il.Create(OpCodes.Ldarg_0);
        var cleanup = il.Create(OpCodes.Ldloca, it);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, shots);
        il.Emit(OpCodes.Callvirt, Bind(fields, array));
        il.Emit(OpCodes.Callvirt, Bind(getIterator, list));
        il.Emit(OpCodes.Stloc, it);
        var start = il.Create(OpCodes.Br, step);
        il.Append(start);
        il.Append(read);
        il.Emit(OpCodes.Call, Bind(getCurrent, cursor));
        il.Emit(OpCodes.Callvirt, Bind(getValue, netField));
        il.Emit(OpCodes.Ldfld, active);
        il.Emit(OpCodes.Callvirt, readBool);
        il.Emit(OpCodes.Brfalse, step);
        il.Emit(OpCodes.Leave, keep);
        il.Append(step);
        il.Emit(OpCodes.Call, Bind(next, cursor));
        il.Emit(OpCodes.Brtrue, read);
        il.Emit(OpCodes.Leave, finish);
        il.Append(cleanup);
        il.Emit(OpCodes.Constrained, cursor);
        il.Emit(OpCodes.Callvirt, dispose);
        il.Emit(OpCodes.Endfinally);
        il.Append(finish);
        il.Emit(OpCodes.Call, checkBase);
        il.Emit(OpCodes.Ret);
        il.Append(keep);
        il.Emit(OpCodes.Ret);
        fast.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = start, TryEnd = cleanup, HandlerStart = cleanup, HandlerEnd = finish
        });
        fast.Body.OptimizeMacros();
        site.Operand = fast;
    }
}
