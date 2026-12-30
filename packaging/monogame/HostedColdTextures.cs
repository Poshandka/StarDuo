using System;
using System.Runtime.InteropServices;
using System.Threading;
#if IOS
using MonoGame.OpenGL;
#endif

namespace Microsoft.Xna.Framework.Graphics
{
    // Only the owner texture holds the compressed level. No asset-name cache,
    // eviction or references to the caller's mutable SetData buffer.
    internal sealed class HostedColdLevel
    {
        private const int BlockSize = 256 * 1024;
        private const long Limit = 224L << 20;
        private static long packed, logical;
        [ThreadStatic] private static byte[] work;
        private static bool unavailable;
        private static bool verified;

        private readonly byte[][] blocks;
        internal readonly int Rows, Stride, Height;
        private int bytes;

        private HostedColdLevel(int width, int height)
        {
            Stride = width * 4;
            Height = height;
            Rows = BlockSize / Stride;
            blocks = new byte[(height + Rows - 1) / Rows][];
        }

        internal static string Report() =>
            $"waitingBytes={Interlocked.Read(ref logical)} storedBytes={Interlocked.Read(ref packed)}";

        internal static bool Eligible(int width, int height) =>
            !unavailable && width > 0 && width <= BlockSize / 4 && height > 0 &&
            (long)width * height >= 16384 && (long)width * height <= 16 * 1024 * 1024;

        internal static bool Known<T>() where T : struct =>
            typeof(T) == typeof(byte) || typeof(T) == typeof(Color) ||
            typeof(T) == typeof(uint) || typeof(T) == typeof(int);

        internal static unsafe HostedColdLevel TryPack(ReadOnlySpan<byte> data, int width, int height)
        {
            if (!Eligible(width, height) || data.Length != width * height * 4) return null;
            long budget = Math.Min(Limit - Interlocked.Read(ref packed), data.Length * 3 / 5);
            if (budget <= 0) return null;
            var sheet = new HostedColdLevel(width, height);
            // LZ4 bound for one block, including incompressible final rows.
            if (work == null) work = new byte[BlockSize + BlockSize / 255 + 16];
            try
            {
                for (int i = 0; i < sheet.blocks.Length; ++i)
                {
                    int offset = i * sheet.Rows * sheet.Stride;
                    var src = data.Slice(offset, Math.Min(data.Length - offset, sheet.Rows * sheet.Stride));
                    int size;
                    fixed (byte* p = src)
                    fixed (byte* dst = work)
                        size = HostedDynamicShader.Pack(IntPtr.Zero, IntPtr.Zero, p, dst, src.Length, work.Length);
                    if (size <= 0 || size > work.Length || sheet.bytes + size > budget) return null;
                    sheet.blocks[i] = work.AsSpan(0, size).ToArray();
                    sheet.bytes += size;
                    if (!verified)
                    {
                        // Verify both native entry points before surrendering the source.
                        if (!sheet.Inflate(i).SequenceEqual(src)) { unavailable = true; return null; }
                        verified = true;
                    }
                }
            }
            catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException || e is InvalidOperationException)
            {
                unavailable = true;
                return null;
            }
            if (Interlocked.Add(ref packed, sheet.bytes) > Limit)
            {
                Interlocked.Add(ref packed, -sheet.bytes);
                return null;
            }
            Interlocked.Add(ref logical, data.Length);
            return sheet;
        }

        internal void Release()
        {
            Interlocked.Add(ref packed, -bytes);
            Interlocked.Add(ref logical, -Stride * Height);
        }

        internal unsafe ReadOnlySpan<byte> Inflate(int index)
        {
            int count = Math.Min(Height - index * Rows, Rows) * Stride;
            var src = blocks[index];
            if (work == null) work = new byte[BlockSize + BlockSize / 255 + 16];
            fixed (byte* p = src)
            fixed (byte* dst = work)
                if (HostedDynamicShader.Unpack(IntPtr.Zero, IntPtr.Zero, p, dst, src.Length, count) != count)
                    throw new InvalidOperationException("Incomplete texture block.");
            return work.AsSpan(0, count);
        }

