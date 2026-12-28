using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewValley.TerrainFeatures;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Transparency Settings looks up the same instance field on every mature tree.
/// Reuse only the binding. The mod still runs its own guards, distance checks,
/// per-screen fade and SetValue on every tick, including after another writer.</summary>
public static class HostedTreeTransparency
{
    internal static bool Prepare(string id, string? version, ModuleDefinition image)
    {
        if (id != "Esca.TransparencySettings" || version != "1.2.1" ||
            image.Mvid != new Guid("9e72db93-3e86-4300-b254-10d4783f3ae3"))
            return false;
        if (Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") == "mods-missing" &&
            Environment.GetEnvironmentVariable("STARDUO_QA_TREE_ALPHA") == "original")
            return false;

        var tick = image.GetType("TransparencySettings.HarmonyPatch_TreeTransparency")?.Methods
            .SingleOrDefault(m => m.IsStatic && m.HasBody && m.Name == "Tree_updateTick" &&
                m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == typeof(Tree).FullName);
        if (tick == null) return false;
        var sites = tick.Body.Instructions.Where(i =>
            i.OpCode == OpCodes.Callvirt &&
            i.Operand is GenericInstanceMethod { Name: "GetField", DeclaringType.FullName: "StardewModdingAPI.IReflectionHelper" } call &&
            call.GenericArguments.Count == 1 && call.GenericArguments[0].MetadataType == MetadataType.Single &&
            call.Parameters.Count == 3 && call.Parameters[0].ParameterType.MetadataType == MetadataType.Object &&
            call.Parameters[1].ParameterType.MetadataType == MetadataType.String &&
            call.Parameters[2].ParameterType.MetadataType == MetadataType.Boolean &&
            i.Previous?.OpCode == OpCodes.Ldc_I4_1 &&
            i.Previous.Previous?.OpCode == OpCodes.Ldstr && i.Previous.Previous.Operand is "alpha" &&
            i.Previous.Previous.Previous?.OpCode == OpCodes.Ldarg_0).ToArray();
        if (sites.Length != 1) return false;

        // Same stack shape and instruction length. Keep the original exception handler.
        sites[0].OpCode = OpCodes.Call;
        sites[0].Operand = image.ImportReference(typeof(HostedTreeTransparency).GetMethod(nameof(Alpha))!);
        return true;
    }

    private sealed record Binding(IReflectionHelper Helper, IReflectedField<float> Field);
    private static readonly ConditionalWeakTable<Tree, Binding> Fields = new();

    /// <summary>Resolve the original SMAPI field for a single live tree.</summary>
    public static IReflectedField<float> Alpha(IReflectionHelper helper, object target, string name, bool required)
    {
        if (target is not Tree tree || tree.GetType() != typeof(Tree) || name != "alpha" || !required ||
            Context.IsMultiplayer)
            return helper.GetField<float>(target, name, required);

        if (Fields.TryGetValue(tree, out var cached) && ReferenceEquals(cached.Helper, helper))
            return cached.Field;

        // Let SMAPI resolve the field and enforce access first. Do not retain
        // mod-defined wrappers or a binding across a change of reflection helper.
        var field = helper.GetField<float>(target, name, required);
        if (helper.GetType().Assembly == typeof(IReflectionHelper).Assembly &&
            helper.GetType().FullName == "StardewModdingAPI.Framework.ModHelpers.ReflectionHelper" &&
            field.FieldInfo.DeclaringType == typeof(Tree) && field.FieldInfo.FieldType == typeof(float))
            Fields.AddOrUpdate(tree, new Binding(helper, field));
        return field;
    }
}
