using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

internal static class RadianceWeatherCompatibility
{
    private static readonly Guid SupportedModule = new("bf64b030-137e-4f1f-8983-e9ccc9ed5359");

    internal static bool TryApply(string modId, ModuleDefinition module)
    {
        if (modId != "phuicmt.SDVRadiance" || module.Mvid != SupportedModule || !OperatingSystem.IsIOS())
            return false;

        var weather = module.GetType("SDVRadiance.PrecipitationSystem");
        var screen = weather.NestedTypes.Single(type => type.Name == "ScreenPrecipitation");
        var draw = weather.Methods.Single(method => method.Name == "DrawSkyGroup");
        foreach (string kind in new[] { "Rain", "Snow" })
        {
            var step = weather.Methods.Single(method => method.Name == "Step" + kind);
            step.Body.SimplifyMacros();
            var capacity = step.Body.Instructions.Single(instruction => IsArrayLength(instruction, kind));
            if (capacity.Previous.Previous.Operand is not VariableDefinition index)
                throw new InvalidOperationException("Unable to find the SDV-Radiance weather index.");
            var threshold = step.Body.Instructions.Single(instruction =>
                instruction.OpCode == OpCodes.Ldc_R4 && Equals(instruction.Operand, 0.002f));
            var activeBranch = threshold.Next;
            if (activeBranch.OpCode != OpCodes.Bgt_Un || activeBranch.Operand is not Instruction active)
                throw new InvalidOperationException("Unable to find the active SDV-Radiance weather branch.");

            // The simulation already checks every entry and skips fully faded
            // particles. Record the last candidate so each of the three draw
            // layers scans only that prefix. Alpha, order and spacing are unchanged.
            var end = new FieldDefinition("StarDuo" + kind + "DrawEnd", FieldAttributes.Assembly, module.TypeSystem.Int32);
            screen.Fields.Add(end);
            var il = step.Body.GetILProcessor();
            var first = step.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(first, il.Create(OpCodes.Stfld, end));

            var recordEnd = il.Create(OpCodes.Ldarg_0);
            activeBranch.Operand = recordEnd;
            il.InsertBefore(active, recordEnd);
            il.InsertBefore(active, il.Create(OpCodes.Ldloc, index));
            il.InsertBefore(active, il.Create(OpCodes.Ldc_I4_1));
            il.InsertBefore(active, il.Create(OpCodes.Add));
            il.InsertBefore(active, il.Create(OpCodes.Stfld, end));
            step.Body.OptimizeMacros();

            var drawCapacity = draw.Body.Instructions.Single(instruction => IsArrayLength(instruction, kind));
            drawCapacity.Operand = end;
            foreach (var conversion in new[] { drawCapacity.Next, drawCapacity.Next.Next })
                conversion.OpCode = OpCodes.Nop;
        }
        return true;
    }

    private static bool IsArrayLength(Instruction instruction, string array) =>
        instruction.OpCode == OpCodes.Ldfld && instruction.Operand is FieldReference field && field.Name == array
        && instruction.Next?.OpCode == OpCodes.Ldlen && instruction.Next.Next?.OpCode == OpCodes.Conv_I4;
}
