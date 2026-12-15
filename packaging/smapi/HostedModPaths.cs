using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Adapts desktop resource lookups in the SMAPI loader, without changing the files on disk.</summary>
public sealed class HostedModPaths
{
    // Different DLLs can share a name or even an MVID. Only the loader knows the
    // original file for this exact in-memory assembly (including private helpers).
    private static readonly ConditionalWeakTable<Assembly, string> Sources = new();
    private readonly ModuleDefinition module;
    private List<Instruction>? getters;

    private HostedModPaths(ModuleDefinition module) => this.module = module;

    internal static HostedModPaths? Create(ModuleDefinition module, bool enabled) =>
        enabled && !module.Assembly.Name.HasPublicKey && (module.Attributes & ModuleAttributes.StrongNameSigned) == 0
            ? new HostedModPaths(module) : null;

    internal static void Register(Assembly assembly, string path) => Sources.GetValue(assembly, _ => path);

    /// <summary>Keep native locations intact, including those of non-Mod assemblies.</summary>
    public static string Location(Assembly assembly)
    {
        string location = assembly.Location;
        return string.IsNullOrEmpty(location) && Sources.TryGetValue(assembly, out string? source) ? source : location;
    }

    // Old PC mods still use new Uri(assembly.CodeBase).LocalPath. For other
    // assemblies retain the framework's original return value or exception.
#pragma warning disable SYSLIB0012
    /// <summary>Get the source file URI for a rewritten Mod.</summary>
    public static string? CodeBase(Assembly assembly)
    {
        if (assembly is null)
            throw new NullReferenceException(); // preserve the original callvirt
        return Sources.TryGetValue(assembly, out string? source) && string.IsNullOrEmpty(assembly.Location)
            ? new Uri(source, UriKind.Absolute).AbsoluteUri : assembly.CodeBase;
    }
#pragma warning restore SYSLIB0012

    internal int ResourcePaths { get; private set; }
    internal int AssemblyPaths { get; private set; }
    internal int DesktopCalls { get; private set; }

    // WinForms isn't installed on iOS. Map only known calls before the SMAPI
    // member validator tries resolving them in the missing desktop assembly.
    // All validators still run on the replacement (and any unknown calls).
    internal bool BeforeValidation(Instruction instruction)
    {
        if (instruction.Operand is not MethodReference { DeclaringType.Namespace: "System.Windows.Forms" } method
            || !HostedDesktopApi.Rewrite(module, instruction, method))
            return false;
        DesktopCalls++;
        return true;
    }

    // Called during SMAPI's existing instruction walk, after its rewriters.
    internal void Inspect(Instruction instruction)
    {
        if (instruction.OpCode != OpCodes.Call && instruction.OpCode != OpCodes.Callvirt)
            return;
        if (instruction.Operand is not MethodReference method || method.HasGenericParameters)
            return;
        if (method.Name is "Start" or "GetFolderPath" && HostedDesktopApi.Rewrite(module, instruction, method))
        {
            DesktopCalls++;
            return;
        }
        if (method.ReturnType.MetadataType != MetadataType.String)
            return;

        if (instruction.OpCode == OpCodes.Callvirt && method.Name is "get_Location" or "get_CodeBase"
            && method.HasThis && !method.ExplicitThis && !method.HasParameters
            && method.DeclaringType.FullName == "System.Reflection.Assembly"
            // Don't make arbitrary assemblies look file-backed to Mod discovery
            // loops (e.g. Radiance's texture repair). Only resolve direct lookups.
            && instruction.Previous?.Operand is MethodReference source && source is
                { Name: "GetExecutingAssembly", DeclaringType.FullName: "System.Reflection.Assembly" }
                or { Name: "get_Assembly", DeclaringType.FullName: "System.Type" }
            && IsFramework(method.DeclaringType))
        {
            (getters ??= new()).Add(instruction);
            return;
        }

        // Accept a literal assets/i18n subtree in a two-to-four string overload.
        // The filename may be a simple variable. Don't walk through calls, array
        // initializers, arbitrary IO or a computed path to guess its directory.
        if (instruction.OpCode != OpCodes.Call || method.Name is not ("Combine" or "Join")
            || method.HasThis || method.DeclaringType.FullName != "System.IO.Path"
            || method.Parameters.Count is < 2 or > 4 || !IsFramework(method.DeclaringType))
            return;
        foreach (var parameter in method.Parameters)
            if (parameter.ParameterType.MetadataType != MetadataType.String)
                return;

        var cursor = instruction.Previous;
        for (int i = method.Parameters.Count - 1; i > 0 && cursor != null; i--, cursor = cursor.Previous)
        {
            if (cursor.OpCode.Code is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1
                or Code.Ldloc_2 or Code.Ldloc_3 or Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0
                or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3)
                continue;
            if (cursor.OpCode != OpCodes.Ldstr || cursor.Operand is not string value)
                return;
            if (!SafeRelative(value)) return;
            bool startsTree = value.StartsWith(@"assets\", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith(@"i18n\", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("i18n/", StringComparison.OrdinalIgnoreCase)
                || value.Equals("assets", StringComparison.OrdinalIgnoreCase)
                || value.Equals("i18n", StringComparison.OrdinalIgnoreCase);
            if (!startsTree) continue;
            for (; cursor != instruction; cursor = cursor.Next)
            {
                if (cursor.OpCode == OpCodes.Ldstr && cursor.Operand is string part && part.Contains('\\'))
                {
                    cursor.Operand = part.Replace('\\', '/');
                    ResourcePaths++;
                }
            }
            return;
        }
    }

    private static bool SafeRelative(string value)
    {
        if (value.Length == 0 || value.Contains(':') || value.Contains('\0')) return false;
        foreach (var part in value.Split('/', '\\'))
            if (part is "" or "." or "..") return false;
        return true;
    }

    private static bool IsFramework(TypeReference type) =>
        type.Scope is AssemblyNameReference { Name: "System.Runtime" or "System.Private.CoreLib" or "mscorlib"
            or "netstandard" or "System.Reflection" or "System.IO.FileSystem", PublicKeyToken.Length: 8 };

    internal bool Finish(bool alreadyRewritten)
    {
        // Don't turn a normal, file-loaded Mod into a byte-loaded one solely
        // because it reads its own Location. SpaceCore's special call is already
        // routed to the original Steam symbol image before this pass.
        if (!alreadyRewritten && ResourcePaths == 0 && DesktopCalls == 0)
            return false;
        if (getters != null)
        {
            foreach (var instruction in getters)
            {
                var method = (MethodReference)instruction.Operand;
                string name = method.Name == "get_Location" ? nameof(Location) : nameof(CodeBase);
                instruction.OpCode = OpCodes.Call;
                instruction.Operand = module.ImportReference(typeof(HostedModPaths).GetMethod(name)!);
                AssemblyPaths++;
            }
            getters = null;
        }
        return ResourcePaths + AssemblyPaths + DesktopCalls > 0;
    }
}
