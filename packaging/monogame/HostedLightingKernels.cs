using System;

namespace Microsoft.Xna.Framework.Graphics
{
    // Pure CPU work for the verified mobile lighting passes. All array ownership,
    // map classification and screen-space projection stay with the mod.
    public static class HostedLightingKernels
    {
        // Keep the mod's exact normalized kernel and its accumulation order.
        // Only the fully overwritten horizontal plane can be shared between calls.
        public static float[] FilterCharacter(float[] input, int width, int height, int radius, float[] weights)
        {
            if (input == null || weights == null || width <= 0 || height <= 0 ||
                (long)width * height != input.Length || input.Length > 65536 ||
                radius < 0 || radius > 64 || weights.Length != 2 * radius + 1)
                return null;
            var result = new float[input.Length];
            var pool = System.Buffers.ArrayPool<float>.Shared;
            var temp = pool.Rent(input.Length);
            try
            {
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int p = y * width + x, last = Math.Min(radius, width - 1 - x);
                    float sum = 0f;
                    for (int i = Math.Max(-radius, -x); i <= last; i++)
                        sum += input[p + i] * weights[i + radius];
                    temp[p] = sum;
                }
                for (int y = 0; y < height; y++)
                {
                    int first = Math.Max(-radius, -y), last = Math.Min(radius, height - 1 - y);
                    for (int x = 0; x < width; x++)
                    {
                        int p = y * width + x;
                        float sum = 0f;
                        for (int i = first; i <= last; i++)
                            sum += temp[p + i * width] * weights[i + radius];
                        result[p] = sum;
                    }
                }
                return result;
            }
            finally { pool.Return(temp); }
        }

        // The verified SolveCorners kernel depends only on these four inputs.
        // Store no location, mutable mod array or GPU object. A lookup returns
        // a private result: the subsequent gully pass may change the corners.
        internal const int TerrainBudget = 1024 * 1024;
        private sealed class Solve
        {
            internal int Width, Height;
            internal byte[] Kind;
            internal float[] Rise, Corners;
        }
        [ThreadStatic] private static Solve first, second;
        public static int[] TerrainCounters { private get; set; }
        private static readonly bool SkipReuse =
            Environment.GetEnvironmentVariable("STARDUO_REBUILD_CORNERS") == "1";

        internal static void ReleaseTerrain() { first = second = null; }

        private static bool Eligible(int width, int height, byte[] kind, float[] rise)
        {
            if (SkipReuse || width < 1 || height < 1 || kind == null || rise == null ||
                kind.Length != width * (long)height || rise.Length != kind.Length) return false;
            long bytes = 5L * kind.Length + 4L * (width + 1L) * (height + 1L);
            return bytes <= TerrainBudget / 2 - 256;
        }

