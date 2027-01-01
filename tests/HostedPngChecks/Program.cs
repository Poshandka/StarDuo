using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using SkiaSharp;
using StardewModdingAPI.Framework.ContentManagers;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidDataException(reason);
}

// Match the original premultiplied SKBitmap -> Color[] copy, including RGB
// under fully transparent pixels. No device, texture upload or player writes.
static int Compare(Stream input)
{
    var output = HostedPng.Decode(input, out int w, out int h);
    Check(input.CanRead && input.Position == 0, "decoder took ownership or didn't rewind");
    if (output == null)
    {
        Check(w == 0 && h == 0, "dimensions returned on failure");
        return 0;
    }
    using var bitmap = SKBitmap.Decode(input);
    Check(w == bitmap.Width && h == bitmap.Height && output.Length == w*h, "dimensions differ");
    using var source = bitmap.PeekPixels();
    var expected = new Color[output.Length];
    var rgba = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
    var pin = GCHandle.Alloc(expected, GCHandleType.Pinned);
    try { Check(source.ReadPixels(rgba, pin.AddrOfPinnedObject(), rgba.RowBytes), "reference read"); }
    finally { pin.Free(); }
    Check(MemoryMarshal.AsBytes(output.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan())),
        "pixel comparison failed");
    return output.Length * 4;
}

static byte[] Fixture(int width, int height, bool opaque)
{
    using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888,
        opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
    for (int y = 0; y < height; ++y)
        for (int x = 0; x < width; ++x)
            bitmap.SetPixel(x, y, new SKColor((byte)x, (byte)y, (byte)(x*31-y),
                opaque ? (byte)255 : (byte)(x+y)));
    using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

var image = Fixture(257, 259, false);
Check(Compare(new MemoryStream(image)) == 257*259*4, "alpha");
Check(Compare(new MemoryStream(Fixture(256, 256, true))) == 256*256*4, "opaque");
Check(Compare(new MemoryStream(Fixture(255, 256, true))) == 0, "small sprite");
Check(Compare(new MemoryStream(image[..(image.Length/2)])) == 0, "truncated image");
Check(Compare(new MemoryStream(new byte[40])) == 0, "not a PNG");
var changed = (byte[])image.Clone();
changed[16] = 127;
Check(Compare(new MemoryStream(changed)) == 0, "overflow");
using var shared = new MemoryStream(image);
shared.Position = 1;
Check(HostedPng.Decode(shared, out _, out _) == null && shared.Position == 1, "nonzero offset");
shared.Position = 0;
var a = HostedPng.Decode(shared, out _, out _)!;
var b = HostedPng.Decode(shared, out _, out _)!;
Check(!ReferenceEquals(a, b) && a.Length == b.Length, "independent buffers");

int direct = 0, other = 0, largest = 0;
long bytes = 0;
foreach (var root in args)
{
    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false, MatchCasing = MatchCasing.CaseInsensitive };
    foreach (var file in Directory.EnumerateFiles(root, "*.png", options))
    {
        using var stream = File.OpenRead(file);
        int size = Compare(stream);
        if (size > 0) direct++;
        else other++;
        largest = Math.Max(largest, size);
        bytes += size;
    }
}
Console.WriteLine($"PNG checks passed. Additional inputs: direct={direct}, fallback={other}, bytes={bytes}, largest={largest}");
