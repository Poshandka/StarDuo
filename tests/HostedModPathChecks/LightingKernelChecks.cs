using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using MathPass = Microsoft.Xna.Framework.Graphics.HostedLightingKernels;

internal static class LightingKernelChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // A single square with vertical lift. The left-to-right update order
        // matters, even though the edge weights are symmetric.
        float[] weights = [1, 1], rise = [2, 2], corners = new float[4];
        check(MathPass.RelaxHeights(1, 1, weights, rise, weights, corners, 1, 1, 0) &&
              corners.SequenceEqual(new float[] { 1, 1.5f, -.5f, -.5f }), "ordered terrain sweep");
        float[] before = (float[])corners.Clone();
        check(!MathPass.RelaxHeights(1, 1, weights, rise, [], corners, 150, 1.9f, .05f)
              && before.SequenceEqual(corners), "invalid edge buffer falls back without changing grid");
        check(!MathPass.RelaxHeights(int.MaxValue, int.MaxValue, weights, rise, weights, corners, 1, 1, 1),
            "oversized grid falls back");
        float[] cliff = [2, 2, 0, 0];
        check(MathPass.RelaxHeights(1, 1, weights, rise, weights, cliff, 150, 1.9f, .05f) &&
              cliff.SequenceEqual(new float[] { 2, 2, 0, 0 }), "flat and vertical constraints agree");

        // Compare against a direct minimum, independently of the linear-time
        // algorithm. Include rows with no seeds, equal minima and spare capacity.
        var random = new Random(904);
        for (int n = 1; n <= 64; ++n)
        {
            const int cap = 300;
            var input = Enumerable.Range(0, n).Select(i => n % 5 == 0 ? cap :
                n % 7 == 0 ? i % 4 : random.Next(cap * 2)).ToArray();
            int[] sites = new int[n], shore = new int[n + 1];
            float[] cuts = new float[n + 1], river = new float[n + 1], coast = new float[n + 1];
            var riverIn = input.Select(x => (float)x).ToArray();
            var coastIn = input.Select(x => x >= cap ? float.PositiveInfinity : x).ToArray();
            shore[n] = -1;
            river[n] = coast[n] = -1;
            check(MathPass.CoastLine(coastIn, coast, sites, cuts, n) &&
                  MathPass.RiverLine(riverIn, river, sites, cuts, n) &&
                  MathPass.ShoreLine(input, shore, sites, new double[n + 1], n, cap),
                  "coast, river and shore workspaces");
            bool same = shore[n] == -1 && river[n] == -1 && coast[n] == -1;
            for (int x = 0; x < n; ++x)
            {
                int r = int.MaxValue;
                float c = float.PositiveInfinity;
                for (int i = 0; i < n; ++i)
                {
                    int square = (i - x) * (i - x);
                    r = Math.Min(r, input[i] + square);
                    c = Math.Min(c, coastIn[i] + square);
                }
                same &= r == river[x] && c == coast[x] && Math.Min(cap, r) == shore[x];
            }
            check(same, "squared distances and untouched tail");
        }
        float[] shortBuffer = [7, 9];
        check(!MathPass.RiverLine([0, 0], shortBuffer, new int[2], new float[2], 2) &&
              shortBuffer[0] == 7 && shortBuffer[1] == 9, "short cut array retains original path");
        check(!MathPass.CoastLine(shortBuffer, shortBuffer, new int[2], new float[3], 2), "aliased input");
        var queue = new MathPass.WaveFront(1);
        for (int i = 0; i < 4; ++i) queue.Push(1, i);
        check(queue.Pop() == 0 && queue.Pop() == 3 && queue.Pop() == 2 && queue.Pop() == 1 &&
              queue.Count == 0, "wavefront preserves tie order after resizing");
        queue.Push(9, 0);
        queue.Push(4, 1);
        queue.Push(4, 2);
        queue.Push(1, 3);
        check(queue.Pop() == 3 && queue.Pop() == 1 && queue.Pop() == 2 && queue.Pop() == 0,
            "wavefront chooses the left child on a tie");
        CheckPropagation(check);
        CheckSeaFilters(check);
        CheckBindings(check);
        ColdWaterChecks.Run(check);
    }

    private static void CheckPropagation(Action<bool, string> check)
    {
        const float inf = float.PositiveInfinity;
        var front = new MathPass.WaveFront(1);
        front.Push(0, 0);
        front.Push(2, 0); // Stale entry for the same seed.
        bool[] water = [true, true, true, false, true];
        float[] depth = [1, .25f, 1, .25f, .25f], speed = [1, 1, 2, 1, 1];
        float[] time = [0, inf, inf, inf, inf], distance = [3, 0, 0, 0, 0];
        byte[] state = [1, 0, 0, 0, 0];
        check(!front.Propagate(int.MaxValue, int.MaxValue, 1, 1, .3f, water, depth, speed, time, distance, state) &&
              !front.Propagate(5, 1, 1, 1, .3f, water, depth, speed, time, time, state) &&
              front.Count == 2 && state[0] == 1 && time[1] == inf && distance[1] == 0,
              "invalid grids leave both seeds and traversal buffers untouched");
        check(front.Propagate(5, 1, 1, 1, .3f, water, depth, speed, time, distance, state) &&
              front.Count == 0 && state.SequenceEqual(new byte[] { 2, 2, 2, 0, 0 }) &&
              time.SequenceEqual(new float[] { 0, 2, 2.5f, inf, inf }) &&
              distance.SequenceEqual(new float[] { 3, 4, 4, 0, 0 }),
              "duplicate seeds, shallow distance, local speed and islands");

        front.Push(0, 1);
        float[] square = [inf, 0, 0, inf], paths = [0, 10, 50, 0];
        check(front.Propagate(2, 2, 2, 2, .3f, [false, true, true, true], [1, 1, 1, .25f], [1, 1, 1, 1],
              square, paths, [0, 1, 2, 0]) && square[3] == MathF.Sqrt(2f) && paths[3] == 12 && square[0] == inf,
              "equal horizontal and vertical arrivals prefer the vertical source");
        front.Push(0, 2);
        check(!front.Propagate(1, 1, 1, 1, .3f, [true], [1], [1], [0], [0], [1]) && front.Pop() == 2,
              "invalid cell retains original traversal");
    }

    private static void CheckSeaFilters(Action<bool, string> check)
    {
        float[] z = [1, 1, 1];
        bool[] wet = [true, true, true];
        float[] row = [0, 9, 0], column = [0, 9, 0];
        check(MathPass.SmoothOffshore(row, wet, z, 3, 1) && row.SequenceEqual(new float[] { 3, 3, 3 }) &&
              MathPass.SmoothOffshore(column, wet, z, 1, 3) && column.SequenceEqual(row),
            "one-dimensional coast and transposed coast");
        float[] edge = [0, 9, float.PositiveInfinity];
        check(MathPass.SmoothOffshore(edge, [false, true, true], z, 3, 1) && edge[0] == 0 &&
              edge[1] == 9 && float.IsPositiveInfinity(edge[2]), "exclude dry cells and unknown times");
        float[] shallow = [3, 6, 8];
        check(MathPass.SmoothOffshore(shallow, wet, [0, .1f, .3f], 3, 1) &&
              shallow.SequenceEqual(new float[] { 3, 6, 8 }), "leave shallow edge sharp");
        check(!MathPass.SmoothOffshore(shallow, wet, z, 3, 2) &&
              !MathPass.SmoothOffshore(shallow, wet, shallow, 3, 1) &&
              shallow.SequenceEqual(new float[] { 3, 6, 8 }), "invalid buffer falls back without edits");

        float[] field = [0, 0, 0, 0, 9, 0, 0, 0, 0];
        bool[] allowed = Enumerable.Repeat(true, 9).ToArray();
        float[] target = (float[])field.Clone();
        check(!MathPass.SmoothCoast(field, field, allowed, null!, 3, 3, 6) &&
              !MathPass.SmoothCoast(field, target, allowed, wet, 3, 3, 4) &&
              !MathPass.SmoothCoast(field, target, allowed, null!, 3, 3, 5) && field.SequenceEqual(target),
            "do not mutate on an unsupported stencil");
        float[] isolated = (float[])field.Clone();
        bool[] skip = Enumerable.Repeat(true, 9).ToArray();
        skip[4] = false;
        check(MathPass.SmoothCoast(isolated, target, allowed, skip, 3, 3, 4) &&
              isolated.SequenceEqual(field), "excluded neighbors never contribute");
        float value = 9;
        for (int i = 0; i < 6; i++) value /= 9;
        check(MathPass.SmoothCoast(field, target, allowed, null!, 3, 3, 6) &&
              field[4] == value && field.Count(x => x != 0) == 1 && field.SequenceEqual(target),
            "multiple mask passes keep outer rows unchanged");
    }

    private static void CheckBindings(Action<bool, string> check)
    {
        using var module = ModuleDefinition.CreateModule("TestLighting", ModuleKind.Dll);
        var types = module.TypeSystem;
        var coast = new TypeDefinition("DynamicShader.Core.Rendering.Water.Ocean", "CoastalFieldMap",
            TypeAttributes.Class, types.Object);
        module.Types.Add(coast);
        var op = new MethodDefinition("Transform", MethodAttributes.Static, types.Void);
        coast.Methods.Add(op);
        foreach (var t in new[] { types.Single, types.Single, types.Int32, types.Single })
            op.Parameters.Add(new ParameterDefinition(new ArrayType(t)));
        op.Parameters.Add(new ParameterDefinition(types.Int64));
        var fallback = Instruction.Create(OpCodes.Ret);
        op.Body.Instructions.Add(fallback);
        LightingKernelCompatibility.Apply(module, typeof(MathPass));
        check(op.Body.Instructions.Count == 1, "unknown transform signature left alone");
        op.Parameters[4].ParameterType = types.Int32;
        LightingKernelCompatibility.Apply(module, null);
        check(op.Body.Instructions.Count == 1, "older framework leaves the mod unchanged");
        LightingKernelCompatibility.Apply(module, typeof(MathPass));
        LightingKernelCompatibility.Apply(module, typeof(MathPass));
        check(op.Body.Instructions.Count(i => i.OpCode == OpCodes.Call) == 1 &&
              op.Body.Instructions.Any(i => i.OpCode == OpCodes.Brfalse && i.Operand == fallback),
            "exact transform signature gets one guarded call and the old body");
    }
}
