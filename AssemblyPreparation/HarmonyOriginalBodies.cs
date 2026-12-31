using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;

internal static class HarmonyOriginalBodies
{
    internal static void PrepareTranspiledLoops(ModuleDefinition module)
    {
        // MethodCopier(config) only builds a reader when it actually copies IL.
        // The forwarding path returns earlier. Carry that distinction on this
        // definition, including during recursive or concurrent patch generation.
        var definition = module.GetType("MonoMod.Utils.DynamicMethodDefinition");
        var copied = new FieldDefinition("__StarDuo_CopiedBody", FieldAttributes.Assembly, module.TypeSystem.Boolean);
        definition.Fields.Add(copied);
        var patch = module.GetType("HarmonyLib.MethodCreatorConfig").Fields
            .Single(f => f.Name == "patch" && f.FieldType.FullName == definition.FullName);
        var copier = module.GetType("HarmonyLib.MethodCopier");
        var ctor = copier.Methods.Single(m => m.IsConstructor && m.Parameters.Count == 1 &&
            m.Parameters[0].ParameterType.FullName == patch.DeclaringType.FullName);
        var afterReader = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
            i.Operand is FieldReference { Name: "reader", DeclaringType.FullName: "HarmonyLib.MethodCopier" }).Next;
        var ctorIl = ctor.Body.GetILProcessor();
        ctorIl.InsertBefore(afterReader, ctorIl.Create(OpCodes.Ldarg_1));
        ctorIl.InsertBefore(afterReader, ctorIl.Create(OpCodes.Ldfld, patch));
        ctorIl.InsertBefore(afterReader, ctorIl.Create(OpCodes.Ldc_I4_1));
        ctorIl.InsertBefore(afterReader, ctorIl.Create(OpCodes.Stfld, copied));

