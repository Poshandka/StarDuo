using System.Buffers.Binary;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework;
using StardewModdingAPI.Framework.Content;

namespace StardewModdingAPI
{
    // The real interface is provided by SMAPI. Only its public data contract
    // is needed for these ownership / lifetime tests.
    public interface IRawTextureData
    {
        int Width { get; }
        int Height { get; }
        Color[] Data { get; }
    }
}

internal static class TitleSheetChecks
{
    private sealed class ShortReads(byte[] file) : MemoryStream(file)
    {
        public override int Read(Span<byte> data) => base.Read(data[..Math.Min(9, data.Length)]);
    }

    private static byte[] Input(int width, int height, int length = 34000)
    {
        byte[] bytes = new byte[length];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, 0x89504E470D0A1A0AUL);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 0x49484452);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    internal static void Run(Action<bool, string> check)
    {
        object target = new();
        int finished = 0;
        bool Upload(int size = 16) => HostedFarmUploads.Defer(target, 0, 0, size, size);
        check(!Upload(), "ordinary uploads unchanged");
        var batch = new HostedFarmUploads(target, () => finished++);
        try
        {
            using (batch)
            {
                check(!HostedFarmUploads.Defer(new object(), 0, 0, 1, 1) &&
                    !HostedFarmUploads.Defer(target, 1, 0, 1, 1) &&
                    !HostedFarmUploads.Defer(target, 0, 1, 1, 1), "other texture, mip, slice wait normally");
                bool other = true;
                var thread = new Thread(() => other = Upload());
                thread.Start(); thread.Join();
                check(!other, "worker never inherits main upload scope");
                for (int i = 1; i < 16; i++) check(Upload(), "defer only wait");
                check(!Upload() && !Upload(1024) && Upload(), "count and byte bound");
                throw new TestInterruption();
            }
        }
        catch (TestInterruption) { }
        batch.Dispose();
        check(batch.Uploads == 18 && batch.Waits == 3 && finished == 1 && !Upload(), "flush once even on failure");
        using (new HostedFarmUploads(target, () => finished++)) check(!Upload(1024), "one full batch");
        check(finished == 1, "no duplicate boundary wait");

        var sprite = new Texture2D { Name = "sprite", Width = 16, Height = 16 };
        bool Icon() => HostedFarmUploads.DeferIcon(sprite, 0, 16, 16);
        using (new HostedFarmUploads(target, () => finished++)) check(!Icon(), "no icons in editor scope");
        var icons = new HostedFarmUploads(null!, () => finished++);
        using (icons)
        {
            check(!Upload() && !HostedFarmUploads.DeferIcon(sprite, 1, 16, 16) &&
                !HostedFarmUploads.DeferIcon(sprite, 0, 384, 96), "exclude partial, mip and large uploads");
            sprite.LevelCount = 2;
            check(!Icon(), "exclude mipmapped icons");
            sprite.LevelCount = 1;
            for (int i = 1; i <= 66; i++)
                check(Icon() == (i % 16 != 0), "bounded visible icon group");
        }
        check(icons.Waits == 5 && finished == 2 && !Icon(), "last icon wait before draw");

        check(TitleSheetReuse.IsMapSheet("Maps/spring_town") && TitleSheetReuse.IsMapSheet(@"maps\spring_beach") &&
            !TitleSheetReuse.IsMapSheet("Mods/Maps/foo") && !TitleSheetReuse.IsMapSheet("MapsExtra/foo") &&
            !TitleSheetReuse.IsMapSheet("Maps/") && !TitleSheetReuse.IsMapSheet("LooseSprites/Cursors"),
            "map sheet scope");
        bool indoor = Environment.GetEnvironmentVariable("STARDUO_DISABLE_TITLE_REUSE") != "1" &&
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_INDOOR_SHEETS") != "1";
        check(TitleSheetReuse.IsIndoorSheet("Maps/summer_town") == indoor &&
            TitleSheetReuse.IsIndoorSheet(@"maps\townInterior.zh-CN") == indoor &&
            !TitleSheetReuse.IsIndoorSheet("LooseSprites/Cursors") && !TitleSheetReuse.IsIndoorSheet("MapsExtra/test"),
            "indoor scope and independent opt-out");

        const int w = 512, h = 256;
        byte[] bytes = Input(w, h);
        var colors = new Color[w * h];
        colors[513] = new Color(99);
        check(TitleSheetReuse.Enter(false) == null, "ordinary editor stays on original path");
        if (Environment.GetEnvironmentVariable("STARDUO_DISABLE_TITLE_REUSE") == "1")
        {
            check(TitleSheetReuse.Enter(true) == null, "title opt-out");
            return;
        }
        TitleSheetReuse.Source? escaped = null;
        try
        {
            using var edit = TitleSheetReuse.Enter(true)!;
            using var file = new ShortReads(bytes);
            check(edit != null && TitleSheetReuse.Current == edit, "scope begins");
            check(edit!.Read(file, out var image) == null && image!.SequenceEqual(bytes) && file.Position == 0, "short reads");
            var first = edit.Store(image!, w, h, colors);
            var next = edit.Read(file, out image)!;
            check(next != null && image == null && first != next && file.Position == 0, "no repeat snapshot or shared view");
            check(next!.Pixels.Slice(513, 3).SequenceEqual(colors.AsSpan(513, 3)), "sub-rectangle");
            check(next.Pixels.Slice(w, w).SequenceEqual(colors.AsSpan(w, w)), "full row with offset");
            var copy = new Color[w * 2 + 1];
            var fastRows = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SHEET_ROWS") != "1";
            copy[^1] = colors[513];
            check(next.TryCopyRows(0, 1, w, 2, copy) == fastRows && copy[^1].Equals(colors[513]) &&
                (!fastRows || copy.AsSpan(0, 2 * w).SequenceEqual(colors.AsSpan(w, 2 * w))),
                "full rows preserve offset and rented tail");
            check(next.TryCopyRows(1, 0, 3, 2, copy) == fastRows &&
                (!fastRows || copy[3].Equals(colors[513]) && copy[0].Equals(colors[1])),
                "cropped rows preserve source stride");
            check(!next.TryCopyRows(-1, 0, 2, 2, copy) && !next.TryCopyRows(0, 0, 1, 0, copy) &&
                !next.TryCopyRows(w - 1, 0, 2, 2, copy) && !next.TryCopyRows(0, h, 1, 1, copy) &&
                !next.TryCopyRows(0, 0, w, 3, copy) && !next.TryCopyRows(int.MaxValue, 1, 2, 2, copy) &&
                !next.TryCopyRows(0, 0, w, h, colors), "invalid or aliased copy retains original path");
            copy[3] = default;
            check(next.Pixels[513].Equals(colors[513]), "destination writes do not reach the cached source");
            first.Data[513] = new Color(-4);
            check(!fastRows || (first.TryCopyRows(1, 1, 1, 1, copy) && copy[0].Value == -4),
                "copy observes a mod's detached pixel edit");
            check(first.Pixels[513].Value == -4 && next.Pixels[513].Value == 99, "write isolation");
            check(ReferenceEquals(first.Data, first.Data) && !ReferenceEquals(first.Data, next.Data), "stable writable data");
            escaped = edit.Read(file, out _)!;
            var references = new Color[8][];
            Parallel.For(0, references.Length, i => references[i] = escaped.Data);
            check(references.All(a => ReferenceEquals(a, references[0])), "concurrent materialization");
            bool independent = false;
            Thread worker = new(() => independent = TitleSheetReuse.Current == null);
            worker.Start();
            worker.Join();
            check(independent, "thread isolation");
            using (TitleSheetReuse.Enter(true))
            {
                check(TitleSheetReuse.Current == null, "nested editor suppressed");
                using (TitleSheetReuse.Enter(false))
                    check(TitleSheetReuse.Current == null, "nested ordinary editor suppressed");
            }
            check(TitleSheetReuse.Current == edit && edit.Read(file, out _) != null, "restore parent");
            bytes[^1] ^= 1;
            check(edit.Read(file, out image) == null && image!.SequenceEqual(bytes), "last byte changed, same length");
            check(!ReferenceEquals(image, bytes) && file.Position == 0, "immutable encoded snapshot");
            var other = new Color[w * h];
            edit.Store(image!, w, h, other);
            bytes[^1] ^= 1;
            check(edit.Read(file, out _) == null, "single cache entry");
            foreach (var sample in new[] { new byte[4], Input(1, 1), Input(0, -1), Input(int.MaxValue, int.MaxValue),
                     Input(w, h, 2 * 1024 * 1024 + 1), new byte[34000] })
            {
                using var stream = new MemoryStream(sample);
                check(edit.Read(stream, out image) == null && image == null && stream.Position == 0, "bypass incompatible input");
            }
            throw new TestInterruption();
        }
        catch (TestInterruption) { }
        check(TitleSheetReuse.Current == null, "exception unwinds scope");
        check(escaped != null && escaped.Pixels[513].Value == 99, "escaped view readable after disposal");
        using (var fresh = TitleSheetReuse.Enter(true)!)
        using (var reopened = new MemoryStream(bytes))
            check(fresh.Read(reopened, out _) == null, "ordinary editors stay isolated");
        MapSources(check);
    }

    private static void MapSources(Action<bool, string> check)
    {
        const int w = 512, h = 256;
        byte[] png = Input(w, h);
        Color[] pixels = new Color[w * h];
        pixels[3] = new Color(17);
        bool enabled = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_MAP_SOURCES") != "1";
        using (var edit = TitleSheetReuse.Enter(true, map: true)!)
        {
            var first = edit.Store(png, w, h, pixels);
            first.Data[3] = new Color(22);
            using (TitleSheetReuse.Enter(true, map: true))
                check(TitleSheetReuse.Current == null, "nested map edit remains isolated");
        }
        using var file = new ShortReads(png);
        using (var other = TitleSheetReuse.Enter(true)!)
            check(other.Read(file, out _) == null, "map source cannot escape to ordinary editor");
        using (var edit = TitleSheetReuse.Enter(true, map: true)!)
        {
            var hit = edit.Read(file, out var snapshot);
            check(file.Position == 0 && (hit != null) == enabled && (snapshot == null) == enabled,
                "verified source across map edits and opt-out");
            if (enabled)
            {
                check(hit!.Width == w && hit.Height == h && hit.Pixels[3].Value == 17, "map source owns immutable pixels");
                hit.Data[3] = new Color(34);
                check(edit.Read(file, out _)!.Pixels[3].Value == 17, "map hit retains copy-on-write");
            }
        }
        byte[] changed = (byte[])png.Clone();
        changed[^1] ^= 1;
        using (var edit = TitleSheetReuse.Enter(true, map: true)!)
        using (var stream = new ShortReads(changed))
            check(edit.Read(stream, out var replacement) == null && stream.Position == 0 &&
                replacement!.SequenceEqual(changed), "matching length, different last byte");
        bool isolated = false;
        var worker = new Thread(() =>
        {
            using var edit = TitleSheetReuse.Enter(true, map: true)!;
            isolated = edit.Read(file, out _) == null;
        });
        worker.Start();
        worker.Join();
        check(isolated, "different render threads do not share sources");
        GC.KeepAlive(png);
        GC.KeepAlive(pixels);
        var recent = new TitleSheetReuse.MapSources();
        var weak = RememberTemporary(recent);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        check(!weak.Bytes.IsAlive && !weak.Pixels.IsAlive && recent.Find(file, png.Length) == null,
            "map cache keeps no image or encoded bytes alive");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Bytes, WeakReference Pixels) RememberTemporary(TitleSheetReuse.MapSources recent)
    {
        byte[] bytes = Input(512, 256);
        Color[] pixels = new Color[512 * 256];
        recent.Remember(bytes, pixels, 512, 256);
        return (new WeakReference(bytes), new WeakReference(pixels));
    }

    private sealed class TestInterruption : Exception { }
}
