using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

// A source pair uses a direct call. The standalone loader independently
// tests an optional interface and never references a private xTile method.
// The two explicit Int32 zero transforms are visible and mutable on first
// access. No interning, no cache lifetime, no changes to other map formats.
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

        var pending = new FieldDefinition("__StarDuo_ZeroTransforms", FieldAttributes.Assembly,
            module.TypeSystem.Boolean);
        bag.Fields.Add(pending);
        var dictionary = (GenericInstanceType)bag.BaseType;
        var setter = new MethodReference("set_Item", module.TypeSystem.Void, dictionary) { HasThis = true };
        foreach (var type in dictionary.ElementType.GenericParameters)
            setter.Parameters.Add(new ParameterDefinition(type));
        var wrap = module.GetType("xTile.ObjectModel.PropertyValue").Methods.Single(m =>
            m.Name == "op_Implicit" && m.Parameters[0].ParameterType.MetadataType == MetadataType.Int32);

        // The private bag is unique and has not escaped yet. Lock only on the
        // first public read, never during a draw or a subsequent getter call.
        var materialize = new MethodDefinition("__StarDuo_ExpandTmxIdentity",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, module.TypeSystem.Void)
            { ImplAttributes = MethodImplAttributes.Synchronized };
        bag.Methods.Add(materialize);
        var il = materialize.Body.GetILProcessor();
        var done = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, pending);
        il.Emit(OpCodes.Brfalse_S, done);
        foreach (string key in new[] { "@Rotation", "@Flip" })
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, key);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, wrap);
            il.Emit(OpCodes.Callvirt, setter);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Volatile);
        il.Emit(OpCodes.Stfld, pending);
        il.Append(done);

        // The existing internal plain-draw guard can still accept an empty
        // bag. All public access, including keys, enumeration and Remove/Clear,
        // first sees the same two entries and the same object on every read.
        il = getter.Body.GetILProcessor();
        var ret = body[2];
        il.InsertBefore(ret, il.Create(OpCodes.Dup));
        il.InsertBefore(ret, il.Create(OpCodes.Volatile));
        il.InsertBefore(ret, il.Create(OpCodes.Ldfld, pending));
        il.InsertBefore(ret, il.Create(OpCodes.Brfalse_S, ret));
        il.InsertBefore(ret, il.Create(OpCodes.Dup));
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
        il.Emit(OpCodes.Ldfld, field);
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
