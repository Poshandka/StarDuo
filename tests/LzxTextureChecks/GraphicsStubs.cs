using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Framework.Utilities;

// Keep the real LZX decoder, texture readers, scratch pool and lighting sheet
// observer. Replace only services needed by those classes outside the iOS host.
namespace Microsoft.Xna.Framework.Content
{
    class ContentLoadException(string message) : Exception(message);
    abstract class ContentTypeReader<T>
    {
        protected internal abstract T Read(ContentReader reader, T existingInstance);
    }
    class ContentReader(Stream stream) : BinaryReader(stream)
    {
        public int sharedResourceCount;
        public GraphicsDevice GetGraphicsDevice() => new();
    }
    static class ContentManager
    {
        public static ByteBufferPool ScratchBufferPool;
    }
}

namespace Microsoft.Xna.Framework
{
    public record struct Rectangle(int X, int Y, int Width, int Height);
    public record struct Color(uint PackedValue)
    {
        public byte R => (byte)PackedValue;
        public byte G => (byte)(PackedValue >> 8);
        public byte B => (byte)(PackedValue >> 16);
        public byte A => (byte)(PackedValue >> 24);
    }
    static class MathHelper { public static bool IsPowerOfTwo(int n) => (n & (n - 1)) == 0; }
    static class Threading { public static void BlockOnUIThread(Action act) => act(); }
    static class HostedTimeline
    {
        public enum Kind { LightingSheet }
        public static long Start() => 0;
        public static void Finish(Kind kind, long start, int size, int bytes) { }
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    static class HostedLightingKernels
    {
        internal const int TerrainBudget = 1024 * 1024;
        public static void ReleaseTerrain() { }
    }
    public class GraphicsDevice
    {
        public GraphicsDevice GraphicsCapabilities => this;
        public bool SupportsNonPowerOfTwo => true;
        public bool SupportsDxt1 => false;
        public bool SupportsS3tc => false;
    }
    static class Formats
    {
        public static int GetSize(this SurfaceFormat format) => 4;
    }
    public class Texture
    {
        protected internal virtual void GraphicsDeviceResetting() { }
    }
    public partial class Texture2D(GraphicsDevice device, int width, int height, bool mips, SurfaceFormat format) : Texture
    {
        public GraphicsDevice GraphicsDevice => device;
        internal bool HostedWaiting;
        internal int glTexture = 1;
        public int LevelCount => mips ? 2 : 1;
        public bool Mips => mips;
        public int Width { get; private set; } = width;
        public int Height { get; private set; } = height;
        public void SetImageSize(int w, int h) => (Width, Height) = (w, h);
        public SurfaceFormat Format => format;
        public bool IsDisposed => false;
        public int Offset, Reads, Uploads;
        public byte[] Bytes;
        public void SetData(Color[] data) => throw new NotSupportedException();
        public void SetData(int level, Rectangle? rect, byte[] data, int first, int count)
        {
            Offset = first;
            Uploads++;
            Bytes = data.AsSpan(first, count).ToArray();
            HostedSheetToken = null;
            HostedDynamicShader.ObserveSheetUpload(this, level, 0, Width, Height, data, first, count);
        }
        public void GetData(Color[] colors)
        {
            Reads++;
            Bytes.CopyTo(MemoryMarshal.AsBytes(colors.AsSpan()));
        }
    }
}
