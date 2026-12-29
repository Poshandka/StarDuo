using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

internal static class TextureSliceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var rng = new Random(319);
        var tex = new Texture2D { Width = 31, Height = 40 };
        var source = Enumerable.Range(0, tex.Width * tex.Height).Select(_ => new Color(rng.Next())).ToArray();
        var rect = new Rectangle(0, 5, tex.Width, 4);
        var dest = new Color[tex.Width * 4];
        bool Hit() => HostedTextureSlices.TryCopy(tex, rect, dest);
        check(!Hit(), "outside startup");
        using (var scope = HostedTextureSlices.Begin())
        {
            tex.SetData(source);
            HostedTextureSlices.Uploaded(tex, source);
            source[tex.Width * 5] = new(-1);
            check(Hit() && dest.SequenceEqual(tex.Pixels.Skip(tex.Width * 5).Take(dest.Length)), "independent upload copy");
            for (int i = 0; i < 100; ++i)
            {
                int height = rng.Next(1, tex.Height + 1);
                int y = rng.Next(0, tex.Height - height + 1);
                var part = new Color[height * tex.Width];
                check(HostedTextureSlices.TryCopy(tex, new Rectangle(0, y, tex.Width, height), part)
                    && part.SequenceEqual(tex.Pixels.Skip(y * tex.Width).Take(part.Length)), "exact vertical slice");
                new Texture2D { Width = tex.Width, Height = height }.SetData(part);
            }
            check(scope.Copies == 101 && scope.Misses == 0, "child uploads retain original source");
            check(!HostedTextureSlices.TryCopy(tex, new Rectangle(0, 38, tex.Width, 4), dest)
                && !HostedTextureSlices.TryCopy(tex, rect, new Color[10]), "bounds fallback");
            check(!Task.Run(Hit).GetAwaiter().GetResult(), "thread-local pixels");
            tex.Upload(7);
            check(!Hit(), "in-place upload invalidation");
            HostedTextureSlices.Uploaded(tex, tex.Pixels);
            tex.GraphicsDeviceResetting();
            check(!Hit(), "device reset invalidation");
            HostedTextureSlices.Uploaded(tex, tex.Pixels);
            tex.IsDisposed = true;
            check(!Hit(), "disposed source");
            tex.IsDisposed = false;
            var other = new Texture2D { Width = tex.Width, Height = tex.Height };
            HostedTextureSlices.Uploaded(other, tex.Pixels);
            check(!Hit(), "same-sized different source");
            HostedTextureSlices.Uploaded(tex, tex.Pixels);
            check(Hit(), "new generation");
        }
        check(!Hit(), "callback exit");
        using var next = HostedTextureSlices.Begin();
        check(!Hit(), "new callback does not expose previous pixels");
        var oversized = new Texture2D { Width = 1024, Height = 257 };
        HostedTextureSlices.Uploaded(oversized, new Color[1024 * 257]);
        check(!HostedTextureSlices.TryCopy(oversized, new Rectangle(0, 0, 1024, 1), new Color[1024]), "byte limit");
    }
}
