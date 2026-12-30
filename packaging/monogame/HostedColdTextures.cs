using System;
using System.IO;
using System.IO.MemoryMappedFiles;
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

        // Keep small sheets in memory. Only large content sets use temporary
        // storage. The live limit above covers both kinds of backing. Also
        // cap writes for the entire process so hot replacements cannot churn.
        private static long mappedBytes;
#if IOS
        private static readonly bool RamOnly =
            Environment.GetEnvironmentVariable("STARDUO_RAM_TEXTURES") == "1";
        private static long writeBudgetUsed;
        private static int mapDisabled;
#endif
        private byte[][] blocks;
        private int[] offsets;
        private MemoryMappedViewAccessor view;
        internal readonly int Rows, Stride, Height;
        private int bytes, retired;

        private HostedColdLevel(int width, int height)
        {
            Stride = width * 4;
            Height = height;
            Rows = BlockSize / Stride;
            blocks = new byte[(height + Rows - 1) / Rows][];
        }

        internal static string Report() =>
            $"waitingBytes={Interlocked.Read(ref logical)} storedBytes={Interlocked.Read(ref packed)} mappedBytes={Interlocked.Read(ref mappedBytes)}";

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
#if IOS
            if (!RamOnly && sheet.bytes >= 32 * 1024 && Interlocked.Read(ref packed) >= (12L << 20) &&
                Volatile.Read(ref mapDisabled) == 0 && Interlocked.Read(ref writeBudgetUsed) < Limit * 2)
            {
                if (Interlocked.Add(ref writeBudgetUsed, sheet.bytes) <= Limit * 2 && !sheet.TryMap())
                    Volatile.Write(ref mapDisabled, 1);
            }
#endif
            return sheet;
        }

        // Unlink an exclusively created file *before* writing any pixels.
        // No game file, named cache, or writable file descriptor backs a
        // published view. A failed admission leaves the original blocks intact.
        internal bool TryMap(string directory = null, long reserve = 1L << 30)
        {
            if (blocks == null || Volatile.Read(ref retired) != 0) return false;
            MemoryMappedViewAccessor candidate = null;
            try
            {
                string root = directory ?? Path.GetTempPath();
                if (new DriveInfo(root).AvailableFreeSpace - bytes < reserve) return false;
                var starts = new int[blocks.Length + 1];
                string name = Path.Combine(root, Path.GetRandomFileName());
                using (var f = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite,
                                              FileShare.Delete, 1, FileOptions.None))
                {
                    File.Delete(name);
                    for (int i = 0; i < blocks.Length; ++i)
                    {
                        f.Write(blocks[i], 0, blocks[i].Length);
                        starts[i + 1] = starts[i] + blocks[i].Length;
                    }
                    f.Flush();
                    if (f.Length != bytes || starts[blocks.Length] != bytes) return false;
                    using (var map = MemoryMappedFile.CreateFromFile(f, null, bytes,
                        MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true))
                        candidate = map.CreateViewAccessor(0, bytes, MemoryMappedFileAccess.Read);
                }
                offsets = starts;
                view = candidate;
                candidate = null;
                blocks = null;
                Interlocked.Add(ref mappedBytes, bytes);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException)
            {
                return false;
            }
            finally { candidate?.Dispose(); }
        }

        internal void Release()
        {
            if (Interlocked.Exchange(ref retired, 1) != 0) return;
            if (view != null)
            {
                lock (view) view.Dispose();
                Interlocked.Add(ref mappedBytes, -bytes);
            }
            Interlocked.Add(ref packed, -bytes);
            Interlocked.Add(ref logical, -Stride * Height);
        }

        internal unsafe ReadOnlySpan<byte> Inflate(int index)
        {
            int count = Math.Min(Height - index * Rows, Rows) * Stride;
            if (view == null) return Decode(blocks[index], count);
            var handle = view.SafeMemoryMappedViewHandle;
            byte* address = null;
            handle.AcquirePointer(ref address);
            try
            {
                int start = offsets[index];
                // Decode copies into thread-local storage. No pointer escapes.
                return Decode(new ReadOnlySpan<byte>(address + view.PointerOffset + start,
                    offsets[index + 1] - start), count);
            }
            finally { handle.ReleasePointer(); }
        }

        private static unsafe ReadOnlySpan<byte> Decode(ReadOnlySpan<byte> src, int count)
        {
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
            if (Volatile.Read(ref retired) != 0) return false;
            if (view == null) return ReadRows(x, y, width, height, dst);
            // Do not retire the view between rows of a background GetData.
            lock (view)
                return Volatile.Read(ref retired) == 0 && ReadRows(x, y, width, height, dst);
        }

        private bool ReadRows(int x, int y, int width, int height, Span<byte> dst)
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
