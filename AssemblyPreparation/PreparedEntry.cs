using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Attr = Mono.Cecil.MethodAttributes;

internal static class PreparedEntry
{
    // Audited Steam builds share these method bodies. A Mod can rewrite a file
    // without changing its MVID, so bind the original bytes to this module only.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDefinition, object> verified = new();

    internal static void VerifyCore(ModuleDefinition module, System.IO.Stream source)
    {
        var expected = module.Mvid.ToString("D") switch
        {
            "e2d77e0c-417e-41ec-b5ab-ab6e915ce317" => "8937C582CAD1C1127017944778C4102467BF299AEA44869491F28AB0EC84CD73", // macOS
            "aa1f513a-94f0-4ef6-a35f-2d5b4a3721bf" => "7F1E5B8E58D2758B78570BA771BBEB03D33522F62188BF6C32EDF0CF626DEAEE", // Windows / on-device
            _ => null
        };
        if (expected == null) return;
        var position = source.Position;
        try
        {
            source.Position = 0;
            using var sha = System.Security.Cryptography.SHA256.Create();
            if (Convert.ToHexString(sha.ComputeHash(source)) == expected)
                verified.Add(module, new object());
        }
        finally { source.Position = position; }
    }

    internal static bool SupportsOptimizedCore(ModuleDefinition module) => verified.TryGetValue(module, out _);

    internal const string CraftingConstructor =
        "System.Void StardewValley.Menus.CraftingPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean,System.Boolean,System.Collections.Generic.List`1<StardewValley.Inventories.IInventory>)";
    internal const string BagConstructor =
        "System.Void StardewValley.Menus.MenuWithInventory::.ctor(StardewValley.Menus.InventoryMenu/highlightThisItem,System.Boolean,System.Boolean,System.Int32,System.Int32,System.Int32,StardewValley.Menus.ItemExitBehavior,System.Boolean)";

