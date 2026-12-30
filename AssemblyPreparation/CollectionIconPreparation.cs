using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class CollectionIconPreparation
{
    // Only the object icon loop. Keep the original item enumeration, component
    // type, constructor, navigation IDs, progress, and all other icons intact.
    internal static bool Prepare(ModuleDefinition module)
    {
        if (!PreparedEntry.SupportsOptimizedCore(module) ||
            module.GetType("StardewValley.Menus.CollectionsPage") is not { } page) return false;
        var ctor = page.Methods.SingleOrDefault(m => m.IsConstructor && !m.IsStatic && m.HasBody &&
            m.Parameters.Count == 4 && m.Parameters.All(p => p.ParameterType.MetadataType == MetadataType.Int32));
        var draw = page.Methods.SingleOrDefault(m => m.Name == "draw" && m.HasBody && !m.IsStatic &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.SpriteBatch");
        if (ctor == null || draw == null) return false;
        const string parsed = "StardewValley.ItemTypeDefinitions.ParsedItemData";
        var ops = ctor.Body.Instructions;
        var sites = ops.Where(i => i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference
            { Name: "GetTexture", DeclaringType.FullName: parsed, Parameters.Count: 0 }).ToArray();
        if (sites.Length != 1) return false;
        var start = sites[0].Previous;
        int index = ops.IndexOf(start);
        if (index < 0 || index + 12 >= ops.Count || start.OpCode != OpCodes.Ldloc_S ||
            start.Operand is not VariableDefinition item || item.VariableType.FullName != parsed ||
            ops[index + 2].Operand != item || ops[index + 3].OpCode != OpCodes.Ldc_I4_0 ||
            ops[index + 4].OpCode != OpCodes.Ldloca_S || ops[index + 5].OpCode != OpCodes.Initobj ||
            ops[index + 6].Operand != ops[index + 4].Operand ||
            ops[index + 7].OpCode != OpCodes.Callvirt || ops[index + 7].Operand is not MethodReference
                { Name: "GetSourceRect", DeclaringType.FullName: parsed, ReturnType.FullName: "Microsoft.Xna.Framework.Rectangle" } source ||
            ops[index + 8].OpCode != OpCodes.Ldc_R4 || ops[index + 9].OpCode != OpCodes.Ldloc_S ||
            ops[index + 10].OpCode != OpCodes.Newobj || ops[index + 10].Operand is not MethodReference
                { DeclaringType.FullName: "StardewValley.Menus.ClickableTextureComponent", Parameters.Count: 8 } ||
            ops[index + 11].OpCode != OpCodes.Dup) return false;

        MethodReference Hook(string name) => module.ImportReference(typeof(CollectionIcons).GetMethod(name)!);
        var scale = ops[index + 8];
        var created = ops[index + 11];
        var body = ctor.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var defer = new VariableDefinition(module.TypeSystem.Boolean);
        var empty = new VariableDefinition(source.ReturnType);
        body.Variables.Add(defer);
        body.Variables.Add(empty);
        void Emit(Instruction op) => il.InsertBefore(start, op);
        Emit(il.Create(OpCodes.Ldarg_0));
        Emit(il.Create(OpCodes.Ldloc, item));
        Emit(il.Create(OpCodes.Call, Hook(nameof(CollectionIcons.CanDefer))));
        Emit(il.Create(OpCodes.Dup));
        Emit(il.Create(OpCodes.Stloc, defer));
        Emit(il.Create(OpCodes.Brfalse, start));
        Emit(il.Create(OpCodes.Ldnull));
        Emit(il.Create(OpCodes.Ldloca, empty));
        Emit(il.Create(OpCodes.Initobj, source.ReturnType));
        Emit(il.Create(OpCodes.Ldloc, empty));
        Emit(il.Create(OpCodes.Br, scale));
        il.InsertBefore(created, il.Create(OpCodes.Ldloc, defer));
        il.InsertBefore(created, il.Create(OpCodes.Brfalse, created));
        il.InsertBefore(created, il.Create(OpCodes.Dup));
        il.InsertBefore(created, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(created, il.Create(OpCodes.Ldloc, item));
        il.InsertBefore(created, il.Create(OpCodes.Call, Hook(nameof(CollectionIcons.Remember))));
        body.OptimizeMacros();

        // Resolve before the page starts drawing, outside its SpriteBatch loop.
        var head = draw.Body.Instructions[0];
        var begin = draw.Body.GetILProcessor();
        begin.InsertBefore(head, begin.Create(OpCodes.Ldarg_0));
        begin.InsertBefore(head, begin.Create(OpCodes.Call, Hook(nameof(CollectionIcons.BeforeDraw))));
        return true;
    }
}
