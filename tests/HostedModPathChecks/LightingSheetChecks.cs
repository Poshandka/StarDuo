using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework
{
    public record struct Color(int Value)
    {
        public byte R => (byte)Value;
        public byte G => (byte)(Value >> 8);
        public byte B => (byte)(Value >> 16);
        public byte A => (byte)(Value >> 24);
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public enum SurfaceFormat { Color, Other }
    public abstract class Texture
    {
        protected internal virtual void GraphicsDeviceResetting() { }
    }

    public partial class Texture2D : Texture
    {
        internal int Width = 2, Height = 1, LevelCount = 1, Reads;
        internal bool IsDisposed { get; set; }
        internal SurfaceFormat Format { get; set; }
        internal Action? DuringRead;
        internal Color[] Pixels = [new(1), new(2)];
        internal void GetData(Color[] data)
        {
            Reads++;
            DuringRead?.Invoke();
            Pixels.AsSpan(0, data.Length).CopyTo(data);
        }
        internal void SetData(Color[] data)
        {
            HostedSheetToken = null!;
            Pixels = data.ToArray();
            HostedDynamicShader.ObserveSheetUpload(this, 0, 0, Width, Height, data, 0, data.Length);
        }
        internal void Upload(int value)
        {
            HostedSheetToken = null!;
            Pixels[0] = new(value);
        }
    }
}

internal static class LightingSheetChecks
{
    private sealed class RenderTarget : Texture2D { }

    private static void PatchReads(Action<bool, string> check)
    {
        HostedDynamicShader.ReleaseLightingSheets();
        var target = new Texture2D { Width = 37, Height = 29, Pixels = new Color[37 * 29] };
        var expected = new Color[target.Pixels.Length];
        var output = new Color[expected.Length];
        HostedDynamicShader.ReadLightingSheet(target, output);
        var random = new Random(317);
        random.NextBytes(MemoryMarshal.AsBytes(expected.AsSpan()));
        target.HostedSheetToken = null!;
        var bytes = MemoryMarshal.AsBytes(expected.AsSpan()).ToArray();
        HostedDynamicShader.ObserveSheetUpload(target, 0, 0, 37, 29, bytes, 0, bytes.Length);
        Array.Clear(bytes);
        for (int pass = 0; pass < 80; pass++)
        {
            int w = random.Next(1, 37), h = random.Next(1, 29);
            var rect = new Rectangle(random.Next(38 - w), random.Next(30 - h), w, h);
            var patch = new Color[w * h + 7];
            check(HostedDynamicShader.TryReadMapPatch(target, rect, patch) && patch[w * h].Value == 0,
                "bounded patch read");
            for (int y = 0; y < h; ++y)
                if (!patch.AsSpan(y * w, w).SequenceEqual(expected.AsSpan((y + rect.Y) * 37 + rect.X, w)))
                    throw new Exception("overlay pixels changed");
            var token = target.HostedSheetToken;
            target.HostedSheetToken = null!;
            random.NextBytes(MemoryMarshal.AsBytes(patch.AsSpan()));
            HostedDynamicShader.ObserveSheetUpload(target, 0, 0, w, h, patch, 3, w * h, token, rect.X, rect.Y);
            for (int y = 0; y < h; ++y)
                Array.Copy(patch, 3 + y * w, expected, (y + rect.Y) * 37 + rect.X, w);
            Array.Clear(patch);
            HostedDynamicShader.ReadLightingSheet(target, output);
            check(output.SequenceEqual(expected) && target.Reads == 1 && target.HostedSheetToken != token,
                "overlapping patch remains private and rotates the generation");
        }
        check(!HostedDynamicShader.TryReadMapPatch(target, new(36, 28, 2, 1), output), "bounds guard");
        var prior = target.HostedSheetToken;
        target.HostedSheetToken = null!;
        HostedDynamicShader.ObserveSheetUpload(target, 0, 0, 1, 1, new byte[4], 0, 4, prior);
        check(!HostedDynamicShader.TryReadMapPatch(target, new(0, 0, 1, 1), output), "unknown partial write invalidates");
        target.SetData(expected);
        HostedDynamicShader.ReleaseLightingSheets();
        check(!HostedDynamicShader.TryReadMapPatch(target, new(0, 0, 1, 1), output), "memory warning forgets patches");
    }

    private static void ArtMatch(Action<bool, string> check)
    {
        int w = 39;
        var area = new Rectangle(4, 3, 16, 16);
        var data = new Color[w * 26];
        int Match(params ushort[][] patterns) => HostedDynamicShader.MatchCatalogArt(data, w, area, patterns);
        check(Match(new ushort[16]) == 1 && Match() == 0, "transparent art and no masks");
        check(Match(new ushort[15]) < 0 && HostedDynamicShader.MatchCatalogArt(data, w,
            new Rectangle(24, 0, 16, 16), []) < 0, "unsupported match inputs fall back");

        var random = new Random(132);
        for (int trial = 0; trial < 96; trial++)
        {
            var values = new List<(float luma, int x, int y)>();
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int alpha = trial % 3 == 0 ? 128 : random.Next(127, 130);
                    var color = new Color((alpha << 24) | random.Next(trial % 2 == 0 ? 3 : 1 << 24));
                    data[(y + area.Y) * w + x + area.X] = color;
                    if (alpha >= 128)
                        values.Add((.2126f * color.R + .7152f * color.G + .0722f * color.B, x, y));
                }
            var median = values.OrderBy(p => p.luma).ElementAt((values.Count - 1) / 2).luma;
            var mask = new ushort[16];
            foreach (var pixel in values.Where(p => p.luma > median))
                mask[pixel.y] |= (ushort)(1 << pixel.x);
            var changed = mask.ToArray();
            for (int n = 0; n < 24; n++) changed[n % 16] ^= (ushort)(1 << (n / 16));
            check(Match(changed) == 1, "art accepts exactly 24 differing bits");
            changed[13] ^= 0x4000;
            check(Match(changed) == 0 && Match(changed, mask) == 1, "25 bits rejected, later pattern accepted");
        }
    }

    private static void Catalog(Action<bool, string> check)
    {
        HostedDynamicShader.ReleaseLightingSheets();
        var texture = new Texture2D
        {
            Width = 528, Height = 528,
            Pixels = Enumerable.Range(0, 528 * 528).Select(i => new Color(i + 1)).ToArray()
        };
        var visit = new Dictionary<Texture2D, Color[]>();
        Color[] Tile(int x, int y)
        {
            var pixels = HostedDynamicShader.ReadCatalogTile(texture, visit, new(x, y, 16, 16), out int w, out var r);
            if (w != 16 || r != new Rectangle(0, 0, 16, 16)) throw new Exception("invalid catalog stride");
            for (int k=0; k<256; ++k)
                if (pixels[k] != texture.Pixels[x + k%16 + (y + k/16)*texture.Width]) throw new Exception("misaligned light");
            return pixels;
        }
        var original = Tile(512, 512);
        Tile(1, 7);
        check(texture.Reads == 1 && visit.Count == 1, "one shared full read across misses");
        visit.Clear();
        check(ReferenceEquals(original, Tile(512, 512)) && visit.Count == 0, "revisit needs no full sheet");
        var before = Tile(0, 0);
        visit.Clear();
        texture.Upload(72);
        check(Tile(0, 0)[0].Value == 72 && before[0].Value == 1, "same-size change invalidates art");
        texture.Upload(83);
        HostedDynamicShader.ReadCatalogTile(texture, visit, new(0, 0, 16, 16), out _, out _);
        visit.Clear();
        check(Tile(0, 0)[0].Value == 83, "old visit cannot poison a new upload");
        for (int i=0; i<1089; ++i) Tile((i%33)*16, (i/33)*16);
        visit.Clear();
        Tile(0, 0);
        check(visit.Count == 1 && original[255] == texture.Pixels[^1], "bounded eviction preserves outstanding pixels");
        visit.Clear();
        int reads = texture.Reads;
        texture.GraphicsDeviceResetting();
        Tile(0, 0);
        check(texture.Reads == reads+1, "reset invalidates catalog tiles");
        visit.Clear();
        HostedDynamicShader.ReleaseLightingSheets();
        Tile(0, 0);
        check(texture.Reads == reads+2, "low memory flushes catalog tiles");
        visit.Clear();
        var target = new RenderTarget { Width=16, Height=16, Pixels=new Color[256] };
        for (int i=0;i<2;++i)
        {
            visit.Clear();
            var whole = HostedDynamicShader.ReadCatalogTile(target, visit, new(0, 0, 16, 16), out _, out _);
            check(ReferenceEquals(whole,visit[target]), "render targets keep the original path");
        }
        check(target.Reads == 2, "never cache dynamic lighting");
        HostedDynamicShader.ReleaseLightingSheets();
    }

    internal static void Run(Action<bool, string> check)
    {
        string? library = Environment.GetEnvironmentVariable("STARDUO_TEST_LZ4_DLL");
        if (!string.IsNullOrEmpty(library))
        {
            var codec = NativeLibrary.Load(Path.GetFullPath(library));
            NativeLibrary.SetDllImportResolver(typeof(HostedDynamicShader).Assembly,
                (name, _, _) => name == "__Internal" ? codec : IntPtr.Zero);
        }
        ColdLevelChecks.Run(check, !string.IsNullOrEmpty(library));
        var output = new Color[2];
        void Read(Texture2D texture) => HostedDynamicShader.ReadLightingSheet(texture, output);
        ArtMatch(check);
        PatchReads(check);
        {
            HostedDynamicShader.ReleaseLightingSheets();
            var original = new Texture2D();
            var layer = new Texture2D();
            var result = new Color[2];
            HostedDynamicShader.ReadLightingSheet(original, result);
            layer.SetData(result);
            check(layer.HostedSheetToken != null, "matching original upload observed");
            HostedDynamicShader.UploadUpright(layer, [new(3), new(4)]);
            check(layer.HostedSheetToken == null && layer.Pixels[1].Value == 4, "output uploaded and old generation invalidated");
            for (int i = 0; i < 30; ++i)
                HostedDynamicShader.UploadUpright(new Texture2D(), result);
            HostedDynamicShader.ReadLightingSheet(original, result);
            check(original.Reads == 1, "upright siblings never displace the light source");
            layer.SetData(result);
            check(layer.HostedSheetToken != null, "scope restores ordinary uploads");
            HostedDynamicShader.ReleaseLightingSheets();
        }
        Catalog(check);
        var sheet = new Texture2D();
        Read(sheet);
        output[0] = new(70);
        Read(sheet);
        check(sheet.Reads == 1 && output[0].Value == 1, "cached sheet has independent storage");
        sheet.Upload(99);
        Read(sheet);
        check(sheet.Reads == 2 && output[0].Value == 99, "uploaded pixels visible immediately");
        sheet.GraphicsDeviceResetting();
        Read(sheet);
        check(sheet.Reads == 3, "device reset retires cached pixels");
        var fresh = new Texture2D();
        var bytes = new Color[] { new(7), new(11), new(13) };
        HostedDynamicShader.ObserveSheetUpload(fresh, 0, 0, 2, 1, bytes, 1, 2);
        bytes[1] = new(22);
        Read(fresh);
        check(fresh.Reads == 0 && output[0].Value == 11, "new texture seeded from an owned upload copy");
        fresh.Upload(19);
        HostedDynamicShader.ObserveSheetUpload(fresh, 0, 0, 1, 1, bytes, 0, 1);
        Read(fresh);
        check(fresh.Reads == 1 && output[0].Value == 19, "partial writes require a fresh read");
        var special = new RenderTarget();
        Read(special); Read(special);
        check(special.Reads == 2, "render targets and custom textures bypass the cache");
        var changing = new Texture2D();
        changing.DuringRead = () => changing.Upload(7);
        Read(changing); Read(changing);
        check(changing.Reads == 2, "reentrant write prevents publication");
        for (int i = 0; i < 8; ++i) Read(new Texture2D());
        Read(sheet);
        check(sheet.Reads == 4 && output[0].Value == 99, "oldest storage reused without old pixels");
        HostedDynamicShader.ReleaseLightingSheets();
        Read(sheet);
        check(sheet.Reads == 5 && output[0].Value == 99, "fresh pixels after memory warning");
        var interrupted = new Texture2D { DuringRead = HostedDynamicShader.ReleaseLightingSheets };
        Read(interrupted);
        interrupted.DuringRead = null;
        Read(interrupted);
        check(interrupted.Reads == 2, "a read cannot repopulate a retired cache");
        HostedDynamicShader.ReleaseLightingSheets();
        var fixedSheet = new Texture2D();
        var rewritten = new Texture2D();
        Read(fixedSheet);
        for (int i = 0; i < 40; i++)
        {
            var old = rewritten.HostedSheetToken;
            rewritten.Upload(i);
            HostedDynamicShader.ObserveSheetUpload(rewritten, 0, 0, 2, 1, rewritten.Pixels, 0, 2, old);
        }
        Read(rewritten);
        check(rewritten.Reads == 0 && output[0].Value == 39, "latest full replacement retained");
        Read(fixedSheet);
        check(fixedSheet.Reads == 1 && output[0].Value == 1, "old generations do not evict a live sibling");
        HostedDynamicShader.ReleaseLightingSheets();
        if (string.IsNullOrEmpty(library)) return;

        // The compressed data exceeds one workspace. Two raw copies cannot
        // coexist in the cache. Include an incomplete final block and a patch
        // which crosses a block boundary.
        HostedDynamicShader.ReleaseLightingSheets();
        var large = new Texture2D { Width = 400, Height = 4096, Pixels = new Color[400 * 4096] };
        var noise = new Random(331);
        for (int offset = 0; offset < large.Pixels.Length; offset += 4096)
            noise.NextBytes(MemoryMarshal.AsBytes(large.Pixels.AsSpan(offset, 1100)));
        var other = new Texture2D { Width = 400, Height = 4096, Pixels = large.Pixels.ToArray() };
        other.Pixels[^1] = new Color(71);
        var restored = new Color[large.Pixels.Length];
        HostedDynamicShader.ReadLightingSheet(large, restored);
        HostedDynamicShader.ReadLightingSheet(other, restored);
        HostedDynamicShader.ReadLightingSheet(large, restored);
        check(large.Reads == 1 && restored.AsSpan().SequenceEqual(large.Pixels), "large blocked sheet survives second upload");
        HostedDynamicShader.ReadLightingSheet(other, restored);
        check(other.Reads == 1 && restored.AsSpan().SequenceEqual(other.Pixels), "last partial block matches");
        var region = new Color[400];
        check(!HostedDynamicShader.TryReadMapPatch(other, new(0, 655, 400, 1), region),
            "large sheet retains original map patch fallback");
        var generation = other.HostedSheetToken;
        other.HostedSheetToken = null!;
        other.Pixels[655 * 400 + 170] = new Color(92);
        HostedDynamicShader.ObserveSheetUpload(other, 0, 0, 400, 1, region, 0, 400, generation, 0, 655);
        HostedDynamicShader.ReadLightingSheet(other, restored);
        check(other.Reads == 2 && restored.AsSpan().SequenceEqual(other.Pixels), "cross-block write invalidated");
        var odd = new Texture2D { Width = 257, Height = 4097, Pixels = new Color[257 * 4097] };
        odd.Pixels[^1] = new Color(1337);
        restored = new Color[odd.Pixels.Length];
        HostedDynamicShader.ReadLightingSheet(odd, restored);
        Array.Clear(restored);
        HostedDynamicShader.ReadLightingSheet(odd, restored);
        check(odd.Reads == 1 && restored.AsSpan().SequenceEqual(odd.Pixels), "short final LZ4 block");
        HostedDynamicShader.ReleaseLightingSheets();

        // Seven two-MiB sheets cannot all fit as raw pixels. Use the actual
        // native codec and compare every channel, including transparent pixels.
        const int count = 512 * 1024;
        var copy = new Color[count];
        var maps = Enumerable.Range(0, 7).Select(i => new Texture2D
        {
            Width = 512, Height = 1024,
            Pixels = Enumerable.Range(0, count).Select(k => new Color(unchecked((k & 1023) * 0x01010101 + i))).ToArray()
        }).ToArray();
        foreach (var map in maps) HostedDynamicShader.ReadLightingSheet(map, copy);
        foreach (var map in maps)
        {
            Array.Fill(copy, new Color(7));
            HostedDynamicShader.ReadLightingSheet(map, copy);
            check(map.Reads == 1 && copy.AsSpan().SequenceEqual(map.Pixels), "packed working set, exact pixels");
        }
        maps[0].Upload(4096);
        HostedDynamicShader.ReadLightingSheet(maps[0], copy);
        check(maps[0].Reads == 2 && copy.AsSpan().SequenceEqual(maps[0].Pixels), "packed content invalidated");
        var random = new Random(2284);
        random.NextBytes(MemoryMarshal.AsBytes(maps[1].Pixels.AsSpan()));
        maps[1].Upload(9876);
        HostedDynamicShader.ReadLightingSheet(maps[1], copy);
        Array.Clear(copy);
        HostedDynamicShader.ReadLightingSheet(maps[1], copy);
        check(maps[1].Reads == 2 && copy.AsSpan().SequenceEqual(maps[1].Pixels), "incompressible raw fallback");
        var replacement = new Texture2D { Width = 512, Height = 1024, Pixels = maps[2].Pixels.ToArray() };
        HostedDynamicShader.ObserveSheetUpload(replacement, 0, 0, 512, 1024, copy = replacement.Pixels.ToArray(), 0, count);
        Array.Clear(copy);
        HostedDynamicShader.ReadLightingSheet(replacement, copy);
        check(replacement.Reads == 0 && copy.AsSpan().SequenceEqual(replacement.Pixels), "packed upload is privately owned");
        HostedDynamicShader.ReleaseLightingSheets();
        HostedDynamicShader.ReadLightingSheet(replacement, copy);
        check(replacement.Reads == 1 && copy.AsSpan().SequenceEqual(replacement.Pixels), "memory warning clears packed sheets");
        HostedDynamicShader.ReleaseLightingSheets();
    }
}
