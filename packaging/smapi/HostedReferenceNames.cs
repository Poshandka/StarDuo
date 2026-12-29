using System;
using System.Collections.Generic;
using Mono.Cecil;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Cheap necessary conditions for a hit in a SMAPI full-name map.</summary>
internal sealed class HostedReferenceNames
{
    internal static readonly bool Enabled = OperatingSystem.IsIOS()
        && Environment.GetEnvironmentVariable("STARDUO_FULL_REFERENCE_NAMES") != "1";

    // Only used with the audited 4.5.2 handlers. A type is a MemberReference too.
    // Never skip an unresolved member, call site or nonstandard operand.
    internal static bool PlainOperand(object? operand) => operand is null or string or int or long or float or double
        or sbyte or byte or Mono.Cecil.Cil.Instruction or Mono.Cecil.Cil.Instruction[]
        or Mono.Cecil.Cil.VariableDefinition or ParameterDefinition;

    private bool hasGeneric, hasArray, unknownMembers;
    private readonly HashSet<string> members = new(StringComparer.Ordinal);

    internal void AddType(string name)
    {
        hasGeneric |= name.Contains('<');
        hasArray |= name.Contains('[');
    }

    internal bool PossibleType(TypeReference type)
    {
        // These two sealed Cecil specifications always format with delimiters.
        // Keep other specifications, open definitions and incomplete references.
        if (type is GenericInstanceType generic && generic.HasGenericArguments)
            return hasGeneric;
        return type is not ArrayType || hasArray;
    }

    internal void AddMember(string signature)
    {
        // Both the exact Cecil signature and SMAPI's open generic fallback
        // contain "::Name". Ambiguous mappings must never cause a false miss.
        int i = signature.IndexOf("::", StringComparison.Ordinal);
        if (i <= 0 || signature.IndexOf("::", i + 1, StringComparison.Ordinal) >= 0)
        {
            unknownMembers = true;
            return;
        }
        string name = signature.Substring(i + 2);
        int end = name.AsSpan().IndexOfAny('(', '<');
        if (end >= 0) name = name.Substring(0, end);
        members.Add(name);
    }

    internal bool PossibleMember(MemberReference member)
    {
        if (unknownMembers)
            return true;
        Type kind = member.GetType();
        if (kind != typeof(MethodReference) && kind != typeof(MethodDefinition)
            && kind != typeof(GenericInstanceMethod) && kind != typeof(FieldReference)
            && kind != typeof(FieldDefinition))
            return true;
        if (member.DeclaringType == null)
            return true;
        string name = member.Name;
        return string.IsNullOrEmpty(name) || name.AsSpan().IndexOfAny('(', '<') >= 0 || members.Contains(name);
    }
}
