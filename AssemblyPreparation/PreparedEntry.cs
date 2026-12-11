using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Attr = Mono.Cecil.MethodAttributes;

internal static class PreparedEntry
{
    internal static void Add(MethodDefinition method, MethodReference attributeConstructor, MethodReference compilerGeneratedConstructor,
        MethodReference? nonInstancedConstructor = null, bool constructorPostfix = false)
    {
        var type = method.DeclaringType;
        var module = type.Module;
        var suffix = method.MetadataToken.ToInt32().ToString("x8");
        var bodyName = "__StarDuo_Original_" + suffix;
        var slotName = "__StarDuo_Detour_" + suffix;
        var delegateName = "__StarDuo_Delegate_" + suffix;
        var clone = new MethodDefinition(bodyName, Attr.Private | Attr.HideBySig | (method.IsStatic ? Attr.Static : 0), method.ReturnType)
        {
            ImplAttributes = method.ImplAttributes,
            CallingConvention = method.CallingConvention
        };
        foreach (var parameter in method.Parameters)
        {
            var copy = new ParameterDefinition(parameter.Name, parameter.Attributes, parameter.ParameterType);
            if (parameter.HasConstant) copy.Constant = parameter.Constant;
            clone.Parameters.Add(copy);
        }
        if (constructorPostfix)
            clone.Body.GetILProcessor().Emit(OpCodes.Ret);
        else
            clone.Body = method.Body;
        type.Methods.Add(clone);

        var delegateType = new TypeDefinition("", delegateName,
            Mono.Cecil.TypeAttributes.NestedPrivate | Mono.Cecil.TypeAttributes.Sealed | Mono.Cecil.TypeAttributes.Class,
            module.ImportReference(typeof(MulticastDelegate)));
        type.NestedTypes.Add(delegateType);
        delegateType.CustomAttributes.Add(new CustomAttribute(compilerGeneratedConstructor));
        var constructor = new MethodDefinition(".ctor", Attr.Public | Attr.HideBySig | Attr.SpecialName | Attr.RTSpecialName, module.TypeSystem.Void)
        { ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed };
        constructor.Parameters.Add(new ParameterDefinition("target", ParameterAttributes.None, module.TypeSystem.Object));
        constructor.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, module.TypeSystem.IntPtr));
        delegateType.Methods.Add(constructor);
        var invoke = new MethodDefinition("Invoke", Attr.Public | Attr.HideBySig | Attr.NewSlot | Attr.Virtual, method.ReturnType)
        { ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed };
        if (method.HasThis)
            invoke.Parameters.Add(new ParameterDefinition("instance", ParameterAttributes.None,
                type.IsValueType ? new ByReferenceType(type) : type));
        foreach (var parameter in method.Parameters)
            invoke.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes & ~ParameterAttributes.HasDefault, parameter.ParameterType));
        delegateType.Methods.Add(invoke);
        var slot = new FieldDefinition(slotName, FieldAttributes.Private | FieldAttributes.Static, delegateType);
        // A patch entry point is process-wide, not part of a split-screen
        // player's static state. Otherwise the game's static scanner forces
        // resource initializers before Game1.content has been constructed.
        if (nonInstancedConstructor is not null)
            slot.CustomAttributes.Add(new CustomAttribute(nonInstancedConstructor));
        type.Fields.Add(slot);
        var il = PrepareDispatch(method, constructorPostfix);
        var patched = il.Create(OpCodes.Nop);
        il.Emit(OpCodes.Ldsfld, slot);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue, patched);
        il.Emit(OpCodes.Pop);
        var unpatched = il.Create(OpCodes.Nop);
        bool tileDraw = method.FullName == "System.Void xTile.Display.XnaDisplayDevice::DrawTile(xTile.Tiles.Tile,xTile.Dimensions.Location,System.Single)"
            && module.Assembly.Name.Name == "xTile";
        bool floatSprite = module.Assembly.Name.Name == "MonoGame.Framework" && type.FullName == "Microsoft.Xna.Framework.Graphics.SpriteBatch"
            && method.Name == "Draw" && method.Parameters.Count == 9 && method.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector2"
            && method.Parameters[6].ParameterType.MetadataType == MetadataType.Single;
        if (tileDraw || floatSprite) il.Append(unpatched);
        if (!constructorPostfix)
        {
            EmitArguments(il, method);
            il.Emit(OpCodes.Call, clone);
        }
        il.Emit(OpCodes.Ret);
        il.Append(patched);
        if (floatSprite)
        {
            var dispatch = il.Create(OpCodes.Nop);
            var runtime = new TypeReference("StarDuo.ModRuntime", "ManagedDetours", module, attributeConstructor.DeclaringType.Scope);
            var idle = new MethodReference("InactiveSpriteDrawHooks", module.TypeSystem.Boolean, runtime);
            idle.Parameters.Add(new ParameterDefinition(module.ImportReference(typeof(Delegate))));
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Call, idle);
            il.Emit(OpCodes.Brfalse, dispatch);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Br, unpatched);
            il.Append(dispatch);
        }
        if (tileDraw)
        {
            var tile = module.GetType("xTile.Tiles.Tile");
            var candidate = new FieldDefinition("__StarDuo_MayOcclude", FieldAttributes.Public, module.TypeSystem.Boolean);
            var shore = new FieldDefinition("__StarDuo_ShorePass", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Boolean);
            var recognized = new FieldDefinition("__StarDuo_SoleTileFilter", FieldAttributes.Private | FieldAttributes.Static, delegateType);
            tile.Fields.Add(candidate);
            tile.Fields.Add(shore);
            type.Fields.Add(recognized);
            var dispatch = il.Create(OpCodes.Nop);
            // The delegate identity changes on every repatch. Any other Harmony
            // patch, ocean pass or marked tile must see the full original chain.
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Ldsfld, recognized);
            il.Emit(OpCodes.Bne_Un, dispatch);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Brfalse, dispatch);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, candidate);
            il.Emit(OpCodes.Brtrue, dispatch);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Ldsfld, shore);
            il.Emit(OpCodes.Brtrue, dispatch);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Br, unpatched);
            il.Append(dispatch);
        }
        EmitArguments(il, method);
        il.Emit(OpCodes.Callvirt, invoke);
        il.Emit(OpCodes.Ret);
        var attribute = new CustomAttribute(attributeConstructor);
        attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, bodyName));
        attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, slotName));
        method.CustomAttributes.Add(attribute);
    }

    private static ILProcessor PrepareDispatch(MethodDefinition method, bool constructorPostfix)
    {
        if (constructorPostfix)
        {
            // Keep base calls and readonly field initialization in the real
            // constructor. Any branch to its return still reaches the postfix.
            var returns = method.Body.Instructions.Where(instruction => instruction.OpCode == OpCodes.Ret).ToArray();
            if (returns.Length != 1 || returns[0] != method.Body.Instructions.Last())
                throw new InvalidOperationException("Unexpected constructor control flow: " + method.FullName);
            returns[0].OpCode = OpCodes.Volatile;
            return method.Body.GetILProcessor();
        }

        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Volatile);
        return il;
    }

    internal static void EmitArguments(ILProcessor il, MethodDefinition method)
    {
        if (method.HasThis) il.Emit(OpCodes.Ldarg_0);
        foreach (var parameter in method.Parameters) il.Emit(OpCodes.Ldarg, parameter);
    }
}
