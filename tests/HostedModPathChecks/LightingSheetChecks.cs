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
    }
}
