using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

// Use the same typed managed dispatch as the precompiled game. Only prepare targets
// identified by local patch declarations or explicit Harmony lookup sites.
internal static class HostedHarmonyCompatibility
{
    private const string Mapping = "StarDuo.ModRuntime.OriginalBodyAttribute";

    internal static int Prepare(ModuleDefinition module)
    {
        if (module.Assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0
            || !module.AssemblyReferences.Any(a => a.Name == "0Harmony" && a.Version.Major == 2))
            return 0;

        var targets = new HashSet<MethodDefinition>();
        foreach (var type in module.GetTypes())
        {
            ReadLocalTargets(type, module, targets);
            foreach (var method in type.Methods)
            {
                ReadLocalTargets(method, module, targets);
                ReadPatchSites(method, module, targets);
                if (method.IsStatic && method.HasCustomAttributes &&
                    method.CustomAttributes.Any(a => IsHarmony(a, "HarmonyReversePatch")))
                    targets.Add(method);
            }
        }

        int prepared = 0;
        MethodReference? attribute = null, generated = null;
        foreach (var method in targets)
        {
            if (!Eligible(method))
                continue;
            attribute ??= module.ImportReference(Type.GetType(Mapping + ", StarDuo.ModRuntime", true)!
                .GetConstructor([typeof(string), typeof(string)])!);
            generated ??= module.ImportReference(typeof(CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!);
            PreparedEntry.Add(method, attribute, generated);
            prepared++;
        }
        return prepared;
    }

    private static bool IsHarmony(CustomAttribute a, string name) =>
        a.AttributeType.Name == name && a.AttributeType.Namespace == "HarmonyLib"
        && a.AttributeType.Scope is AssemblyNameReference { Name: "0Harmony", Version.Major: 2 };

    private static void ReadLocalTargets(ICustomAttributeProvider provider, ModuleDefinition module,
        HashSet<MethodDefinition> targets)
    {
        if (!provider.HasCustomAttributes)
            return;
        foreach (var a in provider.CustomAttributes)
        {
            if (!IsHarmony(a, "HarmonyPatch") || a.Constructor.Parameters.Count is < 1 or > 4)
                continue;
            try
            {
                var args = a.ConstructorArguments;
                int index = 0;
                TypeReference? owner;
                if (args[0].Type.FullName == "System.Type")
                    owner = args[index++].Value as TypeReference;
                else if (args.Count == 3 && args[0].Value is string fullName &&
                    args[1].Type.MetadataType == MetadataType.String && args[2].Type.FullName == "HarmonyLib.MethodType")
                {
                    // HarmonyPatch(string typeName, string methodName, MethodType).
                    // Never search loaded assemblies or infer a short class name.
                    owner = LocalType(module, fullName);
                    index++;
                }
                else if (args[0].Type.MetadataType == MetadataType.String)
                    owner = SplitOwner(provider);
                else continue;
                if (owner == null || owner.Scope != module || index >= args.Count
                    || args[index++].Value is not string name || module.GetType(owner.FullName) is not { } type)
                    continue;
                CustomAttributeArgument[]? signature = null, modifiers = null;
                if (index < args.Count)
                {
                    var extra = args[index++];
                    if (extra.Type.FullName == "System.Type[]" && extra.Value is CustomAttributeArgument[] types)
                        signature = types;
                    else if (extra.Type.FullName == "HarmonyLib.MethodType" && extra.Value is int kind && kind is 0 or 1 or 2)
                        name = kind == 1 ? "get_" + name : kind == 2 ? "set_" + name : name;
                    else continue;
                }
                if (index < args.Count)
                {
                    if (signature == null || index+1 != args.Count || args[index].Type.FullName != "HarmonyLib.ArgumentType[]"
                        || args[index].Value is not CustomAttributeArgument[] mods || mods.Length != signature.Length)
                        continue;
                    modifiers = mods;
                }
                // Harmony allows the declaring type, member name and overload
                // signature in separate annotations, in any order. Never pick
                // an overload when more than one signature is in scope.
                if (signature == null && !ReadSplitSignature(provider, out signature, out modifiers))
                    continue;
                var matches = type.Methods.Where(m => m.Name == name && Matches(m, signature, modifiers)).Take(2).ToArray();
                if (matches.Length == 1) targets.Add(matches[0]);
            }
            catch (AssemblyResolutionException) { /* Unresolved enum metadata: leave it to SMAPI. */ }
        }
    }

    private static bool ReadSplitSignature(ICustomAttributeProvider provider,
        out CustomAttributeArgument[]? types, out CustomAttributeArgument[]? variations)
    {
        types = variations = null;
        for (ICustomAttributeProvider? scope = provider; scope != null; scope = (scope as MethodDefinition)?.DeclaringType)
        {
            foreach (var attribute in scope.CustomAttributes)
            {
                if (!IsHarmony(attribute, "HarmonyPatch") || attribute.Constructor.Parameters.Count == 0
                    || attribute.Constructor.Parameters[0].ParameterType.FullName != "System.Type[]")
                    continue;
                var args = attribute.ConstructorArguments;
                if (types != null || args.Count is < 1 or > 2 || args[0].Value is not CustomAttributeArgument[] signature)
                    return false;
                types = signature;
                if (args.Count == 2)
                {
                    if (args[1].Type.FullName != "HarmonyLib.ArgumentType[]"
                        || args[1].Value is not CustomAttributeArgument[] modes || modes.Length != types.Length)
                        return false;
                    variations = modes;
                }
            }
        }
        return true;
    }

    private static TypeReference? SplitOwner(ICustomAttributeProvider provider)
    {
        // [HarmonyPatch(typeof(T))] may live on the enclosing patch class.
        // Don't combine declarations when multiple owners are specified.
        var scope = provider is MethodDefinition method ? method.DeclaringType : provider;
        TypeReference? result = null;
        foreach (var a in scope.CustomAttributes)
        {
            if (!IsHarmony(a, "HarmonyPatch") || a.Constructor.Parameters.Count == 0
                || a.Constructor.Parameters[0].ParameterType.FullName != "System.Type") continue;
            if (result != null || a.Constructor.Parameters.Count != 1) return null;
            result = a.ConstructorArguments[0].Value as TypeReference;
        }
        return result;
    }

    private static bool Matches(MethodDefinition method, CustomAttributeArgument[]? types, CustomAttributeArgument[]? variations)
    {
        if (types == null) return true;
        if (method.Parameters.Count != types.Length) return false;
        for (int i = 0; i < types.Length; i++)
        {
            var actual = method.Parameters[i].ParameterType;
            // Harmony ArgumentType.Normal, Ref, Out. Pointer signatures stay unsupported.
            if (variations != null)
            {
                if (variations[i].Value is not int kind || kind is < 0 or > 2) return false;
                if (kind != 0)
                {
                    if (actual is not ByReferenceType reference) return false;
                    actual = reference.ElementType;
                }
            }
            if (types[i].Value is not TypeReference t || t.FullName != actual.FullName || t.Scope?.Name != actual.Scope?.Name)
                return false;
        }
        return true;
    }

    // Harmony builds replacements at run time, after the Mod DLL has been
    // loaded. Reserve typed entries for the named candidates now. Actual
    // overload resolution, patch priority and installation stay with Harmony.
    private static void ReadPatchSites(MethodDefinition method, ModuleDefinition module, HashSet<MethodDefinition> targets)
    {
        if (!method.HasBody || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal))
            return;
        bool provider = method.CustomAttributes.Any(a => IsHarmony(a, "HarmonyTargetMethod") || IsHarmony(a, "HarmonyTargetMethods"))
            || (method.Name is "TargetMethod" or "TargetMethods" && method.DeclaringType.CustomAttributes.Any(a => IsHarmony(a, "HarmonyPatch")));
        if (provider && method.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName ==
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute") is { } iterator
            && iterator.ConstructorArguments[0].Value is TypeReference state && state.Scope == module
            && module.GetType(state.FullName)?.Methods.FirstOrDefault(m => m.Name == "MoveNext" && m.HasBody) is { } move)
            ReadLookups(move, module, targets, true);
        if (provider || method.Body.Instructions.Any(i => i.Operand is MethodReference
            { DeclaringType.FullName: "HarmonyLib.Harmony", DeclaringType.Scope: AssemblyNameReference
                { Name: "0Harmony", Version.Major: 2 }, Name: "Patch" or "ReversePatch" or "CreateReversePatcher" }))
            ReadLookups(method, module, targets, provider);
    }

