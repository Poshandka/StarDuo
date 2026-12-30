using Host = Microsoft.Xna.Framework.Graphics.HostedDynamicShader;

internal static class TileEditChecks
{
    public static void Run(Action<bool, string> check)
    {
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
