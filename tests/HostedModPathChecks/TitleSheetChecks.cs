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
            first.Data[513] = new Color(-4);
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
        using var fresh = TitleSheetReuse.Enter(true)!;
        using var reopened = new MemoryStream(bytes);
        check(fresh.Read(reopened, out _) == null, "no reuse across edits");
    }

    private sealed class TestInterruption : Exception { }
}