        private static bool Same(Solve slot, int width, int height, byte[] kind, float[] rise)
        {
            return slot != null && slot.Width == width && slot.Height == height &&
                slot.Kind.AsSpan().SequenceEqual(kind) &&
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(slot.Rise.AsSpan())
                    .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(rise.AsSpan()));
        }

        public static float[] FindCorners(int width, int height, byte[] kind, float[] rise)
        {
            var stats = TerrainCounters;
            if (stats != null) ++stats[0];
            if (!Eligible(width, height, kind, rise)) return null;
            if (!Same(first, width, height, kind, rise))
            {
                if (!Same(second, width, height, kind, rise)) return null;
                var swap = first;
                first = second;
                second = swap;
            }
            if (stats != null) ++stats[1];
            return (float[])first.Corners.Clone();
        }

        public static float[] SaveCorners(float[] result, int width, int height, byte[] kind, float[] rise)
        {
            if (!Eligible(width, height, kind, rise) || result == null ||
                (width + 1L) * (height + 1L) != result.Length) return result;
            var slot = second;
            second = first;
            if (slot == null || slot.Width != width || slot.Height != height)
                slot = new Solve { Width = width, Height = height, Kind = new byte[kind.Length],
                    Rise = new float[rise.Length], Corners = new float[result.Length] };
            Array.Copy(kind, slot.Kind, kind.Length);
            Array.Copy(rise, slot.Rise, rise.Length);
            Array.Copy(result, slot.Corners, result.Length);
            first = slot;
            if (TerrainCounters != null) ++TerrainCounters[2];
            return result;
        }

        // One weighted, in-place SOR solve on a grid of (width+1) x (height+1)
        // vertices. This must visit neighbors and update vertices in the original
        // order. Parallel rows, SIMD reductions or a Jacobi pass change the mesh.
        public static bool RelaxHeights(int width, int height, float[] down, float[] rise,
            float[] right, float[] grid, int limit, float omega, float epsilon)
        {
            if (width < 1 || height < 1 || limit < 1 || down == null || rise == null ||
                right == null || grid == null || (width + 1L) * (height + 1L) != grid.Length ||
                (width + 1L) * height != down.Length || rise.Length != down.Length ||
                width * (height + 1L) != right.Length)
                return false;

            int stride = width + 1;
            for (int pass = 0; pass < limit; ++pass)
            {
                float largest = 0;
                for (int y = 0, p = 0; y <= height; ++y)
                {
                    int side = y * width;
                    for (int x = 0; x <= width; ++x, ++p)
                    {
                        float sum = 0, weights = 0;
                        if (y > 0)
                        {
                            int prev = p - stride;
                            sum += down[prev] * (grid[prev] - rise[prev]);
                            weights += down[prev];
                        }
                        if (y < height)
                        {
                            sum += down[p] * (grid[p + stride] + rise[p]);
                            weights += down[p];
                        }
                        if (x > 0)
                        {
                            float w = right[side + x - 1];
                            sum += w * grid[p - 1];
                            weights += w;
                        }
                        if (x < width)
                        {
                            float w = right[side + x];
                            sum += w * grid[p + 1];
                            weights += w;
                        }
                        if (weights <= 0) continue;
                        float delta = omega * (sum / weights - grid[p]);
                        grid[p] += delta;
                        largest = MathF.Max(largest, MathF.Abs(delta));
                    }
                }
                if (largest < epsilon) break;
            }
            return true;
        }

        // Lower envelope of sampled parabolas, one row or column at a time.
        // The two float grids intentionally use different precision at the
        // intersection. The sea omits infinity, the river has finite costs.
        public static bool RiverLine(float[] values, float[] output, int[] sites, float[] cuts, int count)
            => FloatLine(values, output, sites, cuts, count, false);

        public static bool CoastLine(float[] values, float[] output, int[] sites, float[] cuts, int count)
            => FloatLine(values, output, sites, cuts, count, true);

        private static bool FloatLine(float[] values, float[] output, int[] sites, float[] cuts,
            int count, bool coast)
        {
            // The coast computes squared indices as 32-bit integers.
            if (count <= 0 || count > 46340 || values == null || output == null || sites == null || cuts == null ||
                values.Length < count || output.Length < count || sites.Length < count || cuts.Length <= count ||
                values == output || values == cuts || output == cuts)
                return false;
            int last = -1;
            for (int q = 0; q < count; ++q)
            {
                float value = values[q];
                if (coast && float.IsPositiveInfinity(value)) continue;
                float cut = float.NegativeInfinity;
                while (last >= 0)
                {
                    int p = sites[last];
                    if (coast)
                        cut = ((value + q * q) - (values[p] + p * p)) / (2f * (q - p));
                    else
                        cut = (float)(((double)value + q * q - ((double)values[p] + p * p)) / (2d * (q - p)));
                    if (!(cut <= cuts[last])) break;
                    --last;
                }
                sites[++last] = q;
                cuts[last] = last == 0 ? float.NegativeInfinity : cut;
                cuts[last + 1] = float.PositiveInfinity;
            }
            if (last < 0)
                Array.Fill(output, float.PositiveInfinity, 0, count);
            else
            {
                int i = 0;
                for (int q = 0; q < count; ++q)
                {
                    while (cuts[i + 1] < q) ++i;
                    float dx = q - sites[i];
                    output[q] = dx * dx + values[sites[i]];
                }
            }
            return true;
        }

        // Shore pixels use a capped integer field and double-precision cuts.
        public static bool ShoreLine(int[] values, int[] output, int[] sites, double[] cuts, int count, int cap)
        {
            if (count <= 0 || values == null || output == null || sites == null || cuts == null ||
                values.Length < count || output.Length < count || sites.Length < count || cuts.Length <= count ||
                values == output || values == sites || output == sites)
                return false;
            int last = -1;
            for (int q = 0; q < count; ++q)
            {
                if (values[q] >= cap) continue;
                long cost = (long)q * q + values[q];
                double cut = double.NegativeInfinity;
                while (last >= 0)
                {
                    int p = sites[last];
                    cut = (cost - values[p] - (long)p * p) / (2d * (q - p));
                    if (cut > cuts[last]) break;
                    --last;
                }
                sites[++last] = q;
                cuts[last] = last == 0 ? double.NegativeInfinity : cut;
                cuts[last + 1] = double.PositiveInfinity;
            }
            if (last < 0)
                Array.Fill(output, cap, 0, count);
            else
            {
                int i = 0;
                for (int q = 0; q < count; ++q)
                {
                    while (cuts[i + 1] < q) ++i;
                    long dx = q - sites[i];
                    output[q] = (int)Math.Min(dx * dx + values[sites[i]], cap);
                }
            }
            return true;
        }

        // Separable radius-two filter. The output of the horizontal pass
        // feeds the vertical one. Preserve dry cells and non-finite boundaries.
        public static bool SmoothOffshore(float[] time, bool[] water, float[] depth, int width, int height)
        {
            if (width < 1 || height < 1 || time == null || depth == null || water == null ||
                (long)width * height != time.Length || depth.Length != time.Length ||
                water.Length != time.Length || depth == time)
                return false;

            var scratch = new float[time.Length];
            for (int i = 0; i < 4; ++i)
            {
                FilterOffshoreAxis(time, scratch, water, depth, width, height, false);
                FilterOffshoreAxis(scratch, time, water, depth, width, height, true);
            }
            return true;
        }

        private static void FilterOffshoreAxis(float[] src, float[] dst, bool[] wet, float[] z, int w, int h,
            bool vertical)
        {
            int stride = vertical ? w : 1, length = vertical ? h : w;
            for (int y = 0, p = 0; y < h; ++y)
                for (int x = 0; x < w; ++x, ++p)
                {
                    float center = src[p];
                    dst[p] = center;
                    if (!wet[p] || !float.IsFinite(center)) continue;
                    float t = Math.Clamp((z[p] - .3f) / (.6f - .3f), 0, 1);
                    float blend = t * t * (3f - 2f * t);
                    if (blend <= 0) continue;
                    int position = vertical ? y : x;
                    float sum = 0;
                    int count = 0;
                    for (int n = -2; n <= 2; ++n)
                    {
                        if ((uint)(position + n) >= length) continue;
                        int neighbor = p + n * stride;
                        if (!wet[neighbor] || !float.IsFinite(src[neighbor])) continue;
                        sum += src[neighbor];
                        ++count;
                    }
                    dst[p] = center + (sum / count - center) * blend;
                }
        }

        // The shore and swash run the same 3x3 stencil with different masks.
        // The original solver provides a clone as scratch, so both buffers
        // already contain identical edges and the same excluded pixels.
        public static bool SmoothCoast(float[] field, float[] scratch, bool[] mask, bool[] skip,
            int width, int height, int passes)
        {
            if (width < 1 || height < 1 || field == null || scratch == null || field == scratch ||
                mask == null || (long)width * height != field.Length || mask.Length != field.Length ||
                scratch.Length != field.Length || (skip != null && skip.Length != field.Length) ||
                (passes != 4 && passes != 6))
                return false;

            for (int pass = 0; pass < passes; ++pass)
            {
                for (int y = 1; y < height - 1; ++y)
                    for (int x = 1; x < width - 1; ++x)
                    {
                        int p = y * width + x;
                        if (!mask[p] || (skip != null && skip[p])) continue;
                        float sum = 0;
                        int count = 0;
                        for (int dy = -1; dy <= 1; ++dy)
                            for (int dx = -1; dx <= 1; ++dx)
                            {
                                int q = p + dy * width + dx;
                                if (!mask[q] || (skip != null && skip[q])) continue;
                                sum += field[q];
                                ++count;
                            }
                        scratch[p] = sum / count;
                    }
                Array.Copy(scratch, field, field.Length);
            }
            return true;
        }

        // A binary min-heap for wave arrival times. Equal priorities must use
        // the same child and parent as the original traversal. Changing tie
        // order changes which neighbor supplies a wave's direction.
        public sealed class WaveFront
        {
            private struct Node
            {
                public float Time;
                public int Cell;
            }

            private Node[] heap;
            public int Count { get; private set; }
            public WaveFront(int capacity) => heap = new Node[Math.Max(1, capacity)];

            // The mod has already selected and enqueued the offshore seeds.
            // Keep the whole frontier traversal in the compiled assembly instead
            // of crossing into it separately for each push, pop and count.
            public bool Propagate(int width, int height, int divisor, float speed, float shallow,
                bool[] water, float[] depth, float[] shoal, float[] arrival, float[] distance, byte[] state)
            {
                if (width < 1 || height < 1 || divisor < 1 || water == null ||
                    (long)width * height != water.Length || state == null || state.Length != water.Length ||
                    depth == null || depth.Length != water.Length || shoal == null || shoal.Length != water.Length ||
                    arrival == null || arrival.Length != water.Length || distance == null || distance.Length != water.Length ||
                    arrival == distance || arrival == depth || arrival == shoal || distance == depth || distance == shoal)
                    return false;
                // A rejected invocation must leave both the heap and the grids untouched.
                for (int i = 0; i < Count; i++)
                    if ((uint)heap[i].Cell >= water.Length) return false;

                const float inf = float.PositiveInfinity;
                while (Count > 0)
                {
                    int cell = Pop();
                    if (state[cell] == 2) continue;
                    state[cell] = 2;
                    int x = cell % width, y = cell / width;
                    // Insertion order and strict comparisons affect equal-time fronts.
                    for (int side = 0; side < 4; side++)
                    {
                        int nx = x + (side == 0 ? -1 : side == 1 ? 1 : 0);
                        int ny = y + (side == 2 ? -1 : side == 3 ? 1 : 0);
                        if ((uint)nx >= width || (uint)ny >= height) continue;
                        int p = ny * width + nx;
                        if (!water[p] || state[p] == 2) continue;

                        float left = nx > 0 && state[p - 1] == 2 ? arrival[p - 1] : inf;
                        float right = nx + 1 < width && state[p + 1] == 2 ? arrival[p + 1] : inf;
                        float up = ny > 0 && state[p - width] == 2 ? arrival[p - width] : inf;
                        float down = ny + 1 < height && state[p + width] == 2 ? arrival[p + width] : inf;
                        float a = MathF.Min(left, right), b = MathF.Min(up, down);
                        float step = divisor / (speed * MathF.Sqrt(MathF.Max(depth[p], .03f)) * shoal[p]);
                        float delta = a - b;
                        float next = MathF.Abs(delta) < step
                            ? (a + b + MathF.Sqrt(2f * step * step - delta * delta)) * .5f
                            : MathF.Min(a, b) + step;
                        if (next >= arrival[p]) continue;

                        arrival[p] = next;
                        int from = a < b ? (left < right ? p - 1 : p + 1)
                                         : (up < down ? p - width : p + width);
                        distance[p] = distance[from] + (depth[p] < shallow ? divisor : 0);
                        state[p] = 1;
                        Push(next, p);
                    }
                }
                return true;
            }

            public void Push(float time, int cell)
            {
                if (Count == heap.Length) Array.Resize(ref heap, Count * 2);
                int i = Count++;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (heap[parent].Time <= time) break;
                    heap[i] = heap[parent];
                    i = parent;
                }
                heap[i] = new Node { Time = time, Cell = cell };
            }

            public int Pop()
            {
                int cell = heap[0].Cell;
                int n = --Count;
                if (n == 0) return cell;
                Node tail = heap[n];
                int i = 0;
                while (i < n / 2)
                {
                    int child = i * 2 + 1;
                    if (child + 1 < n && heap[child + 1].Time < heap[child].Time) ++child;
                    if (heap[child].Time >= tail.Time) break;
                    heap[i] = heap[child];
                    i = child;
                }
                heap[i] = tail;
                return cell;
            }
        }
    }
}
