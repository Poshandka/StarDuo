using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

// CPU comparison of the capture buffers before the final visibility pass.
// No GPU or game data is required.
internal static class DepthBatchChecks
{
    private sealed class CustomTexture : Texture2D { }

    private sealed class Sink(int capacity)
    {
        internal int Used, Copies, Tag;
        internal Texture2D[] Textures = new Texture2D[capacity];
        internal VertexPositionColorTexture[] Vertices = new VertexPositionColorTexture[capacity * 4];
        internal float[] Near = new float[capacity], Far = new float[capacity],
            Top = new float[capacity], Bottom = new float[capacity];
        internal List<Texture2D> Shadows = new();

        internal void Shadow(object item, in VertexPositionColorTexture a, in VertexPositionColorTexture b,
            in VertexPositionColorTexture c, in VertexPositionColorTexture d) => Shadows.Add(((SpriteBatchItem)item).Texture);

        internal void Copy(object item, in VertexPositionColorTexture a, in VertexPositionColorTexture b,
            in VertexPositionColorTexture c, in VertexPositionColorTexture d)
        {
            if (Used == Textures.Length)
            {
                int size = Used * 2;
                Array.Resize(ref Vertices, size * 4);
                Array.Resize(ref Textures, size);
                Array.Resize(ref Near, size);
                Array.Resize(ref Far, size);
                Array.Resize(ref Top, size);
                Array.Resize(ref Bottom, size);
            }
            Copies++;
            int i = Used++;
            Textures[i] = ((SpriteBatchItem)item).Texture;
            var quad = new[] { a, b, c, d };
            if (quad.All(x => x.Position.Z == quad[0].Position.Z))
                for (int j = 0; j < 4; j++)
                    quad[j].Color = 100 + (Textures[i] is CustomTexture ? i : Tag) * 4 + j;
            quad.CopyTo(Vertices, i * 4);
            Near[i] = -2 * quad.Max(x => x.Position.Z);
            Far[i] = -2 * quad.Min(x => x.Position.Z);
            Top[i] = quad.Min(x => x.Position.Y);
            Bottom[i] = quad.Max(x => x.Position.Y);
        }

        internal void Capture(object[] items, bool direct, bool capture, bool skip, Texture2D shadow)
        {
            if (direct)
                HostedDynamicShader.RecordDepthBatchDirect(items, items.Length, capture, skip, true, shadow, shadow,
                    100, 1, 0, Copy, Shadow, ref Used, Textures, Vertices, Near, Far, Top, Bottom);
            else
                HostedDynamicShader.RecordDepthBatch(items, items.Length, capture, skip, true, shadow, shadow,
                    100, 1, 0, Copy, Shadow);
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        var random = new Random(238);
        var plain = new Texture2D();
        var shadow = new Texture2D();
        var custom = new CustomTexture();
        foreach (int capacity in new[] { 1, 7, 4096 })
        foreach (bool capture in new[] { true, false })
        foreach (bool skip in new[] { true, false })
        {
            var stock = new Sink(capacity);
            var fast = new Sink(capacity);
            for (int run = 0; run < 3; run++)
            {
                stock.Tag = fast.Tag = run;
                var items = Enumerable.Range(0, 900).Select(i =>
                {
                    Texture2D texture = (i % 17) switch { 6 or 7 => custom, 8 => shadow, _ => plain };
                    VertexPositionColorTexture Corner(int j)
                    {
                        float z = (i % 11) switch
                        {
                            1 => -.5f, 2 => -1f - j, 3 => j - 2, 4 => 0, 5 => -random.NextSingle(), _ => -.7f
                        };
                        return new(new(i, random.Next(-20, 400), z), random.Next(), j);
                    }
                    return new SpriteBatchItem(texture, Corner(0), Corner(1), Corner(2), Corner(3));
                }).ToArray();
                var copy = items.Select(x => x.Clone()).ToArray();
                stock.Capture(items, false, capture, skip, shadow);
                fast.Capture(copy, true, capture, skip, shadow);
                check(stock.Used == fast.Used && stock.Shadows.SequenceEqual(fast.Shadows), "depth count/shadow capture");
                check(stock.Textures.SequenceEqual(fast.Textures) && stock.Vertices.SequenceEqual(fast.Vertices),
                    "capture order, texture, UVs and surface tags");
                check(stock.Near.SequenceEqual(fast.Near) && stock.Far.SequenceEqual(fast.Far)
                    && stock.Top.SequenceEqual(fast.Top) && stock.Bottom.SequenceEqual(fast.Bottom), "depth and blur bounds");
                check(items.Zip(copy).All(x => x.First.Equals(x.Second)), "visible batch Z cleanup");
            }
            if (capture && capacity == 4096) check(fast.Copies < stock.Copies / 2, "fewer per-quad callbacks");
            if (skip && capture) check(fast.Shadows.Count > 0, "flat shadow fallback exercised");
        }
    }
}

namespace Microsoft.Xna.Framework
{
    public record struct Vector3(float X, float Y, float Z);
    public record struct Vector2(float X, float Y);
}

namespace Microsoft.Xna.Framework.Graphics
{
    public class Texture2D { }
    public record struct VertexPositionColorTexture
    {
        public Vector3 Position;
        public int Color, Uv;
        public VertexPositionColorTexture(Vector3 position, int color, int uv)
        { Position = position; Color = color; Uv = uv; }
    }
    internal sealed class SpriteBatchItem(Texture2D texture, VertexPositionColorTexture tl,
        VertexPositionColorTexture tr, VertexPositionColorTexture bl, VertexPositionColorTexture br)
    {
        public Texture2D Texture = texture;
        public VertexPositionColorTexture vertexTL = tl, vertexTR = tr, vertexBL = bl, vertexBR = br;
        public SpriteBatchItem Clone() => (SpriteBatchItem)MemberwiseClone();
        public bool Equals(SpriteBatchItem other) => vertexTL == other.vertexTL && vertexTR == other.vertexTR
            && vertexBL == other.vertexBL && vertexBR == other.vertexBR;
    }
}
