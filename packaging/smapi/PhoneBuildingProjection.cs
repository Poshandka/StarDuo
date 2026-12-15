using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Keeps horizontal parallax consistent for painted roofs, their side walls and occlusion bounds.</summary>
internal static class PhoneBuildingProjection
{
    internal static void Apply(ModuleDefinition module, TypeDefinition renderer, TypeDefinition projection, Type mesh)
    {
        var projectionField = renderer.Fields.Single(f => f.Name == "Projection");
        var begin = module.ImportReference(mesh.GetMethod("BeginFacade")!);
        var end = module.ImportReference(mesh.GetMethod("EndFacade")!);

        void ReadCamera(ILProcessor il, Action<Instruction> emit, string fieldName)
        {
            emit(il.Create(OpCodes.Ldarg_0));
            emit(il.Create(OpCodes.Ldflda, projectionField));
            emit(il.Create(OpCodes.Ldfld, projection.Fields.Single(f => f.Name == fieldName)));
        }

        void Scope(MethodDefinition method, Action<ILProcessor, Action<Instruction>> loadRows)
        {
            // Keep the original method, including the mod's high-resolution and emissive
            // fallback meshes. A thrown draw must not change the projection of the next batch.
            var body = method.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var first = body.Instructions[0];
            var previous = new VariableDefinition(module.TypeSystem.Single);
            body.Variables.Add(previous);
            body.InitLocals = true;
            void Before(Instruction i) => il.InsertBefore(first, i);
            loadRows(il, Before);
            foreach (string name in new[] { "CenterY", "Strength", "Magnify" })
                ReadCamera(il, Before, name);
            Before(il.Create(OpCodes.Call, begin));
            Before(il.Create(OpCodes.Stloc, previous));
            var finish = il.Create(OpCodes.Ret);
            foreach (var ret in body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
            {
                ret.OpCode = OpCodes.Leave;
                ret.Operand = finish;
            }
            var restore = il.Create(OpCodes.Ldloc, previous);
            il.Append(restore);
            il.Emit(OpCodes.Call, end);
            il.Emit(OpCodes.Endfinally);
            il.Append(finish);
            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
            {
                TryStart = first, TryEnd = restore, HandlerStart = restore, HandlerEnd = finish
            });
            body.OptimizeMacros();
        }

        static void ReadRows(ILProcessor il, Action<Instruction> emit, ParameterDefinition arg, string left, string right)
        {
            var type = arg.ParameterType.GetElementType().Resolve();
            foreach (var pair in new[] { (left, "EdgeLiftLeft"), (right, "EdgeLiftRight") })
            {
                foreach (string field in new[] { pair.Item1, pair.Item2 })
                {
                    emit(il.Create(OpCodes.Ldarg, arg));
                    emit(il.Create(OpCodes.Ldfld, type.Fields.Single(f => f.Name == field)));
                }
                emit(il.Create(OpCodes.Add));
            }
        }

        var roof = renderer.Methods.Single(m => m.Name == "EmitSplitRoof");
        Scope(roof, (il, emit) => ReadRows(il, emit, roof.Parameters[2], "RoofLeftRow", "RoofRightRow"));

        var wall = renderer.Methods.Single(m => m.Name == "EmitBuildingSideWall");
        Scope(wall, (il, emit) =>
        {
            var model = wall.Parameters[1];
            var row = new VariableDefinition(module.TypeSystem.Single);
            wall.Body.Variables.Add(row);
            void Coordinate(string world, string viewport)
            {
                emit(il.Create(OpCodes.Ldarg, model));
                emit(il.Create(OpCodes.Ldfld, model.ParameterType.Resolve().Fields.Single(f => f.Name == world)));
                emit(il.Create(OpCodes.Ldarg_0));
                emit(il.Create(OpCodes.Ldfld, renderer.Fields.Single(f => f.Name == viewport)));
                emit(il.Create(OpCodes.Sub));
            }
            // The wall reaches the facade at depth zero. Use the same terrain sample
            // as its original projection at that edge.
            Coordinate("FrontRow", "ViewportY");
            emit(il.Create(OpCodes.Stloc, row));
            emit(il.Create(OpCodes.Ldloc, row));
            emit(il.Create(OpCodes.Ldarg_0));
            Coordinate("X", "ViewportX");
            emit(il.Create(OpCodes.Ldloc, row));
            emit(il.Create(OpCodes.Ldc_R4, 1f));
            emit(il.Create(OpCodes.Sub));
            emit(il.Create(OpCodes.Call, renderer.Methods.Single(m => m.Name == "Lift" && m.Parameters.Count == 2)));
            emit(il.Create(OpCodes.Add));
            emit(il.Create(OpCodes.Dup));
        });

        // Some batches keep the four original tile corners. The roof/tree overlap
        // calculation also projects these corners before the tile mesh is submitted.
        var source = renderer.Methods.Single(m => m.Name == "ApplyUpright");
        var classify = renderer.Methods.Single(m => m.Name == "ApplyProjection");
        var shape = classify.Parameters.Last().ParameterType;
        var corner = new MethodDefinition("StardewProjectBuildingCorner", MethodAttributes.Private, module.TypeSystem.Void);
        foreach (var p in source.Parameters)
            corner.Parameters.Add(new ParameterDefinition(p.ParameterType));
        corner.Parameters.Add(new ParameterDefinition(shape));
        renderer.Methods.Add(corner);
        var op = corner.Body.GetILProcessor();
        op.Emit(OpCodes.Ldarg_1);
        op.Emit(OpCodes.Ldarg_2);
        var quad = corner.Parameters[2];
        op.Emit(OpCodes.Ldarg, quad);
        op.Emit(OpCodes.Ldfld, shape.GetElementType().Resolve().Fields.Single(f => f.Name == "Roof"));
        ReadRows(op, op.Append, quad, "LeftRow", "RightRow");
        foreach (string name in new[] { "PadX", "PadTop" })
        {
            op.Emit(OpCodes.Ldarg_0);
            op.Emit(OpCodes.Ldfld, renderer.Fields.Single(f => f.Name == name));
        }
        foreach (string name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
            ReadCamera(op, op.Append, name);
        op.Emit(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth"));
        op.Emit(OpCodes.Call, module.ImportReference(mesh.GetMethod("ProjectBuildingCorner")!));
        op.Emit(OpCodes.Ret);

        foreach (var method in new[] { classify, renderer.Methods.Single(m => m.Name == "NoteRoofFace") })
        {
            method.Body.SimplifyMacros();
            var patch = method.Body.GetILProcessor();
            var data = method.Parameters.Single(p => p.ParameterType.FullName == shape.FullName);
            var calls = method.Body.Instructions.Where(i => i.Operand is MethodReference m && m.FullName == source.FullName).ToArray();
            if (calls.Length != 4) throw new InvalidOperationException("Unexpected building corner projection.");
            const int cornerLength = 11;
            var sequence = method.Body.Instructions;
            int start = sequence.IndexOf(calls[0]) + 1 - cornerLength;
            bool MatchCorners()
            {
                if (start < 0 || start + calls.Length * cornerLength >= sequence.Count) return false;
                for (int i = 0; i < calls.Length; ++i)
                {
                    int pos = start + cornerLength * i;
                    if (sequence[pos].OpCode != OpCodes.Ldarg || sequence[pos].Operand != method.Body.ThisParameter ||
                        sequence[pos + 1].OpCode != (method == classify ? OpCodes.Ldloc : OpCodes.Ldarga) ||
                        sequence[pos + 2].Operand != data || sequence[pos + 3].Operand != sequence[pos + 1].Operand ||
                        sequence[pos + 4].Operand is not FieldReference { Name: "X" } ||
                        sequence[pos + 5].Operand is not MethodReference { Name: "TileRow" } ||
                        sequence[pos + 6].Operand != data || sequence[pos + 7].Operand is not FieldReference { Name: "RoofDepths" } ||
                        sequence[pos + 8].Operand is not FieldReference axis || axis.Name != "XYZW"[i].ToString() ||
                        sequence[pos + 9].OpCode != OpCodes.Sub || sequence[pos + 10] != calls[i])
                        return false;
                }
                return true;
            }
            // Tile drawing and the roof-occlusion bounds both take four
            // consecutive TileRow(x) - RoofDepths[i] projections. Keep the
            // branch target and by-ref corner loads. A different expression,
            // including a modified access order, keeps the per-point path.
            if (mesh.GetMethod("ProjectBuildingQuad") is { } projectQuad && MatchCorners())
            {
                var fields = data.ParameterType.GetElementType().Resolve().Fields;
                var next = calls[3].Next;
                var entry = sequence[start];
                entry.OpCode = OpCodes.Nop;
                entry.Operand = null;
                for (int i = cornerLength * calls.Length - 1; i > 0; --i)
                    if (i % cornerLength != 1) patch.Remove(sequence[start + i]);
                void Add(Instruction instruction) => patch.InsertBefore(next, instruction);
                void Field(string name, bool address = false)
                {
                    Add(patch.Create(OpCodes.Ldarg, data));
                    Add(patch.Create(address ? OpCodes.Ldflda : OpCodes.Ldfld, fields.Single(f => f.Name == name)));
                }
                Field("CenterX");
                Field("RoofDepths", true);
                Field("Roof");
                ReadRows(patch, Add, data, "LeftRow", "RightRow");
                foreach (string name in new[] { "PadX", "PadTop" })
                {
                    Add(patch.Create(OpCodes.Ldarg_0));
                    Add(patch.Create(OpCodes.Ldfld, renderer.Fields.Single(f => f.Name == name)));
                }
                foreach (string name in new[] { "CenterX", "CenterY", "Strength", "Magnify" })
                    ReadCamera(patch, Add, name);
                Add(patch.Create(OpCodes.Ldsfld, projection.Fields.Single(f => f.Name == "EncodeDepth")));
                Add(patch.Create(OpCodes.Call, module.ImportReference(projectQuad)));
            }
            else
            {
                foreach (var call in calls)
                {
                    patch.InsertBefore(call, patch.Create(OpCodes.Ldarg, data));
                    call.Operand = corner;
                }
            }
            method.Body.OptimizeMacros();
        }
    }
}
