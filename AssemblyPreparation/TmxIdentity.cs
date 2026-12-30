using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

// A source pair uses a direct call. The standalone loader independently
// tests an optional interface and never references a private xTile method.
// The two explicit Int32 zero transforms are visible and mutable on first
// access. Each public dictionary and each PropertyValue stays private to its tile.
internal static class TmxIdentity
{
    const string Component = "xTile.ObjectModel.Component";
    const string Mark = "__StarDuo_PrepareTmxIdentity";

    internal static bool Prepare(ModuleDefinition module, string source)
    {
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))) !=
            "0EC7D5C21A085AB0E32E2F3A60EA993201104BFBF75BB389519E283BB728913D")
            return false;
        AddSupport(module, false);
        return true;
    }

    // Adapter 4, Steam Windows 1.6.15. Only the already verified, prepared
    // xTile is eligible. Never edit it or its original in place. The exact
    // image already contains ordinary render hooks and portable dispatch.
    internal static byte[]? DeviceImage(byte[] input)
    {
        if (Convert.ToHexString(SHA256.HashData(input)) !=
            "000E7ABC384125A3D8BB002D71614FBA243AAB03C9D843D82B80666028BAF68B")
            return null;
        using var stream = new MemoryStream(input, writable: false);
        using var image = ModuleDefinition.ReadModule(stream);
        AddSupport(image, true);
        using var output = new MemoryStream();
        image.Write(output);
        return output.ToArray();
    }

    static void AddSupport(ModuleDefinition module, bool device)
    {
        var component = module.GetType(Component);
        var field = component.Fields.Single(f => f.IsPrivate && f.Name == "m_propertyCollection");
        var bag = field.FieldType.Resolve();
        var getter = component.Methods.Single(m => m.Name == "get_Properties");
        var body = getter.Body.Instructions;
        if (body.Count != 3 || body[1].Operand != field || body[2].OpCode != OpCodes.Ret)
            throw new InvalidDataException("Unexpected property accessor");

        // Both pinned images access the private bag only here, in the two
        // constructors and in the internal draw guard. An untouched tile
        // needs no Dictionary. Null never escapes through the public API.
        var init = bag.Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        var draw = component.Methods.Single(m => m.Name == "__StarDuo_PlainProperties");
        var stores = component.Methods.Where(m => m.IsConstructor && !m.IsStatic)
            .SelectMany(m => m.Body.Instructions).Where(i => i.OpCode == OpCodes.Stfld && i.Operand == field).ToList();
        if (stores.Count != 2 || stores.Any(i => i.Previous.OpCode != OpCodes.Newobj || i.Previous.Operand != init)
            || component.Methods.Any(m => m.HasBody && !m.IsConstructor && m != draw && m != getter
                && m.Body.Instructions.Any(i => i.Operand == field)))
            throw new InvalidDataException("Unexpected xTile collection storage");
        foreach (var store in stores)
        {
            store.Previous.OpCode = OpCodes.Ldnull;
            store.Previous.Operand = null;
        }

        var guard = draw.Body.GetILProcessor();
        var original = draw.Body.Instructions[0];
        guard.InsertBefore(original, guard.Create(OpCodes.Ldarg_0));
        guard.InsertBefore(original, guard.Create(OpCodes.Ldfld, field));
        guard.InsertBefore(original, guard.Create(OpCodes.Brtrue_S, original));
        guard.InsertBefore(original, guard.Create(OpCodes.Ldc_I4_1));
        guard.InsertBefore(original, guard.Create(OpCodes.Ret));

        var pending = new FieldDefinition("__StarDuo_ZeroTransforms", FieldAttributes.Private,
            module.TypeSystem.Boolean);
        component.Fields.Add(pending);

        // A published bag can change at any time, including after Clear. Only the
        // null state guarantees the absence of user edits and custom keys.
        var unopened = new MethodDefinition("__StarDuo_Unopened", MethodAttributes.Public | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        component.Methods.Add(unopened);
        var read = unopened.Body.GetILProcessor();
        read.Emit(OpCodes.Ldarg_0);
        read.Emit(OpCodes.Volatile);
        read.Emit(OpCodes.Ldfld, field);
        read.Emit(OpCodes.Ldnull);
        read.Emit(OpCodes.Ceq);
        read.Emit(OpCodes.Ret);

        // Only called by PatchMap on a fresh, unpublished target. Copy the
        // identity bit, never a PropertyCollection or a PropertyValue reference.
        var copy = new MethodDefinition("__StarDuo_CopyUnopened", MethodAttributes.Public | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        copy.Parameters.Add(new ParameterDefinition(component));
        component.Methods.Add(copy);
        var transfer = copy.Body.GetILProcessor();
        var fallback = transfer.Create(OpCodes.Ldc_I4_0);
        transfer.Emit(OpCodes.Ldarg_1);
        transfer.Emit(OpCodes.Brfalse_S, fallback);
        transfer.Emit(OpCodes.Ldarg_0);
        transfer.Emit(OpCodes.Ldarg_1);
        transfer.Emit(OpCodes.Beq_S, fallback);
        transfer.Emit(OpCodes.Ldarg_0);
        transfer.Emit(OpCodes.Call, unopened);
        transfer.Emit(OpCodes.Brfalse_S, fallback);
        transfer.Emit(OpCodes.Ldarg_1);
        transfer.Emit(OpCodes.Call, unopened);
        transfer.Emit(OpCodes.Brfalse_S, fallback);
        transfer.Emit(OpCodes.Ldarg_1);
        transfer.Emit(OpCodes.Ldfld, pending);
        transfer.Emit(OpCodes.Brtrue_S, fallback);
        transfer.Emit(OpCodes.Ldarg_1);
        transfer.Emit(OpCodes.Ldarg_0);
        transfer.Emit(OpCodes.Ldfld, pending);
        transfer.Emit(OpCodes.Stfld, pending);
        transfer.Emit(OpCodes.Ldc_I4_1);
        transfer.Emit(OpCodes.Ret);
        transfer.Append(fallback);
        transfer.Emit(OpCodes.Ret);

        var dictionary = (GenericInstanceType)bag.BaseType;
        var setter = new MethodReference("set_Item", module.TypeSystem.Void, dictionary) { HasThis = true };
        foreach (var type in dictionary.ElementType.GenericParameters)
            setter.Parameters.Add(new ParameterDefinition(type));
        var wrap = module.GetType("xTile.ObjectModel.PropertyValue").Methods.Single(m =>
            m.Name == "op_Implicit" && m.Parameters[0].ParameterType.MetadataType == MetadataType.Int32);

        // Construct the entire dictionary before publication. Concurrent first
        // readers all get the winner and never see a partial pair. A subsequent
        // Clear/Remove cannot recreate either property.
        var materialize = new MethodDefinition("__StarDuo_CreateProperties",
            MethodAttributes.Private | MethodAttributes.HideBySig, bag);
        component.Methods.Add(materialize);
        var value = new VariableDefinition(bag);
        materialize.Body.Variables.Add(value);
        var il = materialize.Body.GetILProcessor();
        var publish = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Newobj, init);
        il.Emit(OpCodes.Stloc, value);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, pending);
        il.Emit(OpCodes.Brfalse_S, publish);
        foreach (string key in new[] { "@Rotation", "@Flip" })
        {
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Ldstr, key);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, wrap);
            il.Emit(OpCodes.Callvirt, setter);
        }
        var exchange = new GenericInstanceMethod(module.ImportReference(
            typeof(System.Threading.Interlocked).GetMethods().Single(m => m.Name == "CompareExchange"
                && m.IsGenericMethodDefinition && m.GetParameters().Length == 3)));
        exchange.GenericArguments.Add(bag);
        il.Append(publish);
        il.Emit(OpCodes.Ldflda, field);
        il.Emit(OpCodes.Ldloc, value);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Call, exchange);
        var finish = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue_S, finish);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldloc, value);
        il.Append(finish);

        il = getter.Body.GetILProcessor();
        var ret = body[2];
        il.InsertBefore(body[1], il.Create(OpCodes.Volatile));
        il.InsertBefore(ret, il.Create(OpCodes.Dup));
        il.InsertBefore(ret, il.Create(OpCodes.Brtrue_S, ret));
        il.InsertBefore(ret, il.Create(OpCodes.Pop));
        il.InsertBefore(ret, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(ret, il.Create(OpCodes.Call, materialize));

        // Only called immediately after StaticTile.Clone in the pinned loader.
        var mark = new MethodDefinition(Mark, MethodAttributes.Public | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        if (device)
        {
            var contract = module.ImportReference(typeof(StarDuo.ModRuntime.IPlainTile));
            component.Interfaces.Add(new InterfaceImplementation(contract));
            mark.Name = nameof(StarDuo.ModRuntime.IPlainTile.PrepareZeroTransforms);
            mark.Attributes |= MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot;
        }
        component.Methods.Add(mark);
        il = mark.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stfld, pending);
        il.Emit(OpCodes.Ret);
    }

    internal static MethodReference? PairedMethod(ModuleDefinition loader, string? path)
    {
        if (path is null) return null;
        using var prepared = ModuleDefinition.ReadModule(path);
        if (prepared.GetType(Component)?.Methods.Any(m => m.Name == Mark && m.IsPublic &&
            m.HasThis && !m.HasParameters && m.ReturnType.MetadataType == MetadataType.Void) != true)
            return null;
        var owner = loader.GetTypeReferences().Single(t => t.FullName == Component);
        // The pinned TMX package references xTile 2.0.4. Steam supplies
        // its unsigned 1.0 fork. Keep the original reference for SMAPI.
        if (owner.Scope is not AssemblyNameReference scope ||
            scope.FullName != "xTile, Version=2.0.4.0, Culture=neutral, PublicKeyToken=null" ||
            prepared.Assembly.Name.FullName != "xTile, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null")
            return null;
        return new MethodReference(Mark, loader.TypeSystem.Void, owner) { HasThis = true };
    }
}