        var make = module.GetType("MonoMod.Utils.DMDEmitDynamicMethodGenerator")
            .Methods.Single(m => m.Name == "GenerateCore");
        var emit = make.Body.Instructions.Single(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference { Name: "Generate", DeclaringType.FullName: "MonoMod.Utils._DMDEmit" });
        var il = make.Body.GetILProcessor();
        if (emit.Previous.Operand is not VariableDefinition { VariableType.FullName: "System.Reflection.Emit.ILGenerator" } ilVar ||
            emit.Previous.Previous.Operand is not VariableDefinition { VariableType.FullName: "System.Reflection.Emit.DynamicMethod" } dm ||
            emit.Previous.Previous.Previous.OpCode != OpCodes.Ldarg_1)
            throw new InvalidOperationException("Unexpected Harmony DynamicMethod emitter.");
        var first = emit.Previous.Previous.Previous;
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld, copied));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, dm));
        il.InsertBefore(first, il.Create(OpCodes.Ldloc, ilVar));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(first, il.Create(OpCodes.Call, module.ImportReference(
            typeof(TranspiledLoops).GetMethod(nameof(TranspiledLoops.Prepare))!)));
    }

    internal static void UseOriginalReversePatchSource(ModuleDefinition module)
    {
        var reverse = module.GetType("HarmonyLib.PatchFunctions").Methods.Single(method => method.Name == "ReversePatch");
        var config = reverse.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj
            && instruction.Operand is MethodReference called && called.DeclaringType.FullName == "HarmonyLib.MethodCreatorConfig");
        var source = config.Previous;
        while (source is not null && source.OpCode != OpCodes.Ldarg_1) source = source.Previous;
        if (source?.Previous.Operand is not FieldReference field || field.Name != "method" || field.DeclaringType.FullName != "HarmonyLib.HarmonyMethod")
            throw new InvalidOperationException("Unexpected Harmony reverse patch source.");
        var original = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.OriginalSourceForInspection))!);
        reverse.Body.GetILProcessor().InsertAfter(source, Instruction.Create(OpCodes.Call, original));
    }

    internal static void GuardConstructorPatches(ModuleDefinition module, MethodDefinition update)
    {
        var patchInfo = module.GetType("HarmonyLib.PatchInfo");
        var isConstructor = module.ImportReference(typeof(System.Reflection.MethodBase).GetProperty("IsConstructor")!.GetMethod!);
        var exception = module.ImportReference(typeof(PlatformNotSupportedException).GetConstructor([typeof(string)])!);
        var il = update.Body.GetILProcessor();
        var existing = update.Body.Instructions[0];
        var reject = Instruction.Create(OpCodes.Ldstr, "Prepared constructors support Harmony postfixes only on iOS.");
        il.InsertBefore(existing, Instruction.Create(OpCodes.Ldarg_0));
        il.InsertBefore(existing, Instruction.Create(OpCodes.Callvirt, isConstructor));
        il.InsertBefore(existing, Instruction.Create(OpCodes.Brfalse, existing));
        foreach (var name in new[] { "prefixes", "transpilers", "finalizers", "innerprefixes", "innerpostfixes" })
        {
            var next = Instruction.Create(OpCodes.Nop);
            if (name == "transpilers")
            {
                var allowed = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.HasInventoryBody))!);
                il.InsertBefore(existing, Instruction.Create(OpCodes.Ldarg_0));
                il.InsertBefore(existing, Instruction.Create(OpCodes.Call, allowed));
                il.InsertBefore(existing, Instruction.Create(OpCodes.Brtrue, next));
            }
            il.InsertBefore(existing, Instruction.Create(OpCodes.Ldarg_1));
            il.InsertBefore(existing, Instruction.Create(OpCodes.Ldfld, patchInfo.Fields.Single(field => field.Name == name)));
            il.InsertBefore(existing, Instruction.Create(OpCodes.Ldlen));
            il.InsertBefore(existing, Instruction.Create(OpCodes.Brtrue, reject));
            if (name == "transpilers") il.InsertBefore(existing, next);
        }
        il.InsertBefore(existing, Instruction.Create(OpCodes.Br, existing));
        il.InsertBefore(existing, reject);
        il.InsertBefore(existing, Instruction.Create(OpCodes.Newobj, exception));
        il.InsertBefore(existing, Instruction.Create(OpCodes.Throw));
    }

    // A prefix, postfix or finalizer can call the prepared game implementation.
    // Copying its full IL into the replacement makes Mono interpret large AOT
    // methods again and can fail while optimizing their branches.
    internal static void ForwardUnmodifiedBodies(ModuleDefinition module, Instruction configCreation)
    {
        var config = module.GetType("HarmonyLib.MethodCreatorConfig");
        var copier = module.GetType("HarmonyLib.MethodCopier");
        var code = module.GetType("HarmonyLib.CodeInstruction");
        var enabled = new FieldDefinition("__StarDuo_PreparedSource", FieldAttributes.Assembly, module.TypeSystem.Boolean);
        config.Fields.Add(enabled);
        var source = config.Fields.Single(field => field.Name == "source");
        var forwarded = new FieldDefinition("forwardedOriginal", FieldAttributes.Private | FieldAttributes.InitOnly, source.FieldType);
        copier.Fields.Add(forwarded);

        // Only normal patch creation supplies a prepared clone with the same
        // signature as the target. A reverse patch has its own calling convention.
        var update = module.GetType("HarmonyLib.PatchFunctions").Methods.Single(method => method.Name == "UpdateWrapper");
        var updateIl = update.Body.GetILProcessor();
        var duplicate = Instruction.Create(OpCodes.Dup);
        var setEnabled = Instruction.Create(OpCodes.Ldc_I4_1);
        updateIl.InsertAfter(configCreation, duplicate);
        updateIl.InsertAfter(duplicate, setEnabled);
        updateIl.InsertAfter(setEnabled, Instruction.Create(OpCodes.Stfld, enabled));

        var ctor = copier.Methods.Single(method => method.IsConstructor && method.Parameters.Count == 1);
        var baseCall = ctor.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Call
            && instruction.Operand is MethodReference called && called.Name == ".ctor"
            && called.DeclaringType.FullName == "System.Object");
        var copyBody = baseCall.Next;
        var ctorIl = ctor.Body.GetILProcessor();
        void BeforeCopy(Instruction instruction) => ctorIl.InsertBefore(copyBody, instruction);
        BeforeCopy(Instruction.Create(OpCodes.Ldarg_1));
        BeforeCopy(Instruction.Create(OpCodes.Ldfld, enabled));
        BeforeCopy(Instruction.Create(OpCodes.Brfalse, copyBody));
        foreach (var fieldName in new[] { "transpilers", "innerprefixes", "innerpostfixes" })
        {
            var field = config.Fields.Single(candidate => candidate.Name == fieldName);
            var count = new MethodReference("get_Count", module.TypeSystem.Int32, field.FieldType) { HasThis = true };
            BeforeCopy(Instruction.Create(OpCodes.Ldarg_1));
            BeforeCopy(Instruction.Create(OpCodes.Ldfld, field));
            BeforeCopy(Instruction.Create(OpCodes.Callvirt, count));
            BeforeCopy(Instruction.Create(OpCodes.Brtrue, copyBody));
        }
        BeforeCopy(Instruction.Create(OpCodes.Ldarg_0));
        BeforeCopy(Instruction.Create(OpCodes.Ldarg_1));
        BeforeCopy(Instruction.Create(OpCodes.Ldfld, source));
        BeforeCopy(Instruction.Create(OpCodes.Call, module.ImportReference(
            typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.ForwardedSource))!)));
        BeforeCopy(Instruction.Create(OpCodes.Stfld, forwarded));
        BeforeCopy(Instruction.Create(OpCodes.Ret));

        var finalize = copier.Methods.Single(method => method.Name == "Finalize");
        var addCode = config.Methods.Single(method => method.Name == "AddCode").Body.Instructions
            .Select(instruction => instruction.Operand).OfType<MethodReference>().Single(reference => reference.Name == "Add");
        var listConstructor = new MethodReference(".ctor", module.TypeSystem.Void, addCode.DeclaringType) { HasThis = true };
        var codeConstructor = code.Methods.Single(method => method.IsConstructor && method.Parameters.Count == 2);
        var loadArgument = code.Methods.Single(method => method.Name == "LoadArgument");
        var callOp = module.ImportReference(typeof(System.Reflection.Emit.OpCodes).GetField("Call")!);
        var retOp = module.ImportReference(typeof(System.Reflection.Emit.OpCodes).GetField("Ret")!);
        var getParameters = module.ImportReference(typeof(System.Reflection.MethodBase).GetMethod("GetParameters")!);
        var isStatic = module.ImportReference(typeof(System.Reflection.MethodBase).GetProperty("IsStatic")!.GetMethod!);

        var emitCall = new MethodDefinition("CreateOriginalCall", MethodAttributes.Private | MethodAttributes.Static, finalize.ReturnType);
        emitCall.Parameters.Add(new ParameterDefinition("source", ParameterAttributes.None, source.FieldType));
        emitCall.Parameters.Add(new ParameterDefinition("stripLastReturn", ParameterAttributes.None, module.TypeSystem.Boolean));
        copier.Methods.Add(emitCall);
        emitCall.Body.InitLocals = true;
        var argumentCount = new VariableDefinition(module.TypeSystem.Int32);
        var index = new VariableDefinition(module.TypeSystem.Int32);
        emitCall.Body.Variables.Add(argumentCount);
        emitCall.Body.Variables.Add(index);
        var emit = emitCall.Body.GetILProcessor();
        emit.Emit(OpCodes.Ldarg_0);
        emit.Emit(OpCodes.Callvirt, getParameters);
        emit.Emit(OpCodes.Ldlen);
        emit.Emit(OpCodes.Conv_I4);
        emit.Emit(OpCodes.Ldc_I4_1);
        emit.Emit(OpCodes.Add);
        emit.Emit(OpCodes.Ldarg_0);
        emit.Emit(OpCodes.Callvirt, isStatic);
        emit.Emit(OpCodes.Sub);
        emit.Emit(OpCodes.Stloc, argumentCount);
        emit.Emit(OpCodes.Newobj, listConstructor);
        var testArgument = Instruction.Create(OpCodes.Ldloc, index);
        var addArgument = Instruction.Create(OpCodes.Dup);
        emit.Emit(OpCodes.Br, testArgument);
        emit.Append(addArgument);
        emit.Emit(OpCodes.Ldloc, index);
        emit.Emit(OpCodes.Ldc_I4_0);
        emit.Emit(OpCodes.Call, loadArgument);
        emit.Emit(OpCodes.Callvirt, addCode);
        emit.Emit(OpCodes.Ldloc, index);
        emit.Emit(OpCodes.Ldc_I4_1);
        emit.Emit(OpCodes.Add);
        emit.Emit(OpCodes.Stloc, index);
        emit.Append(testArgument);
        emit.Emit(OpCodes.Ldloc, argumentCount);
        emit.Emit(OpCodes.Blt, addArgument);
        emit.Emit(OpCodes.Dup);
        emit.Emit(OpCodes.Ldsfld, callOp);
        emit.Emit(OpCodes.Ldarg_0);
        emit.Emit(OpCodes.Newobj, codeConstructor);
        emit.Emit(OpCodes.Callvirt, addCode);
        var returnList = Instruction.Create(OpCodes.Ret);
        emit.Emit(OpCodes.Ldarg_1);
        emit.Emit(OpCodes.Brtrue, returnList);
        emit.Emit(OpCodes.Dup);
        emit.Emit(OpCodes.Ldsfld, retOp);
        emit.Emit(OpCodes.Ldnull);
        emit.Emit(OpCodes.Newobj, codeConstructor);
        emit.Emit(OpCodes.Callvirt, addCode);
        emit.Append(returnList);

        var finalizeIl = finalize.Body.GetILProcessor();
        var copyInstructions = finalize.Body.Instructions[0];
        void BeforeFinalize(Instruction instruction) => finalizeIl.InsertBefore(copyInstructions, instruction);
        BeforeFinalize(Instruction.Create(OpCodes.Ldarg_0));
        BeforeFinalize(Instruction.Create(OpCodes.Ldfld, forwarded));
        BeforeFinalize(Instruction.Create(OpCodes.Brfalse, copyInstructions));
        BeforeFinalize(Instruction.Create(OpCodes.Ldarg_2));
        BeforeFinalize(Instruction.Create(OpCodes.Ldc_I4_1));
        BeforeFinalize(Instruction.Create(OpCodes.Stind_I1));
        BeforeFinalize(Instruction.Create(OpCodes.Ldarg_3));
        BeforeFinalize(Instruction.Create(OpCodes.Ldc_I4_0));
        BeforeFinalize(Instruction.Create(OpCodes.Stind_I1));
        BeforeFinalize(Instruction.Create(OpCodes.Ldarg_0));
        BeforeFinalize(Instruction.Create(OpCodes.Ldfld, forwarded));
        BeforeFinalize(Instruction.Create(OpCodes.Ldarg_1));
        BeforeFinalize(Instruction.Create(OpCodes.Call, emitCall));
        BeforeFinalize(Instruction.Create(OpCodes.Ret));
    }

    internal static void ExposeOriginalInstructions(ModuleDefinition module)
    {
        var copier = module.GetType("HarmonyLib.MethodCopier");
        var reader = module.GetType("HarmonyLib.MethodBodyReader");
        var config = module.GetType("HarmonyLib.MethodCreatorConfig");
        var readableSource = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.OriginalSourceForInspection))!);
        var original = config.Fields.Single(field => field.Name == "original");
        var target = new FieldDefinition("__StarDuo_PatchTarget", FieldAttributes.Assembly, original.FieldType);
        reader.Fields.Add(target);

        var read = reader.Methods.Single(method => method.Name == "GetInstructions");
        var createReader = read.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj
            && instruction.Operand is MethodReference called && called.DeclaringType == reader);
        var loadMethod = createReader.Previous.Previous;
        if (loadMethod.OpCode != OpCodes.Ldarg_1)
            throw new InvalidOperationException("Unexpected Harmony method-body read.");
        read.Body.GetILProcessor().InsertAfter(loadMethod, Instruction.Create(OpCodes.Call, readableSource));

        var inspect = copier.Methods.Single(method => method.Name == "GetInstructions");
        var createCopier = inspect.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj
            && instruction.Operand is MethodReference called && called.DeclaringType == copier);
        var declareLocals = inspect.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Call
            && instruction.Operand is MethodReference called && called.Name == "DeclareOriginalLocalVariables");
        var readField = copier.Fields.Single(field => field.Name == "reader");
        var localSource = declareLocals.Previous;
        var bodySource = createCopier.Previous.Previous.Previous;
        if (localSource.OpCode != OpCodes.Ldarg_1 || bodySource.OpCode != OpCodes.Ldarg_1)
            throw new InvalidOperationException("Unexpected Harmony original-instruction source.");
        var inspectIl = inspect.Body.GetILProcessor();
        inspectIl.InsertAfter(localSource, Instruction.Create(OpCodes.Call, readableSource));
        inspectIl.InsertAfter(bodySource, Instruction.Create(OpCodes.Call, readableSource));
        var duplicate = Instruction.Create(OpCodes.Dup);
        var getReader = Instruction.Create(OpCodes.Ldfld, readField);
        var loadTarget = Instruction.Create(OpCodes.Ldarg_1);
        inspectIl.InsertAfter(createCopier, duplicate);
        inspectIl.InsertAfter(duplicate, getReader);
        inspectIl.InsertAfter(getReader, loadTarget);
        inspectIl.InsertAfter(loadTarget, Instruction.Create(OpCodes.Stfld, target));

        // The instruction source is the prepared clone. Harmony callbacks still
        // receive the real patched method, including its name and patch state.
        var ctor = copier.Methods.Single(method => method.IsConstructor && method.Parameters.Count == 1);
        var readerAssigned = ctor.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Stfld
            && instruction.Operand == readField);
        var keepSource = readerAssigned.Next;
        var ctorIl = ctor.Body.GetILProcessor();
        void BeforeReader(Instruction instruction) => ctorIl.InsertBefore(keepSource, instruction);
        BeforeReader(Instruction.Create(OpCodes.Ldarg_1));
        BeforeReader(Instruction.Create(OpCodes.Ldfld, config.Fields.Single(field => field.Name == "__StarDuo_PreparedSource")));
        BeforeReader(Instruction.Create(OpCodes.Brfalse, keepSource));
        BeforeReader(Instruction.Create(OpCodes.Ldarg_0));
        BeforeReader(Instruction.Create(OpCodes.Ldfld, readField));
        BeforeReader(Instruction.Create(OpCodes.Ldarg_1));
        BeforeReader(Instruction.Create(OpCodes.Ldfld, original));
        BeforeReader(Instruction.Create(OpCodes.Stfld, target));

        var finalize = reader.Methods.Single(method => method.Name == "FinalizeILCodes");
        var result = finalize.Body.Instructions.Single(instruction => instruction.Operand is MethodReference called
            && called.Name == "GetResult" && called.DeclaringType.FullName == "HarmonyLib.CodeTranspiler");
        var sourceField = reader.Fields.Single(field => field.Name == "method");
        if (result.Previous.OpCode != OpCodes.Ldfld || result.Previous.Operand != sourceField || result.Previous.Previous.OpCode != OpCodes.Ldarg_0)
            throw new InvalidOperationException("Unexpected Harmony transpiler method parameter.");
        var finalizeIl = finalize.Body.GetILProcessor();
        var loadSource = result.Previous.Previous;
        finalizeIl.InsertBefore(loadSource, Instruction.Create(OpCodes.Ldarg_0));
        finalizeIl.InsertBefore(loadSource, Instruction.Create(OpCodes.Ldfld, target));
        finalizeIl.InsertBefore(loadSource, Instruction.Create(OpCodes.Dup));
        finalizeIl.InsertBefore(loadSource, Instruction.Create(OpCodes.Brtrue, result));
        finalizeIl.InsertBefore(loadSource, Instruction.Create(OpCodes.Pop));
    }
}
