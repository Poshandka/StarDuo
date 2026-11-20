using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;
using Attr = Mono.Cecil.MethodAttributes;

if (args.Length != 3 || args[0] is not ("instrument" or "harmony" or "audit" or "dump" or "public-key" or "prepared-xml"))
{
    Console.Error.WriteLine("Usage: AssemblyPreparation instrument|harmony <input assembly> <output assembly> | audit <game assembly> <framework assembly>");
    return 64;
}
var source = Path.GetFullPath(args[1]);
var target = Path.GetFullPath(args[2]);
if (source == target) throw new ArgumentException("Source assemblies must remain unchanged.");
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(source)!);
resolver.AddSearchDirectory(Path.Combine(Path.GetDirectoryName(source)!,"../GameInputs"));
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(PreparedXmlSerializers).Assembly.Location)!);
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
resolver.AddSearchDirectory(Path.Combine(Path.GetDirectoryName(source)!, "smapi-internal"));
using var assembly = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver });
var module = assembly.MainModule;
if(args[0]=="prepared-xml")
{
    int count=0;
    foreach(var method in AllTypes(module.Types).SelectMany(type=>type.Methods).Where(method=>method.HasBody))
        foreach(var instruction in method.Body.Instructions)
            if(instruction.OpCode==OpCodes.Newobj&&instruction.Operand is MethodReference constructor
                &&constructor.DeclaringType.FullName=="System.Xml.Serialization.XmlSerializer"
                &&constructor.Parameters.Count is 1 or 2&&constructor.Parameters[0].ParameterType.FullName=="System.Type"
                &&(constructor.Parameters.Count==1||constructor.Parameters[1].ParameterType.FullName=="System.Type[]"))
            {
                var types=constructor.Parameters.Count==1?new[]{typeof(Type)}:new[]{typeof(Type),typeof(Type[])};
                instruction.OpCode=OpCodes.Call;instruction.Operand=module.ImportReference(typeof(PreparedXmlSerializers).GetMethod("Create",types)!);count++;
            }
    if(count==0)throw new InvalidOperationException("No original XML constructors matched.");
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    assembly.Write(target,new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
    Console.WriteLine(JsonSerializer.Serialize(new{Source=source,Target=target,PreparedXmlConstructors=count}));return 0;
}
if (args[0] == "public-key")
{
    if (!assembly.Name.HasPublicKey) throw new ArgumentException("The input assembly has no public signing identity.");
    File.WriteAllBytes(target, assembly.Name.PublicKey);
    Console.WriteLine("Exported the assembly's public signing identity.");
    return 0;
}
if (args[0] == "dump")
{
    var selector = args[2].Split("::", 2);
    var type = module.GetType(selector[0]) ?? throw new ArgumentException("Type not found: " + selector[0]);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Assembly = assembly.Name.FullName,
        Type = type.FullName,
        Fields = type.Fields.Select(field => new { field.Name, Type = field.FieldType.FullName, Attributes = field.Attributes.ToString(), CustomAttributes = field.CustomAttributes.Select(attribute => attribute.AttributeType.FullName) }),
        Properties = type.Properties.Select(property => new { property.Name, Type = property.PropertyType.FullName, Setter = property.SetMethod?.Name }),
        Methods = type.Methods.Where(method => !method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal)).Select(method => method.FullName),
        Initializers = type.Methods.Where(method => selector.Length > 1 ? method.Name == selector[1] : method.IsConstructor).Select(method => new { method.Name, IL = method.HasBody ? method.Body.Instructions.Select(instruction => instruction.ToString()).ToArray() : [] })
    }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
if (args[0] == "audit")
{
    using var framework = AssemblyDefinition.ReadAssembly(target);
    var types = AllTypes(framework.MainModule.Types).ToDictionary(type => type.FullName);
    var missing = new HashSet<string>();
    var checkedCount = 0;
    foreach (var reference in module.GetMemberReferences().Where(reference => reference.DeclaringType?.GetElementType().Scope?.Name == framework.Name.Name))
    {
        checkedCount++;
        var name = reference.DeclaringType.GetElementType().FullName;
        var found = false;
        while (types.TryGetValue(name, out var type))
        {
            found = reference switch
            {
                MethodReference method => type.Methods.Any(candidate => candidate.Name == method.Name && candidate.Parameters.Count == method.Parameters.Count
                    && candidate.Parameters.Select(parameter => Signature(parameter.ParameterType)).SequenceEqual(method.Parameters.Select(parameter => Signature(parameter.ParameterType)))),
                FieldReference field => type.Fields.Any(candidate => candidate.Name == field.Name),
                _ => false
            };
            if (found) break;
            name = type.BaseType?.GetElementType().FullName ?? "";
        }
        if (!found) missing.Add(reference.FullName);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { Game = assembly.Name.FullName, Framework = framework.Name.FullName, Checked = checkedCount,
        Missing = missing.OrderBy(value => value).ToArray() }, new JsonSerializerOptions { WriteIndented = true }));
    return missing.Count == 0 ? 0 : 2;
}
if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
    throw new NotSupportedException("Only fully managed IL assemblies may be prepared.");