        // MonoGame validates the requested rectangle and destination before the
        // platform call. Decode only the blocks intersecting the requested rows.
        internal bool Read(int x, int y, int width, int height, Span<byte> dst)
        {
            if (x < 0 || y < 0 || width < 1 || height < 1 || x > Stride / 4 - width ||
                y > Height - height || dst.Length != 4 * width * height) return false;
            int pitch = 4 * width;
            for (int end = y + height; y < end;)
            {
                var block = Inflate(y / Rows);
                int n = Math.Min(Rows - y % Rows, end - y);
                if (pitch == Stride)
                    block.Slice((y % Rows) * Stride, pitch * n).CopyTo(dst);
                else
                    for (int i = 0; i < n; ++i)
                        block.Slice((y % Rows + i) * Stride + x * 4, pitch).CopyTo(dst.Slice(i * pitch));
                dst = dst.Slice(n * pitch);
                y += n;
            }
            return true;
        }
    }

#if IOS
    public partial class Texture2D
    {
        private static readonly bool Eager = Environment.GetEnvironmentVariable("STARDUO_EAGER_TEXTURES") == "1";
        internal bool HostedWaiting;
        private HostedColdLevel cold;

        public static string HostedColdReport() => HostedColdLevel.Report();

        private bool HostedDelayStorage(int width, int height, bool mipmap, SurfaceFormat format, SurfaceType type, bool shared)
        {
            HostedWaiting = !Eager && type == SurfaceType.Texture && !mipmap && !shared &&
                ArraySize == 1 && format == SurfaceFormat.Color && GetType() == typeof(Texture2D) &&
                HostedColdLevel.Eligible(width, height);
            return HostedWaiting;
        }

        private bool HostedStage<T>(int level, int slice, Rectangle rect, T[] data, int start, int count) where T : struct
        {
            if (level == 0 && slice == 0 && rect.X == 0 && rect.Y == 0 &&
                rect.Width == ActualWidth && rect.Height == ActualHeight && HostedColdLevel.Known<T>())
            {
                var next = HostedColdLevel.TryPack(MemoryMarshal.AsBytes(data.AsSpan(start, count)), ActualWidth, ActualHeight);
                if (next != null)
                {
                    Interlocked.Exchange(ref cold, next)?.Release();
                    return true;
                }
            }
            // A partial write needs every untouched pixel. Once materialized, all
            // later writes take the original path, even while the slot stays bound.
            HostedBindPending();
            return false;
        }

        private bool HostedRead<T>(int level, int slice, Rectangle rect, T[] data, int start, int count) where T : struct
        {
            var source = cold;
            if (source != null && level == 0 && slice == 0 && HostedColdLevel.Known<T>() &&
                source.Read(rect.X, rect.Y, rect.Width, rect.Height, MemoryMarshal.AsBytes(data.AsSpan(start, count))))
                return true;
            HostedBindPending();
            return false;
        }

        private void HostedBindPending()
        {
            var previous = GraphicsExtensions.GetBoundTexture2D();
            try
            {
                HostedBindAndMaterialize();
            }
            finally
            {
                if (previous != glTexture) GL.BindTexture(TextureTarget.Texture2D, previous);
            }
        }

        // Keep glTexture negative until storage is required. Mods which probe
        // the native handle (e.g. Gradual Seasons) then use normal SetData for
        // their first patch instead of writing into a level with no storage.
        // GenerateGLTextureIfRequired also binds it and sets the sampler defaults.
        internal unsafe void HostedBindAndMaterialize()
        {
            if (glTexture < 0)
                GenerateGLTextureIfRequired();
            else
                GL.BindTexture(TextureTarget.Texture2D, glTexture);
            GraphicsExtensions.CheckGLError();
            var source = cold;
            GL.TexImage2D(TextureTarget.Texture2D, 0, glInternalFormat, ActualWidth, ActualHeight,
                0, glFormat, glType, IntPtr.Zero);
            GraphicsExtensions.CheckGLError();
            if (source != null)
            {
                GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
                for (int row = 0; row < source.Height; row += source.Rows)
                {
                    var data = source.Inflate(row / source.Rows);
                    fixed (byte* p = data)
                        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, row, ActualWidth,
                            data.Length / source.Stride, glFormat, glType, (IntPtr)p);
                    GraphicsExtensions.CheckGLError();
                }
            }
            HostedDropPending();
        }

        internal void HostedDropPending()
        {
            HostedWaiting = false;
            Interlocked.Exchange(ref cold, null)?.Release();
        }
    }
#endif
}
