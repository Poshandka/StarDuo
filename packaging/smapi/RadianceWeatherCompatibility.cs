using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

internal static class RadianceWeatherCompatibility
{
    internal static readonly Guid SupportedModule = StarDuo.Compatibility.LightingModules.Radiance;

    internal static bool TryApply(string modId, ModuleDefinition module)
    {
        if (modId != "phuicmt.SDVRadiance" || module.Mvid != SupportedModule || !OperatingSystem.IsIOS()
            || !RadiancePerformanceCompatibility.Verified(module))
            return false;

        LightingKernelCompatibility.BindTileReads(module, StardewModdingAPI.Framework.Content.HostedTileProperties.ReadProbe, dynamicShader: false);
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
            LimitSimulationToSpawnedSlots(step, screen, kind, capacity);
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
        SkipIdleSmoothing(module);
        return true;
    }

    private static void LimitSimulationToSpawnedSlots(MethodDefinition step, TypeDefinition screen, string kind, Instruction capacity)
    {
        // Seeding sets every alpha to zero. Only slots below targetCount can ever
        // gain alpha. Keep the high-water mark so faded particles still receive
        // precisely the original simulation when the weather or viewport changes.
        var module = step.Module;
        var high = new FieldDefinition("StarDuo" + kind + "SimEnd", FieldAttributes.Assembly, module.TypeSystem.Int32);
        screen.Fields.Add(high);
        var il = step.Body.GetILProcessor();
        var first = step.Body.Instructions[0];
        void AtStart(Instruction instruction) => il.InsertBefore(first, instruction);
        AtStart(il.Create(OpCodes.Ldarg_0));
        AtStart(il.Create(OpCodes.Ldarg_0));
        AtStart(il.Create(OpCodes.Ldfld, high));
        AtStart(il.Create(OpCodes.Ldarg, step.Parameters.Single(parameter => parameter.Name == "targetCount")));
        AtStart(il.Create(OpCodes.Ldarg_0));
        AtStart(il.Create(OpCodes.Ldfld, (FieldReference)capacity.Operand));
        AtStart(il.Create(OpCodes.Ldlen));
        AtStart(il.Create(OpCodes.Conv_I4));
        AtStart(il.Create(OpCodes.Call, module.ImportReference(typeof(Math).GetMethod(nameof(Math.Min), [typeof(int), typeof(int)])!)));
        AtStart(il.Create(OpCodes.Call, module.ImportReference(typeof(Math).GetMethod(nameof(Math.Max), [typeof(int), typeof(int)])!)));
        AtStart(il.Create(OpCodes.Stfld, high));
        capacity.Operand = high;
        capacity.Next.OpCode = OpCodes.Nop;
        capacity.Next.Next.OpCode = OpCodes.Nop;

        if (kind == "Rain")
        {
            // The shared wind changes before StepRain. All drops in this step
            // have the same slant, including a change from the in-game tuner.
            var call = step.Body.Instructions.Single(instruction => instruction.Operand is MethodReference { Name: "SlantedWind" });
            var wind = new VariableDefinition(module.TypeSystem.Single);
            step.Body.Variables.Add(wind);
            AtStart(il.Create(OpCodes.Ldarg, step.Parameters.Single(parameter => parameter.Name == "rainSlant")));
            AtStart(il.Create(OpCodes.Call, (MethodReference)call.Operand));
            AtStart(il.Create(OpCodes.Stloc, wind));
            call.Previous.OpCode = OpCodes.Ldloc;
            call.Previous.Operand = wind;
            call.OpCode = OpCodes.Nop;
            call.Operand = null;
        }
    }

    private static void SkipIdleSmoothing(ModuleDefinition module)
    {
        var sheets = module.GetType("SDVRadiance.SheetUpscaler");
        var neighbours = module.GetType("SDVRadiance.MapTileNeighbours");
        var enabled = sheets.Fields.Single(field => field.Name == "Enabled");
        var recording = neighbours.Fields.Single(field => field.Name == "Recording");
        var watched = sheets.Fields.Single(field => field.Name == "WatchedPixel");
        var vector = sheets.Methods.Single(method => method.Name == "DrawVectorScale_Prefix");
        var hasValue = (MethodReference)vector.Body.Instructions.Single(instruction =>
            instruction.Previous?.Operand is FieldReference field && field.FullName == watched.FullName
            && instruction.Operand is MethodReference { Name: "get_HasValue" }).Operand;

        // These are the same live conditions used below. A tile prefix and
        // finalizer both clear _tile, so nested draws must also see a null
        // tile before the pair can be treated as having no effect.
        var sheetsIdle = SpriteDrawCompatibility.Predicate(sheets, "__StarDuo_SheetsIdle");
        var check = sheetsIdle.Body.GetILProcessor();
        var busy = check.Create(OpCodes.Ldc_I4_0);
        check.Emit(OpCodes.Ldsfld, enabled);
        check.Emit(OpCodes.Brtrue_S, busy);
        check.Emit(OpCodes.Ldsfld, recording);
        check.Emit(OpCodes.Brtrue_S, busy);
        check.Emit(OpCodes.Ldsflda, watched);
        check.Emit(OpCodes.Call, hasValue);
        check.Emit(OpCodes.Ldc_I4_0);
        check.Emit(OpCodes.Ceq);
        check.Emit(OpCodes.Ret);
        check.Append(busy);
        check.Emit(OpCodes.Ret);

        check = SpriteDrawCompatibility.Predicate(neighbours, "__StarDuo_TileIdle").Body.GetILProcessor();
        busy = check.Create(OpCodes.Ldc_I4_0);
        check.Emit(OpCodes.Ldsfld, neighbours.Fields.Single(field => field.Name == "_tile"));
        check.Emit(OpCodes.Brtrue_S, busy);
        check.Emit(OpCodes.Call, sheetsIdle);
        check.Emit(OpCodes.Ret);
        check.Append(busy);
        check.Emit(OpCodes.Ret);

        foreach (var hook in new[] { vector, sheets.Methods.Single(method => method.Name == "DrawDestination_Prefix"),
                    neighbours.Methods.Single(method => method.Name == "DrawTile_Prefix") })
        {
            // These hooks collect tile coordinates solely for sheet smoothing
            // and the mod's pixel inspector. Other mods' Harmony hooks still run.
            var body = hook.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var first = body.Instructions[0];
            void Add(Instruction instruction) => il.InsertBefore(first, instruction);
            Add(il.Create(OpCodes.Ldsfld, enabled));
            Add(il.Create(OpCodes.Brtrue, first));
            Add(il.Create(OpCodes.Ldsfld, recording));
            Add(il.Create(OpCodes.Brtrue, first));
            Add(il.Create(OpCodes.Ldsflda, watched));
            Add(il.Create(OpCodes.Call, hasValue));
            Add(il.Create(OpCodes.Brtrue, first));
            if (hook.DeclaringType == neighbours)
            {
                Add(il.Create(OpCodes.Ldnull));
                Add(il.Create(OpCodes.Stsfld, neighbours.Fields.Single(field => field.Name == "_tile")));
            }
            Add(il.Create(OpCodes.Ret));
            body.OptimizeMacros();
        }
    }

    private static bool IsArrayLength(Instruction instruction, string array) =>
        instruction.OpCode == OpCodes.Ldfld && instruction.Operand is FieldReference field && field.Name == array
        && instruction.Next?.OpCode == OpCodes.Ldlen && instruction.Next.Next?.OpCode == OpCodes.Conv_I4;
}
