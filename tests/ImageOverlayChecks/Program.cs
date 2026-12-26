using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Text.Json;

// Use real MonoGame colors, rectangles and surface formats. The texture memory
// stands in for GPU transfers so edge padding and readbacks can be checked.
var rng = new Random(2291);
string?[] paths = [null, "", "   ", @"  \Content/Maps\中文\a.zh-CN.xnb ", "/one//two/", "Maps/Town", "A\0B"];
const string alphabet = "a.字_-1\0/ \\//\t";
for (int i = 0; i < 20000; i++)
{
    var path = i < paths.Length ? paths[i] : new string(Enumerable.Range(0, rng.Next(80))
        .Select(_ => alphabet[rng.Next(alphabet.Length)]).ToArray());
    if (Original.PathUtilities.NormalizeAssetName(path) != StardewModdingAPI.Toolkit.Utilities.PathUtilities.NormalizeAssetName(path))
        throw new Exception($"Path mismatch at {i}");
    if (path != null && path.Intersect(Path.GetInvalidPathChars()).Any() != (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
        throw new Exception($"Path validation mismatch at {i}");
}
Console.WriteLine("PASS 20000 asset names and validation checks");

var random = new Random(291);
int tests = 0, skipped = 0, reads = 0;
HostedImageOverlay.Measure = true;
for (int i = 0; i < 3000; i++)
{
    int width = random.Next(1, 63), height = random.Next(1, 46);
    int first = width * random.Next(0, 6);
    var area = new Rectangle(random.Next(0, 6), random.Next(0, 3), width, height);
    var source = new Color[first + area.Width * area.Height + 12];
    Array.Fill(source, Color.White);
    Texture2D target = new(area.Right + 3, area.Bottom + 2);
    for (int j = 0; j < target.Pixels.Length; j++) target.Pixels[j] = Sample(random.Next(256));
    Texture2D expected = new(target.Width, target.Height);
    target.Pixels.CopyTo(expected.Pixels, 0);
    for (int y = 0; y < height; y++)
    for (int x = 0; x < width; x++)
    {
        int alpha = (i % 6) switch
        {
            0 => random.Next(5),
            1 => 255,
            2 => x == width / 2 && y == height / 2 ? 0 : 255,
            3 => x < 2 || y < 2 || x >= width - 2 ? 4 : 255,
            4 => (x + y) % 2 == 0 ? 5 : 254,
            _ => random.Next(256)
        };
        source[first + y * width + x] = Sample(alpha);
    }
    var copy = source.ToArray();
    Reference.Apply(expected, source, first, area);
    if (!HostedImageOverlay.Apply(target, source, first, area, 5) ||
        !target.Pixels.SequenceEqual(expected.Pixels) || !source.SequenceEqual(copy))
        throw new Exception($"Overlay mismatch in case {i}");
    if (target.Reads > 1 || target.Writes > 1 || (i % 6 == 0 && target.Writes != 0) ||
        (i % 6 is 1 or 3 && target.Reads != 0) ||
        (i % 6 == 2 && width > 2 && height > 2 && target.Reads != 1))
        throw new Exception($"Unexpected transfers in case {i}");
    tests++;
    if (target.Writes == 0) skipped++;
    reads += target.Reads;
}
var t = new Texture2D(1, 1);
Fallback(new CustomTexture());
Fallback(new Texture2D(1,1) { Format = SurfaceFormat.Bgra4444 });
Foundation.NSThread.IsMain = false;
Fallback(t);
Console.WriteLine($"PASS {tests} overlays, {skipped} blank, {reads} reads, 3 fallbacks");
Console.WriteLine(JsonSerializer.Serialize(HostedImageOverlay.Snapshot()));

Color Sample(int alpha) => new(random.Next(alpha + 1), random.Next(alpha + 1), random.Next(alpha + 1), alpha);
static void Fallback(Texture2D texture)
{
    if (HostedImageOverlay.Apply(texture, [Color.White], 0, new(0,0,1,1), 5) || texture.Reads + texture.Writes != 0)
        throw new Exception("Unsupported texture or thread was handled.");
}

class CustomTexture() : Texture2D(1,1);
class Texture2D(int width, int height)
{
    public readonly int Width = width, Height = height;
    public Rectangle Bounds => new(0,0,Width,Height);
    public SurfaceFormat Format = SurfaceFormat.Color;
    public readonly Color[] Pixels = new Color[width * height];
    public int Reads, Writes;
    public void GetData(int level, Rectangle r, Color[] data, int offset, int size) => Transfer(false,level,r,data,offset,size);
    public void SetData(int level, Rectangle r, Color[] data, int offset, int size) => Transfer(true,level,r,data,offset,size);
    private void Transfer(bool upload, int level, Rectangle rect, Color[] data, int offset, int size)
    {
        if (level != 0 || !Bounds.Contains(rect) || rect.Width * rect.Height != size)
            throw new Exception("Invalid transfer");
        if (upload) Writes++; else Reads++;
        for (int y = 0; y < rect.Height; y++)
        {
            var a = Pixels.AsSpan((rect.Y + y) * Width + rect.X, rect.Width);
            var b = data.AsSpan(offset + y * rect.Width, rect.Width);
            if (upload) b.CopyTo(a); else a.CopyTo(b);
        }
    }
}
namespace Foundation { static class NSThread { public static bool IsMain = true; } }
