using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Host = Microsoft.Xna.Framework.Graphics.HostedDynamicShader;

internal static class TileEditChecks
{
    public static void CheckModule(string path, string gameDir, Action<bool,string> check)
    {
        using var file = File.OpenRead(path);
        check(StarDuo.Compatibility.LightingModules.MatchesImage("Nook.DynamicShader", file), "DS image");
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(gameDir);
        resolver.AddSearchDirectory(Path.GetDirectoryName(path));
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        using var input = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
        const string name = "DynamicShader.Core.Rendering.Perspective.PerspectiveBatchRewriter";
        var owner = input.GetType(name);
        LightingKernelCompatibility.BindTileInputs(input, owner, typeof(Host));
        var bounds = owner.Methods.Single(m => m.Name == "ClassifyQuad");
        LightingKernelCompatibility.MeasureBounds(bounds, typeof(Host));
        using var stream = new MemoryStream();
        input.Write(stream);
        stream.Position = 0;
        using var output = ModuleDefinition.ReadModule(stream);
        var rewritten = output.GetType(name);
        var code = rewritten.Methods.Single(m => m.Name == "ClassifyQuad").Body.Instructions;
        check(code.Count(i => i.Operand is MethodReference { Name: "MeasureTileQuad" }) == 1, "measure extent bound");
        var call = code.Single(i => i.Operand is MethodReference { Name: "TryClassifyTile" });
        check(call.Next.Operand is Instruction &&
            code.Count(i => i.Operand == call.Next.Operand && i.OpCode.Code is Code.Brfalse or Code.Brfalse_S) == 2,
            "misses return to the original fallback");
        var tile = rewritten.Methods.Single(m => m.Name == "TryClassifyTile").Body.Instructions;
        check(tile.Count(i => i.Operand is MethodReference { Name: "TileCell" }) == 1, "cell rule still bound");
        check(!tile.TakeWhile(i => i.Operand is not MethodReference { Name: "TryGetValue" })
            .Any(i => i.Operand is MethodReference { Name: "Abs" }), "extent tested only once");
    }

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

        foreach (float width in new[] { 0f, 63.979f, 63.98f, 64f, 64.02f, 64.021f, 128f, float.NaN })
        foreach (float height in new[] { 3f, 63.98f, 64f, 64.02f, float.PositiveInfinity })
        {
            VertexPositionColorTexture Point(float x, float y) => new(new Vector3(x,y,0),1,0);
            bool possible = Host.MeasureTileQuad(Point(width,0),Point(0,height),Point(0,0),Point(width,height),
                out float minX, out float maxX, out float minY, out float maxY);
            check(possible == !(MathF.Abs(width-64f) > .02f || MathF.Abs(height-64f) > .02f)
                && maxX.Equals(width) && maxY.Equals(height) && minX.Equals(MathF.Min(width,0)) && minY == 0,
                "tile footprint preserves reversed vertices, tolerance and unordered comparisons");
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
