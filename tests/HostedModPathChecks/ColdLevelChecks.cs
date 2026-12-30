using Microsoft.Xna.Framework.Graphics;

internal static class ColdLevelChecks
{
    internal static void Run(Action<bool, string> check, bool codec)
    {
        const int width = 257, height = 527, stride = width * 4;
        check(!HostedColdLevel.Eligible(127, 128) && HostedColdLevel.Eligible(128, 128) &&
            !HostedColdLevel.Eligible(4096, 4097), "reject tiny and oversized sheets");
        var src = new byte[stride * height + 7];
        var pixels = src.AsSpan(3, stride * height);
        for (int i = 0; i < pixels.Length; ++i) pixels[i] = (byte)(i * 73 + i / stride);
        var original = pixels.ToArray();
        var before = HostedColdLevel.Report();
        check(HostedColdLevel.TryPack(pixels.Slice(1), width, height) == null, "exact byte count");
        var level = HostedColdLevel.TryPack(pixels, width, height);
        if (!codec)
        {
            check(level == null && HostedColdLevel.Report() == before, "no native codec falls back");
            return;
        }
        if (level == null) throw new Exception("Failed to pack compressible level");
        Array.Clear(src);
        try
        {
            check(HostedColdLevel.Report() != before, "account for owned bytes");
            int y = level.Rows - 3, h = height - y;
            var rect = new byte[16 + 4 * 201 * h];
            Array.Fill(rect, (byte)23);
            check(level.Read(21, y, 201, h, rect.AsSpan(8, rect.Length - 16)), "read across blocks");
            check(rect[7] == 23 && rect[^8] == 23, "preserve destination guards");
            for (int row = 0; row < h; ++row)
                if (!rect.AsSpan(8 + row * 804, 804).SequenceEqual(original.AsSpan((row + y) * stride + 84, 804)))
                    throw new Exception("RGBA order or ownership changed");
            check(!level.Read(0, 0, width, height, src.AsSpan(0, 1)) &&
                !level.Read(1, 0, width, height, pixels), "invalid range falls back");
            check(level.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                "complete sheet and short final block");
        }
        finally { level.Release(); }
        if (!OperatingSystem.IsWindows())
        {
            string scratch = Directory.CreateTempSubdirectory("sheet-check-").FullName;
            var sheet = HostedColdLevel.TryPack(original, width, height)!;
            try
            {
                check(!sheet.TryMap(scratch, long.MaxValue) && !sheet.TryMap(Path.Combine(scratch, "missing")),
                    "space and path failure stay in RAM");
                check(sheet.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                    "read after failed mapping");
                check(sheet.TryMap(scratch, 0) && !sheet.TryMap(scratch, 0) &&
                    !Directory.EnumerateFileSystemEntries(scratch).Any(), "unlinked immutable backing");
                Array.Clear(src);
                check(sheet.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                    "mapping outlives its descriptor");
                Parallel.For(0, 16, i =>
                {
                    var data = new byte[160 * 12 * 4];
                    int y = sheet.Rows - 6;
                    if (!sheet.Read(i, y, 160, 12, data)) throw new Exception("mapped region");
                    for (int row = 0; row < 12; ++row)
                        if (!data.AsSpan(row * 640, 640).SequenceEqual(original.AsSpan((row + y) * stride + i * 4, 640)))
                            throw new Exception("bad mapped pixels");
                });
            }
            finally { sheet.Release(); Directory.Delete(scratch); }
            sheet.Release();
            check(!sheet.Read(0, 0, width, height, pixels) && HostedColdLevel.Report() == before,
                "mapped bytes retired exactly once, stale read falls back");
        }
        new Random(333).NextBytes(pixels);
        check(HostedColdLevel.TryPack(pixels, width, height) == null &&
            HostedColdLevel.Report() == before, "incompressible fallback and balanced accounting");
    }
}