var prepared = 0;
var skipped = new List<string>();
if (args[0] == "instrument")
{
    if(module.GetType("StardewValley.Menus.DialogueBox") is {} dialogue)
        PrepareDialogueText(module,dialogue);
    var attributeConstructor = module.ImportReference(typeof(OriginalBodyAttribute).GetConstructor([typeof(string), typeof(string)]));
    var compilerGeneratedConstructor = module.ImportReference(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes));
    var nonInstanced = module.GetType("StardewValley.NonInstancedStatic");
    if (nonInstanced is null && module.AssemblyReferences.FirstOrDefault(reference => reference.Name == "Stardew Valley") is { } gameReference)
        nonInstanced = resolver.Resolve(gameReference).MainModule.GetType("StardewValley.NonInstancedStatic");
    var nonInstancedConstructor = nonInstanced is null ? null : module.ImportReference(nonInstanced.Methods.Single(method => method.IsConstructor && method.Parameters.Count == 0));
    foreach (var type in AllTypes(module.Types).ToArray())
    {
        if (type.HasGenericParameters || HasGenericParent(type))
        {
            skipped.Add(type.FullName + ": generic declaring type");
            continue;
        }
        foreach (var method in type.Methods.ToArray())
        {
            if (!method.HasBody || method.IsConstructor || method.HasGenericParameters || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal))
                continue;
            if (method.CustomAttributes.Any(attribute => attribute.AttributeType.FullName == typeof(OriginalBodyAttribute).FullName))
                throw new InvalidOperationException("Assembly is already instrumented.");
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
            method.Body = new MethodBody(method);
            var il = method.Body.GetILProcessor();
            var patched = il.Create(OpCodes.Nop);
            il.Emit(OpCodes.Volatile);
            il.Emit(OpCodes.Ldsfld, slot);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Brtrue, patched);
            il.Emit(OpCodes.Pop);
            EmitArguments(il, method);
            il.Emit(OpCodes.Call, clone);
            il.Emit(OpCodes.Ret);
            il.Append(patched);
            EmitArguments(il, method);
            il.Emit(OpCodes.Callvirt, invoke);
            il.Emit(OpCodes.Ret);
            var attribute = new CustomAttribute(attributeConstructor);
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, bodyName));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, slotName));
            method.CustomAttributes.Add(attribute);
            prepared++;
        }
    }
}
else
{
    if (assembly.Name.Name != "0Harmony" || assembly.Name.Version != new Version(2, 4, 3, 0))
        throw new NotSupportedException("The platform backend currently targets the verified Harmony 2.4.3 binary only.");
    var install = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.Install)));
    var originalSource = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.OriginalSource)));
    var detour = module.GetType("HarmonyLib.PatchTools").Methods.Single(method => method.Name == "DetourMethod");
    detour.Body = new MethodBody(detour);
    var il = detour.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Call, install);
    il.Emit(OpCodes.Ret);

    var update = module.GetType("HarmonyLib.PatchFunctions").Methods.Single(method => method.Name == "UpdateWrapper");
    var instructions = update.Body.Instructions;
    var creator = instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj && instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "HarmonyLib.MethodCreatorConfig");
    var cursor = creator.Previous;
    while (cursor is not null && cursor.OpCode != OpCodes.Ldnull) cursor = cursor.Previous;
    if (cursor?.Previous?.OpCode != OpCodes.Ldarg_0)
        throw new InvalidOperationException("Unexpected Harmony replacement-source IL; refusing to alter it.");
    cursor.OpCode = OpCodes.Ldarg_0;
    update.Body.GetILProcessor().InsertAfter(cursor, Instruction.Create(OpCodes.Call, originalSource));
    // Harmony copies HasDefault to its dynamic replacement without copying
    // the constant. Mono then aborts while reflecting that malformed parameter
    // (e.g. GetToolLocation(bool = false)). Replacement delegates always receive
    // explicit arguments; retain defaults only on the real public game method.
    var create = module.GetType("HarmonyLib.MethodPatcherTools").Methods.Single(method => method.Name == "CreateDynamicMethod");
    var setAttributes = create.Body.Instructions.Single(instruction => instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "Mono.Cecil.ParameterDefinition" && reference.Name == "set_Attributes");
    var createIl = create.Body.GetILProcessor();
    createIl.InsertBefore(setAttributes, Instruction.Create(OpCodes.Ldc_I4, ~(int)ParameterAttributes.HasDefault));
    createIl.InsertBefore(setAttributes, Instruction.Create(OpCodes.And));
    // Managed dispatch uses MethodInfo identity, not a native entry address.
    // The normal Mono detour backend asks DynamicMethod for MethodHandle,
    // which is unavailable on .NET iOS's interpreter.
    var identifiable = module.GetType("HarmonyLib.AccessTools").Methods.Single(method => method.Name == "Identifiable");
    identifiable.Body = new MethodBody(identifiable);
    var identityIl = identifiable.Body.GetILProcessor();
    identityIl.Emit(OpCodes.Ldarg_0);identityIl.Emit(OpCodes.Ret);
    prepared = 4;
}
Directory.CreateDirectory(Path.GetDirectoryName(target)!);
var temporary = target + ".preparing";
assembly.Write(temporary);
File.Move(temporary, target, overwrite: true);
Console.WriteLine(JsonSerializer.Serialize(new { Source = source, Target = target, Prepared = prepared, Skipped = skipped }, new JsonSerializerOptions { WriteIndented = true }));
return 0;

