using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class MapTileDrawing
{
    internal static void Prepare(ModuleDefinition module)
    {
        var device = module.GetType("xTile.Display.XnaDisplayDevice");
        var component = module.GetType("xTile.ObjectModel.Component");
        var plainTile = module.GetType("xTile.Tiles.StaticTile");
        if (plainTile.Properties.Any(p => p.Name == "Properties") || plainTile.BaseType.Resolve().Properties.Any(p => p.Name == "Properties"))
            throw new InvalidOperationException("Static tile properties no longer come from Component.");
        var properties = component.Fields.Single(f => f.Name == "m_propertyCollection");
        var count = new MethodReference("get_Count", module.TypeSystem.Int32, properties.FieldType.Resolve().BaseType) { HasThis = true };
        var plainProperties = new MethodDefinition("__StarDuo_PlainProperties", MethodAttributes.Assembly | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
        component.Methods.Add(plainProperties);
        var check = plainProperties.Body.GetILProcessor();
        var plainResult = check.Create(OpCodes.Ldc_I4_1);
        check.Emit(OpCodes.Ldarg_0);
        check.Emit(OpCodes.Ldfld, properties);
        check.Emit(OpCodes.Callvirt, count);
        check.Emit(OpCodes.Brfalse_S, plainResult);
        check.Emit(OpCodes.Ldarg_0);
        check.Emit(OpCodes.Ldfld, properties);
        check.Emit(OpCodes.Call, PrepareIdentityCheck(module, properties.FieldType.Resolve()));
        check.Emit(OpCodes.Ret);
        check.Append(plainResult);
        check.Emit(OpCodes.Ret);

        var stock = new FieldDefinition("__StarDuo_StockTileTransforms", FieldAttributes.Public, module.TypeSystem.Boolean);
        device.Fields.Add(stock);
        var draw = device.Methods.Single(m => m.Name == "DrawTile");
        var original = device.Methods.Single(m => m.Name == "DrawImpl");
        var call = draw.Body.Instructions.Single(i => i.Operand is MethodReference m && m.FullName == original.FullName);
        var dispatch = new MethodDefinition("__StarDuo_DrawTileContent", MethodAttributes.Private | MethodAttributes.HideBySig, module.TypeSystem.Void);
        foreach (var parameter in original.Parameters)
            dispatch.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes, parameter.ParameterType));
        device.Methods.Add(dispatch);
        call.OpCode = OpCodes.Call;
        call.Operand = dispatch;
        var il = dispatch.Body.GetILProcessor();
        var fallback = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, stock);
        il.Emit(OpCodes.Brfalse, fallback);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(object).GetMethod("GetType")!));
        il.Emit(OpCodes.Ldtoken, plainTile);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle")!));
        il.Emit(OpCodes.Bne_Un, fallback);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, plainProperties);
        il.Emit(OpCodes.Brfalse, fallback);

        var batch = device.Fields.Single(f => f.Name == "m_spriteBatchAlpha");
        var position = device.Fields.Single(f => f.Name == "m_tilePosition");
        var source = device.Fields.Single(f => f.Name == "m_sourceRectangle");
        var color = device.Fields.Single(f => f.Name == "m_modulationColour");
        var zoom = module.GetType("xTile.Layers.Layer").Fields.Single(f => f.Name == "zoom");
        var hosted = new TypeReference(batch.FieldType.Namespace, "HostedDynamicShader", module, batch.FieldType.Scope);
        var plain = new MethodReference("DrawPlainMapTile", module.TypeSystem.Void, hosted);
        foreach (var type in new[] { batch.FieldType, dispatch.Parameters[3].ParameterType, new ByReferenceType(position.FieldType),
                     source.FieldType, color.FieldType, zoom.FieldType, dispatch.Parameters[2].ParameterType })
            plain.Parameters.Add(new ParameterDefinition(type));
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, batch);
        il.Emit(OpCodes.Ldarg, dispatch.Parameters[3]);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldflda, position);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, source);
        il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, color);
        il.Emit(OpCodes.Ldsfld, zoom);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, plain);
        il.Emit(OpCodes.Ret);
        il.Append(fallback);
        foreach (var parameter in dispatch.Parameters) il.Emit(OpCodes.Ldarg, parameter);
        il.Emit(OpCodes.Callvirt, original);
        il.Emit(OpCodes.Ret);
    }

    // Expanded maps can explicitly write both identity transforms on almost
    // every tile. Only accept two boxed Int32 zeros on stock xTile objects.
    // Read both values live. Do not parse arbitrary values, call a Mod's
    // ToString twice or cache a result across map edits.
    private static MethodDefinition PrepareIdentityCheck(ModuleDefinition module, TypeDefinition properties)
    {
        var value = module.GetType("xTile.ObjectModel.PropertyValue");
        var raw = value.Fields.Single(f => f.Name == "m_value" && f.FieldType.MetadataType == MetadataType.Object);
        if (properties.BaseType is not GenericInstanceType dictionary ||
            dictionary.ElementType.FullName != "System.Collections.Generic.Dictionary`2" ||
            dictionary.GenericArguments[0].MetadataType != MetadataType.String ||
            dictionary.GenericArguments[1].FullName != value.FullName ||
            properties.Methods.Any(m => m.Name.EndsWith("TryGetValue", StringComparison.Ordinal)))
            throw new InvalidOperationException("Unexpected xTile property lookup.");
        var args = dictionary.ElementType.GenericParameters;
        var lookup = new MethodReference("TryGetValue", module.TypeSystem.Boolean, dictionary) { HasThis = true };
        lookup.Parameters.Add(new ParameterDefinition(args[0]));
        lookup.Parameters.Add(new ParameterDefinition(new ByReferenceType(args[1])));

        var method = new MethodDefinition("__StarDuo_IdentityTile", MethodAttributes.Assembly |
            MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
        method.Parameters.Add(new ParameterDefinition(properties));
        value.Methods.Add(method);
        var item = new VariableDefinition(value);
        method.Body.Variables.Add(item);
        method.Body.InitLocals = true;
        var il = method.Body.GetILProcessor();
        var fallback = il.Create(OpCodes.Ldc_I4_0);
        void Exact(TypeDefinition type)
        {
            il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(object).GetMethod("GetType")!));
            il.Emit(OpCodes.Ldtoken, type);
            il.Emit(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle")!));
            il.Emit(OpCodes.Bne_Un, fallback);
        }
        il.Emit(OpCodes.Ldarg_0);
        Exact(properties);
        foreach (string name in new[] { "@Rotation", "@Flip" })
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, name);
            il.Emit(OpCodes.Ldloca, item);
            il.Emit(OpCodes.Callvirt, lookup);
            il.Emit(OpCodes.Brfalse, fallback);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Brfalse, fallback);
            il.Emit(OpCodes.Ldloc, item);
            Exact(value);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Ldfld, raw);
            il.Emit(OpCodes.Isinst, module.TypeSystem.Int32);
            il.Emit(OpCodes.Brfalse, fallback);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Ldfld, raw);
            il.Emit(OpCodes.Unbox_Any, module.TypeSystem.Int32);
            il.Emit(OpCodes.Brtrue, fallback);
        }
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il.Append(fallback);
        il.Emit(OpCodes.Ret);
        return method;
    }
}