    private static TypeDefinition? LocalType(ModuleDefinition module, string name) =>
        name.Contains('.') && name.IndexOfAny([',','[',']',':','/']) < 0
            ? module.GetType(name.Replace('+','/')) : null;

    private static bool AccessToolsCall(Instruction? instruction, out MethodReference call)
    {
        if (instruction?.OpCode == OpCodes.Call && instruction.Operand is MethodReference
            { HasThis: false, DeclaringType.FullName: "HarmonyLib.AccessTools",
              DeclaringType.Scope: AssemblyNameReference { Name: "0Harmony", Version.Major: 2 } } method &&
            method.Parameters.Count > 0 && method.Parameters[0].ParameterType.MetadataType == MetadataType.String)
        {
            call = method;
            return true;
        }
        call = null!;
        return false;
    }

    private static bool Handler(Instruction lookup) =>
        lookup.Next?.OpCode.Code is Code.Stsfld or Code.Stfld ||
        lookup.Next?.Operand is MethodReference { DeclaringType.FullName: "HarmonyLib.HarmonyMethod" }
            or MethodReference { DeclaringType.FullName: "HarmonyLib.Harmony", Name: "ReversePatch" };

    private static void ReadNamedMember(Instruction first, string text, ModuleDefinition module,
        HashSet<MethodDefinition> targets, bool provider)
    {
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length-1 || colon != text.LastIndexOf(':')) return;
        var next = first.Next;
        bool defaults = next?.OpCode == OpCodes.Ldnull && next.Next?.OpCode == OpCodes.Ldnull;
        if (defaults) next = next!.Next?.Next;
        if (!AccessToolsCall(next,out var lookup) || (!provider && Handler(next!)) ||
            LocalType(module,text[..colon]) is not { } type) return;
        string name = text[(colon+1)..];
        if (defaults && lookup.Name is ("Method" or "DeclaredMethod"))
        {
            if (lookup.Parameters.Count != 3 || lookup.Parameters[1].ParameterType.FullName != "System.Type[]" ||
                lookup.Parameters[2].ParameterType.FullName != "System.Type[]") return;
        }
        else if (defaults || lookup.Parameters.Count != 1) return;
        else if (lookup.Name is "PropertyGetter" or "DeclaredPropertyGetter") name = "get_" + name;
        else if (lookup.Name is "PropertySetter" or "DeclaredPropertySetter") name = "set_" + name;
        else return;
        var matches = type.Methods.Where(m => m.Name == name).Take(2).ToArray();
        if (matches.Length == 1) targets.Add(matches[0]);
    }

    private static void ReadLookups(MethodDefinition site, ModuleDefinition module, HashSet<MethodDefinition> targets, bool provider)
    {
        foreach (var first in site.Body.Instructions)
        {
            // Match typeof(LocalType), "Member", [parameter types]. No assembly
            // resolution, execution of selectors or analysis across branches.
            TypeDefinition? type;
            if (first.OpCode == OpCodes.Ldstr && first.Operand is string text)
            {
                if (!AccessToolsCall(first.Next,out var call) || call.Name != "TypeByName" || call.Parameters.Count != 1)
                {
                    ReadNamedMember(first,text,module,targets,provider);
                    continue;
                }
                type = LocalType(module,text);
            }
            else if (first.OpCode == OpCodes.Ldtoken && first.Operand is TypeReference owner && owner.Scope == module
                && first.Next?.Operand is MethodReference { Name: "GetTypeFromHandle", DeclaringType.FullName: "System.Type" })
                type = module.GetType(owner.FullName);
            else continue;
            if (type == null || first.Next?.Next is not { } member) continue;
            // A TargetMethods iterator often loops through a short array of
            // member names. Bound variable lookups to names in this selector.
            string? name = member.OpCode == OpCodes.Ldstr ? member.Operand as string : null;
            if (name == null && (!provider || member.OpCode.Code is not
                (Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3)))
                continue;
            int remaining = 48;
            for (var cursor = member.Next; cursor != null && remaining-- > 0; cursor = cursor.Next)
            {
                if (cursor.OpCode.Code is Code.Nop or Code.Ldnull or Code.Dup or Code.Ldtoken or Code.Newarr
                    or Code.Stelem_Ref or Code.Ldsfld or Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1
                    or Code.Ldloc_2 or Code.Ldloc_3 || cursor.OpCode.Name.StartsWith("ldc.i4", StringComparison.Ordinal))
                    continue;
                if (cursor.OpCode.Code is not (Code.Call or Code.Callvirt) || cursor.Operand is not MethodReference lookup)
                    break;
                if (lookup is { DeclaringType.FullName: "System.Type", Name: "GetTypeFromHandle" }
                    or { DeclaringType.FullName: "System.Array", Name: "Empty" }) continue;
                string prefix = "";
                if (lookup.DeclaringType.FullName == "HarmonyLib.AccessTools"
                    && lookup.DeclaringType.Scope is AssemblyNameReference { Name: "0Harmony", Version.Major: 2 }
                    && lookup.Parameters.Count >= 2 && lookup.Parameters[0].ParameterType.FullName == "System.Type"
                    && lookup.Parameters[1].ParameterType.MetadataType == MetadataType.String)
                {
                    if (lookup.Name is "PropertyGetter" or "DeclaredPropertyGetter") prefix = "get_";
                    else if (lookup.Name is "PropertySetter" or "DeclaredPropertySetter") prefix = "set_";
                    else if (lookup.Name is not ("Method" or "DeclaredMethod")) break;
                }
                else if (lookup is not { DeclaringType.FullName: "System.Type", Name: "GetMethod", HasThis: true })
                    break;
                // Looking up a prefix/postfix in the same installer is common.
                // Its MethodInfo goes into a HarmonyMethod, not the original slot.
                // ReversePatch's final argument is a transpiler, also not a target.
                if (!provider && Handler(cursor))
                    break;
                var names = name != null ? [prefix + name] : site.Body.Instructions
                    .Where(i => i.OpCode == OpCodes.Ldstr).Select(i => prefix + (string)i.Operand)
                    .Distinct(StringComparer.Ordinal).Take(33).ToArray();
                if (names.Length <= 32)
                    foreach (var candidate in type.Methods)
                        if (names.Contains(candidate.Name)) targets.Add(candidate);
                break;
            }
        }
    }

    private static bool Eligible(MethodDefinition method)
    {
        if (!method.HasBody || method.IsConstructor || method.HasGenericParameters || method.IsAbstract
            || method.IsPInvokeImpl || (method.IsSpecialName && !method.IsGetter && !method.IsSetter)
            || method.CallingConvention != MethodCallingConvention.Default
            || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal)
            || method.ReturnType.IsByReference || !SafeType(method.ReturnType)
            || method.Parameters.Any(p => !SafeType(p.ParameterType))
            || method.CustomAttributes.Any(a => a.AttributeType.FullName == Mapping))
            return false;

        for (var owner = method.DeclaringType; owner != null; owner = owner.DeclaringType)
            if (owner.HasGenericParameters || owner.IsInterface || owner.IsValueType)
                return false;
        string token = method.MetadataToken.ToInt32().ToString("x8");
        return !method.DeclaringType.Methods.Any(m => m.Name == "__StarDuo_Original_" + token)
            && !method.DeclaringType.Fields.Any(f => f.Name == "__StarDuo_Detour_" + token)
            && !method.DeclaringType.NestedTypes.Any(t => t.Name == "__StarDuo_Delegate_" + token);
    }

    private static bool SafeType(TypeReference type)
    {
        if (type is ByReferenceType byReference)
            type = byReference.ElementType;
        return !type.ContainsGenericParameter && type.MetadataType is not
            (MetadataType.Pointer or MetadataType.FunctionPointer or MetadataType.TypedByReference)
            && type.FullName is not ("System.IntPtr&" or "System.TypedReference")
            && !type.FullName.StartsWith("System.Span`1", StringComparison.Ordinal)
            && !type.FullName.StartsWith("System.ReadOnlySpan`1", StringComparison.Ordinal);
    }
}
