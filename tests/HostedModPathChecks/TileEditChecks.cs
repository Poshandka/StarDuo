using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Host = Microsoft.Xna.Framework.Graphics.HostedDynamicShader;

internal static class TileEditChecks
{
    public static void Run(Action<bool, string> check)
    {
        var tl = new VertexPositionColorTexture(new Vector3(3, 1, 7), 1, 0);
        var sprite = new SpriteBatchItem(new Texture2D(), tl, tl with { Uv = 2 },
            tl with { Color = 3 }, tl with { Uv = 4 }) { SortKey = -0.7f };
        Host.ReadTileQuad(sprite, out var tex, out float key, out var a, out var b, out var c, out var d);
        sprite.vertexTL = default;
        check(tex == sprite.Texture && key == sprite.SortKey && a == tl && b == sprite.vertexTR
            && c == sprite.vertexBL && d == sprite.vertexBR, "tile edit retains an independent snapshot");
        foreach (float x in new[] { -64f, 0f, 32f, .02f, -.02f, 2047.98f, 2048.021f, float.NaN })
        foreach (float y in new[] { 64f, -128f, 0.021f, 0.019f, float.PositiveInfinity })
        {
            float cx = MathF.Round(x / 64), cy = MathF.Round(y / 64);
            bool ok = true;
            if (MathF.Abs(x - cx * 64) > .02f) ok = false;
            if (MathF.Abs(y - cy * 64) > .02f) ok = false;
            check(Host.TileCell(x, y, out float u, out float v) == ok && u.Equals(cx) && v.Equals(cy),
                "tile grid preserves tolerance, signs and midpoint rounding");
        }

        // Reference order: unchanged originals interleaved with their replacements,
        // followed by each removed original in edit order. Include empty outputs.
        var random = new Random(328);
        for (int pass = 0; pass < 512; pass++)
        {
            int count = random.Next(1, 301);
            var input = Enumerable.Range(0, count).Select(_ => new object()).ToList();
            var live = new List<object>();
            var tail = new List<object>();
            var edits = new List<(int Index, int End)>();
            for (int i = 0; i < count; i++)
            {
                if (pass % 5 != 0 && random.Next(3) != 0)
                {
                    live.Add(input[i]);
                    continue;
                }
                tail.Add(input[i]);
                int extra = pass % 7 == 0 ? 0 : random.Next(5);
                for (int j = 0; j < extra; j++)
                {
                    var item = new object();
                    input.Add(item);
                    live.Add(item);
                }
                edits.Add((i, input.Count));
            }
            var all = input.ToArray();
            var output = new object[input.Count];
            int src = 0, next = count, write = 0, recycle = live.Count;
            foreach (var edit in edits)
                Host.MergeTileEdit(all, output, edit.Index, edit.End, ref src, ref next, ref write, ref recycle);
            Array.Copy(all, src, output, write, count - src);
            check(write + count - src == live.Count && next == all.Length && recycle == all.Length,
                "replacement, emitted and recycled counts");
            check(output.SequenceEqual(live.Concat(tail)) && input.SequenceEqual(all), "tile edit batch order");
        }
    }
}