static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> types)
{
    foreach (var type in types)
    {
        yield return type;
        foreach (var nested in AllTypes(type.NestedTypes)) yield return nested;
    }
}

static bool HasGenericParent(TypeDefinition type) => type.DeclaringType is { } parent && (parent.HasGenericParameters || HasGenericParent(parent));

// Scope the game's own font measurements and drawing at their dialogue call sites.
// This includes the first page, which the game measures inside its constructors.
static void PrepareDialogueText(ModuleDefinition module,TypeDefinition dialogue)
{
    var spriteText=module.GetType("StardewValley.BellsAndWhistles.SpriteText");
    var apply=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Apply))!);
    var enter=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Enter))!);
    var exit=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Exit))!);
    var getter=spriteText.Properties.Single(p=>p.Name=="FontPixelZoom").GetMethod;
    foreach(var ret in getter.Body.Instructions.Where(i=>i.OpCode==OpCodes.Ret).ToArray()){
        ret.OpCode=OpCodes.Call;ret.Operand=apply;
        getter.Body.GetILProcessor().InsertAfter(ret,Instruction.Create(OpCodes.Ret));
    }
    var wrappers=new Dictionary<string,MethodDefinition>();
    foreach(var method in dialogue.Methods.Where(m=>m.HasBody).ToArray())
    foreach(var ins in method.Body.Instructions){
        if(ins.OpCode!=OpCodes.Call || ins.Operand is not MethodReference target || target.DeclaringType.FullName!=spriteText.FullName
            || target.Name is not ("getWidthOfString" or "getHeightOfString" or "getSubstringBeyondHeight" or "drawString"))continue;
        if(!wrappers.TryGetValue(target.FullName,out var wrapper)){
            wrapper=new MethodDefinition("__StarDuo_DialogueText_"+wrappers.Count,Attr.Private|Attr.Static,target.ReturnType);
            foreach(var arg in target.Parameters)wrapper.Parameters.Add(new ParameterDefinition(arg.ParameterType));
            dialogue.Methods.Add(wrapper);wrappers.Add(target.FullName,wrapper);
            var il=wrapper.Body.GetILProcessor();
            il.Emit(OpCodes.Call,enter);
            var start=Instruction.Create(OpCodes.Nop);il.Append(start);
            EmitArguments(il,wrapper);il.Emit(OpCodes.Call,target);
            VariableDefinition? result=null;
            if(target.ReturnType.MetadataType!=MetadataType.Void){
                result=new VariableDefinition(target.ReturnType);wrapper.Body.Variables.Add(result);il.Emit(OpCodes.Stloc,result);
            }
            var done=Instruction.Create(OpCodes.Nop);il.Emit(OpCodes.Leave,done);
            var cleanup=Instruction.Create(OpCodes.Call,exit);il.Append(cleanup);il.Emit(OpCodes.Endfinally);
            il.Append(done);
            if(result!=null)il.Emit(OpCodes.Ldloc,result);
            il.Emit(OpCodes.Ret);
            wrapper.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally){
                TryStart=start,TryEnd=cleanup,HandlerStart=cleanup,HandlerEnd=done});
        }
        ins.Operand=wrapper;
    }
}

static void EmitArguments(ILProcessor il, MethodDefinition method)
{
    if (method.HasThis) il.Emit(OpCodes.Ldarg_0);
    foreach (var parameter in method.Parameters) il.Emit(OpCodes.Ldarg, parameter);
}

static string Signature(TypeReference type) => type switch
{
    GenericParameter parameter => (parameter.Type == GenericParameterType.Method ? "!!" : "!") + parameter.Position,
    ArrayType array => Signature(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]",
    GenericInstanceType generic => generic.ElementType.FullName + "<" + string.Join(",", generic.GenericArguments.Select(Signature)) + ">",
    ByReferenceType reference => Signature(reference.ElementType) + "&",
    PointerType pointer => Signature(pointer.ElementType) + "*",
    _ => type.FullName
};
