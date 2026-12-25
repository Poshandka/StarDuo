using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework
{
    public record struct Color(int Value);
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
        internal int Width = 2, Height = 1, Reads;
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

    internal static void Run(Action<bool, string> check)
    {
        string? library = Environment.GetEnvironmentVariable("STARDUO_TEST_LZ4_DLL");
        if (!string.IsNullOrEmpty(library))
        {
            var codec = NativeLibrary.Load(Path.GetFullPath(library));
            NativeLibrary.SetDllImportResolver(typeof(HostedDynamicShader).Assembly,
                (name, _, _) => name == "__Internal" ? codec : IntPtr.Zero);
        }
        var output = new Color[2];
        void Read(Texture2D texture) => HostedDynamicShader.ReadLightingSheet(texture, output);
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
        if (string.IsNullOrEmpty(library)) return;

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