    internal static void Add(MethodDefinition method, MethodReference attributeConstructor, MethodReference compilerGeneratedConstructor,
        MethodReference? nonInstancedConstructor = null, bool constructorPostfix = false)
    {
        var type = method.DeclaringType;
        var module = type.Module;
        var suffix = method.MetadataToken.ToInt32().ToString("x8");
        bool inventory = constructorPostfix && SupportsOptimizedCore(module) && method.FullName is
            "System.Void StardewValley.Menus.InventoryPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32)"
            or CraftingConstructor or BagConstructor;
        var bodyName = inventory ? "__StarDuo_InventoryBody" : "__StarDuo_Original_" + suffix;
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
        if (inventory)
            SplitInventoryBody(method, clone);
        else if (constructorPostfix)
            clone.Body.GetILProcessor().Emit(OpCodes.Ret);
        else
            clone.Body = method.Body;
        type.Methods.Add(clone);

        var invoke = NewDelegate(type, delegateName, compilerGeneratedConstructor);
        invoke.ReturnType = method.ReturnType;
        var delegateType = invoke.DeclaringType;
        if (method.HasThis)
            invoke.Parameters.Add(new ParameterDefinition("instance", ParameterAttributes.None,
                type.IsValueType ? new ByReferenceType(type) : type));
        foreach (var parameter in method.Parameters)
            invoke.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes & ~ParameterAttributes.HasDefault, parameter.ParameterType));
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
        bool spriteDraw = module.Assembly.Name.Name == "MonoGame.Framework" && type.FullName == "Microsoft.Xna.Framework.Graphics.SpriteBatch"
            && method.Name == "Draw" && method.Parameters.Count is 4 or 8 or 9
            && method.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.Texture2D"
            && (method.Parameters.Count == 9
                ? method.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Vector2"
                    && (method.Parameters[6].ParameterType.MetadataType == MetadataType.Single ||
                        method.Parameters[6].ParameterType.FullName == "Microsoft.Xna.Framework.Vector2")
                : method.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Rectangle"
                    && method.Parameters[2].ParameterType.FullName == "System.Nullable`1<Microsoft.Xna.Framework.Rectangle>");
        if (tileDraw || spriteDraw) il.Append(unpatched);
        if ((!constructorPostfix || inventory) && !EmitDropGetter(method, clone, il) && !EmitShortDropBody(method, clone, il))
        {
            EmitArguments(il, method);
            il.Emit(OpCodes.Call, clone);
        }
        il.Emit(OpCodes.Ret);
        il.Append(patched);
        if (tileDraw || spriteDraw)
        {
            var dispatch = il.Create(OpCodes.Nop);
            var runtime = new TypeReference("StarDuo.ModRuntime", "ManagedDetours", module, attributeConstructor.DeclaringType.Scope);
            if (spriteDraw && method.Parameters.Count == 9 && method.Parameters[6].ParameterType.MetadataType == MetadataType.Single)
                TryForwardScale(method, clone, il, runtime);
            var idle = new MethodReference(tileDraw ? "InactiveTileDrawHooks" : "InactiveSpriteDrawHooks",
                module.TypeSystem.Boolean, runtime);
            idle.Parameters.Add(new ParameterDefinition(module.ImportReference(typeof(Delegate))));
            if (tileDraw)
            {
                var tile = module.GetType("xTile.Tiles.Tile");
                var candidate = new FieldDefinition("__StarDuo_MayOcclude", FieldAttributes.Public, module.TypeSystem.Boolean);
                var shore = new FieldDefinition("__StarDuo_ShorePass", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Boolean);
                tile.Fields.Add(candidate);
                tile.Fields.Add(shore);
                // Null, building occluders and the ocean pass always require
                // the original chain, even when sheet smoothing is idle.
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Brfalse, dispatch);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldfld, candidate);
                il.Emit(OpCodes.Brtrue, dispatch);
                il.Emit(OpCodes.Volatile);
                il.Emit(OpCodes.Ldsfld, shore);
                il.Emit(OpCodes.Brtrue, dispatch);
            }
            il.Emit(OpCodes.Dup);
            if (spriteDraw)
            {
                idle.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
                il.Emit(OpCodes.Ldarg_1);
            }
            bool trackable = spriteDraw && method.Parameters[2].ParameterType.FullName ==
                "System.Nullable`1<Microsoft.Xna.Framework.Rectangle>" && method.ReturnType.MetadataType == MetadataType.Void;
            if (trackable)
            {
                var track = SpriteTracker(type, method, compilerGeneratedConstructor);
                var observer = new VariableDefinition(module.ImportReference(typeof(Delegate)));
                method.Body.Variables.Add(observer);
                idle.Name = "TryPlainSpriteDraw";
                idle.Parameters.Add(new ParameterDefinition(new ByReferenceType(observer.VariableType)));
                il.Emit(OpCodes.Ldloca, observer);
                il.Emit(OpCodes.Call, idle);
                il.Emit(OpCodes.Brfalse, dispatch);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldloc, observer);
                il.Emit(OpCodes.Brfalse, unpatched);
                // Run only after a successful original draw. A scalar overload
                // still enters its nested vector draw and observes both returns.
                EmitArguments(il, method);
                il.Emit(OpCodes.Call, clone);
                il.Emit(OpCodes.Ldloc, observer);
                il.Emit(OpCodes.Castclass, track.DeclaringType);
                il.Emit(OpCodes.Ldarga, method.Parameters[0]);
                il.Emit(OpCodes.Ldarga, method.Parameters[2]);
                il.Emit(OpCodes.Callvirt, track);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                il.Emit(OpCodes.Call, idle);
                il.Emit(OpCodes.Brfalse, dispatch);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Br, unpatched);
            }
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

    private static MethodDefinition NewDelegate(TypeDefinition type, string delegateName, MethodReference compilerGeneratedConstructor)
    {
        var module = type.Module;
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
        var invoke = new MethodDefinition("Invoke", Attr.Public | Attr.HideBySig | Attr.NewSlot | Attr.Virtual, module.TypeSystem.Void)
        { ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed };
        delegateType.Methods.Add(invoke);
        return invoke;
    }

    // Keep the exact Harmony argument types. A typed delegate avoids boxing the
    // source rectangle or allocating an argument array for each map tile.
    private static MethodDefinition SpriteTracker(TypeDefinition type, MethodDefinition draw, MethodReference generated)
    {
        const string name = "__StarDuo_TrackDraw";
        var tracker = type.NestedTypes.SingleOrDefault(t => t.Name == name);
        if (tracker != null) return tracker.Methods.Single(m => m.Name == "Invoke");
        var call = NewDelegate(type, name, generated);
        call.Parameters.Add(new ParameterDefinition(new ByReferenceType(draw.Parameters[0].ParameterType)));
        call.Parameters.Add(new ParameterDefinition(new ByReferenceType(draw.Parameters[2].ParameterType)));
        return call;
    }

    // Dense debris updates dispatch these tiny getters many times per chunk.
    // Keep the volatile detour check and the separately callable original body;
    // only fold the extra unpatched call. Retain every live field read, network
    // getter and virtual dispatch (including queued pause and interpolation work).
    // Inline only the exact game's small, argument-free, local-free bodies
    // AFTER the detour check. All calls (including interpolation and legacy
    // item-ID migration) still dispatch normally. Keep the original for Harmony.
    private static bool EmitShortDropBody(MethodDefinition method, MethodDefinition clone, ILProcessor il)
    {
        if (method.HasParameters || method.IsStatic || !SupportsOptimizedCore(method.Module) ||
            clone.Body.HasExceptionHandlers) return false;
        var ops = clone.Body.Instructions;
        if (method.DeclaringType.FullName == "StardewValley.ItemTypeDefinitions.ParsedItemData" &&
            method.Name == "LoadTextureIfNeeded" && ops.Count >= 5 && ops[0].OpCode == OpCodes.Ldarg_0 &&
            ops[1].OpCode == OpCodes.Ldfld && ops[1].Operand is FieldReference { Name:"LoadedTexture" } loaded &&
            ops[2].OpCode == OpCodes.Brfalse_S && ops[2].Operand == ops[4] && ops[3].OpCode == OpCodes.Ret)
        {
            var cold = il.Create(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, loaded);
            il.Emit(OpCodes.Brfalse_S, cold);
            il.Emit(OpCodes.Ret);
            il.Append(cold);
            il.Emit(OpCodes.Call, clone);
            return true;
        }
        if (method.DeclaringType.FullName switch
            {
                "StardewValley.Chunk" => method.Name != "GetVisualPosition",
                "StardewValley.Item" => method.Name is not ("get_QualifiedItemId" or "get_ItemId" or "get_Stack"),
                _ => true
            }) return false;
        if (clone.Body.HasVariables || ops.Count > 24 || ops[^1].OpCode != OpCodes.Ret || ops.Any(i =>
            i.Operand is not (null or FieldReference or MethodReference or float or Instruction))) return false;
        var copy = ops.ToDictionary(i => i, _ => il.Create(OpCodes.Nop));
        foreach (var op in ops)
        {
            var next = copy[op];
            // PreparedEntry emits the shared final ret after this body.
            next.OpCode = op == ops[^1] ? OpCodes.Nop : op.OpCode;
            next.Operand = op.Operand is Instruction dest ? copy[dest] : op.Operand;
            il.Append(next);
        }
        return true;
    }

    private static bool EmitDropGetter(MethodDefinition method, MethodDefinition clone, ILProcessor il)
    {
        if (!method.IsGetter || method.IsStatic || method.HasParameters ||
            method.Module.Assembly.Name.Name != "Stardew Valley") return false;
        bool selected = method.DeclaringType.FullName switch
        {
            "StardewValley.Debris" => method.Name is "get_Chunks" or "get_item" or "get_itemQuality"
                or "get_chunksMoveTowardPlayer" or "get_chunkFinalYLevel" or "get_chunkFinalYTarget",
            "StardewValley.Chunk" => method.Name is "get_alpha" or "get_scale" or "get_randomOffset",
            "StardewValley.Network.NetPosition" => method.Name is "get_X" or "get_Y",
            "StardewValley.Character" => method.Name is "get_Position" or "get_currentLocation",
            "StardewValley.Farmer" => method.Name == "get_UniqueMultiplayerID" ||
                SupportsOptimizedCore(method.Module) && method.Name is ("get_Items" or "get_MaxItems"),
            "StardewValley.Item" => SupportsOptimizedCore(method.Module) && method.Name is ("get_IsRecipe" or "get_Quality"),
            _ => false
        };
        if (!selected) return false;
        var ops = clone.Body.Instructions;
        if (clone.Body.HasExceptionHandlers || clone.Body.HasVariables || ops.Count is not (3 or 4)
            || ops[0].OpCode != OpCodes.Ldarg_0 || ops[^1].OpCode != OpCodes.Ret) return false;
        bool field = ops[1].OpCode == OpCodes.Ldfld && ops[1].Operand is FieldReference;
        if (field && ops.Count == 4 && (ops[2].OpCode != OpCodes.Callvirt ||
            ops[2].Operand is not MethodReference { Name: "get_Value", HasParameters: false })) return false;
        if (!field && !(method.DeclaringType.FullName == "StardewValley.Network.NetPosition" &&
            method.Name is ("get_X" or "get_Y") && ops.Count == 4 && ops[1].OpCode == OpCodes.Callvirt &&
            ops[1].Operand is MethodReference { Name: "Get", HasParameters: false } &&
            ops[2].OpCode == OpCodes.Ldfld && ops[2].Operand is FieldReference)) return false;
        il.Emit(OpCodes.Ldarg_0);
        for (int i = 1; i < ops.Count - 1; i++)
            if (ops[i].Operand is FieldReference load) il.Emit(OpCodes.Ldfld, load);
            else il.Emit(OpCodes.Callvirt, (MethodReference)ops[i].Operand);
        return true;
    }

    // Only combine the two guards for the exact pure scalar -> vector
    // forwarder. A different body, unprepared target or different pair of
    // callbacks continues through both original dispatch points.
    private static void TryForwardScale(MethodDefinition method, MethodDefinition clone, ILProcessor il, TypeReference runtime)
    {
        var body = clone.Body;
        var ops = body.Instructions;
        var type = method.DeclaringType;
        var module = type.Module;
        if (body.HasExceptionHandlers || body.Variables.Count != 1 || ops.Count != 16 ||
            ops[0].OpCode != OpCodes.Ldloca_S || ops[0].Operand != body.Variables[0] ||
            ops[3].OpCode != OpCodes.Call || ops[3].Operand is not MethodReference ctor ||
            ctor.FullName != "System.Void Microsoft.Xna.Framework.Vector2::.ctor(System.Single,System.Single)" ||
            ops[4].OpCode != OpCodes.Ldarg_0 || ops[5].OpCode != OpCodes.Ldarg_1 ||
            ops[6].OpCode != OpCodes.Ldarg_2 || ops[7].OpCode != OpCodes.Ldarg_3 ||
            ops[11].OpCode != OpCodes.Ldloc_0 || ops[14].OpCode != OpCodes.Call ||
            ops[14].Operand is not MethodDefinition vector || vector.DeclaringType != type || vector.Name != "Draw" ||
            vector.Parameters.Count != 9 || vector.Parameters[6].ParameterType.FullName != ctor.DeclaringType.FullName ||
            ops[15].OpCode != OpCodes.Ret)
            return;
        bool Loads(int i, int arg) => ops[i].OpCode == OpCodes.Ldarg_S && ops[i].Operand == method.Parameters[arg];
        if (!Loads(1,6) || !Loads(2,6) || !Loads(8,3) || !Loads(9,4) || !Loads(10,5) || !Loads(12,7) || !Loads(13,8))
            return;
        string suffix = vector.MetadataToken.ToInt32().ToString("x8");
        var slot = type.Fields.FirstOrDefault(f => f.Name == "__StarDuo_Detour_" + suffix);
        var original = type.Methods.FirstOrDefault(m => m.Name == "__StarDuo_Original_" + suffix);
        if (slot == null || original == null) return;
        var paired = new MethodReference("InactiveForwardedDraw", module.TypeSystem.Boolean, runtime);
        var callback = module.ImportReference(typeof(Delegate));
        paired.Parameters.Add(new ParameterDefinition(callback));
        paired.Parameters.Add(new ParameterDefinition(callback));
        paired.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        var normal = il.Create(OpCodes.Nop);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Volatile);
        il.Emit(OpCodes.Ldsfld, slot);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, paired);
        il.Emit(OpCodes.Brfalse, normal);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldarg_0);
        foreach (var p in method.Parameters)
        {
            il.Emit(OpCodes.Ldarg, p);
            if (p.Index != 6) continue;
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Newobj, ctor);
        }
        il.Emit(OpCodes.Call, original);
        il.Emit(OpCodes.Ret);
        il.Append(normal);
    }

    // The 5-argument constructor starts with the exact same initialization
    // as the parameterless one. Share the remaining layout code. This keeps
    // the real base call out of Harmony and lets the Mod change height BEFORE
    // initialize(), including the two 600-pixel constants in MenuWithInventory.
    private static MethodDefinition LayoutBody(TypeDefinition menu, MethodDefinition sized, MethodDefinition empty)
    {
        const string name = "__StarDuo_MenuBounds";
        var existing = menu.Methods.SingleOrDefault(m => m.Name == name);
        if (existing != null) return existing;
        var prefix = empty.Body.Instructions.Take(empty.Body.Instructions.Count - 1).ToArray();
        var body = sized.Body;
        var code = body.Instructions;
        if (prefix.Length != 5 || empty.Body.Instructions.Last().OpCode != OpCodes.Ret ||
            prefix.Last().Operand is not MethodReference { FullName: "System.Void System.Object::.ctor()" } ||
            body.HasExceptionHandlers || body.HasVariables || code.Count <= prefix.Length ||
            prefix.Where((i, n) => i.OpCode != code[n].OpCode || i.Operand?.ToString() != code[n].Operand?.ToString()).Any() ||
            code.Any(i => i.Operand is Instruction target && code.IndexOf(target) < prefix.Length))
            throw new InvalidOperationException("Unexpected IClickableMenu initialization.");
        var layout = new MethodDefinition(name, Attr.Assembly | Attr.HideBySig, menu.Module.TypeSystem.Void);
        foreach (var p in sized.Parameters)
            layout.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
        menu.Methods.Add(layout);
        // The body has no locals or exception regions. Keep the unchanged
        // constructor path for all other menus.
        var tail = code.Skip(prefix.Length).ToArray();
        var copies = tail.ToDictionary(i => i, i => Instruction.Create(OpCodes.Nop));
        foreach (var i in tail)
        {
            var copy = copies[i];
            copy.OpCode = i.OpCode;
            copy.Operand = i.Operand switch
            {
                Instruction jump => copies[jump],
                ParameterDefinition arg => layout.Parameters[arg.Index],
                Instruction[] => throw new InvalidOperationException("Unexpected menu layout switch."),
                _ => i.Operand
            };
            layout.Body.Instructions.Add(copy);
        }
        return layout;
    }

    private static void SplitInventoryBody(MethodDefinition method, MethodDefinition clone)
    {
        var body = method.Body;
        var code = body.Instructions;
        var menu = method.Module.GetType("StardewValley.Menus.IClickableMenu");
        var empty = menu.Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        var sized = menu.Methods.Single(m => m.FullName ==
            "System.Void StardewValley.Menus.IClickableMenu::.ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean)");
        var call = code.Single(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference m && m.FullName == sized.FullName);
        var lastField = code.Take(code.IndexOf(call)).Last(i => i.OpCode == OpCodes.Stfld);
        var start = code.Take(code.IndexOf(lastField) + 1).ToArray();
        if (lastField.Next.OpCode != OpCodes.Ldarg_0 ||
            start.Any(i => i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch || i.OpCode.Name.Contains("loc")) ||
            body.ExceptionHandlers.Any(h => start.Contains(h.TryStart) || start.Contains(h.HandlerStart) || start.Contains(h.FilterStart)) ||
            code.Any(i => i.Operand is Instruction target && start.Contains(target) ||
                i.Operand is Instruction[] targets && targets.Any(t => start.Contains(t))))
            throw new InvalidOperationException("Unexpected menu constructor layout: " + method.FullName);
        call.Operand = LayoutBody(menu, sized, empty);
        clone.Body = body;
        method.Body = new MethodBody(method);
        var il = method.Body.GetILProcessor();
        foreach (var instruction in start)
        {
            code.RemoveAt(0);
            il.Append(instruction);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, empty);
        il.Emit(OpCodes.Ret);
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
