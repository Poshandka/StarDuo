using System;
using System.Runtime.InteropServices;

namespace Microsoft.Xna.Framework.Graphics
{
    public partial class Texture2D
    {
        // A slot retains a token, never the texture or device. Writes and
        // reloads retire the token even when dimensions stay the same.
        internal volatile object HostedSheetToken;
        protected internal override void GraphicsDeviceResetting()
        {
            HostedSheetToken = null;
            base.GraphicsDeviceResetting();
        }
    }

    public static partial class HostedDynamicShader
    {
        private sealed class Sheet
        {
            internal object Token;
            internal Color[] Data;
            internal byte[] Packed;
            internal int Pixels;
            internal int Bytes => Packed?.Length ?? Pixels * 4;
        }

        // A small, byte-bounded LRU on the rendering thread. Only used for the
        // inspected mod's whole Color[] sheet reads, never live render targets.
        [ThreadStatic] private static Sheet[] sheets;
        [ThreadStatic] private static long[] sizes;
        [ThreadStatic] private static int nextSize;
        private const int MaxBytes = 12 * 1024 * 1024;
        private const int MaxPixels = MaxBytes / 4;
        private const int WorkspaceBytes = 1024 * 1024;
        private const int MinPackedPixels = 32768;
        [ThreadStatic] private static byte[] workspace;
        private static bool codecUnavailable;

        // Reuse the native codec already shipped for the game. The workspace
        // counts against the same 12 MiB, never against a second cache. Only
        // attempt a full block when at least 25% of storage can be saved.
        [DllImport("__Internal", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default")]
        private static extern unsafe int Pack(IntPtr env, IntPtr type, void* src, void* dst, int bytes, int limit);
        [DllImport("__Internal", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe")]
        private static extern unsafe int Unpack(IntPtr env, IntPtr type, void* src, void* dst, int bytes, int limit);

        private static unsafe int TryPack(ReadOnlySpan<Color> pixels)
        {
            if (codecUnavailable || pixels.Length < MinPackedPixels || sizeof(Color) != 4) return 0;
            if (workspace == null) workspace = new byte[WorkspaceBytes];
            try
            {
                fixed (Color* src = pixels)
                fixed (byte* dst = workspace)
                    return Pack(IntPtr.Zero, IntPtr.Zero, src, dst, pixels.Length * 4, Math.Min(WorkspaceBytes, pixels.Length * 3));
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                codecUnavailable = true;
                workspace = null;
                return 0;
            }
        }

        private static unsafe bool Restore(Sheet sheet, Color[] pixels)
        {
            if (sheet.Packed == null)
            {
                Array.Copy(sheet.Data, pixels, pixels.Length);
                return true;
            }
            try
            {
                fixed (byte* src = sheet.Packed)
                fixed (Color* dst = pixels)
                    return Unpack(IntPtr.Zero, IntPtr.Zero, src, dst, sheet.Packed.Length, pixels.Length * 4) == pixels.Length * 4;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                codecUnavailable = true;
                return false;
            }
        }

        public static void ReleaseLightingSheets()
        {
            sheets = null;
            sizes = null;
            workspace = null;
            nextSize = 0;
        }

        public static void ReadLightingSheet(Texture2D source, Color[] destination)
        {
            if (source.GetType() != typeof(Texture2D) || source.IsDisposed || source.Format != SurfaceFormat.Color
                || destination == null || destination.Length != (long)source.Width * source.Height
                || destination.Length > MaxPixels || destination.Length == 0)
            {
                source.GetData(destination);
                return;
            }
            var slots = sheets ?? (sheets = new Sheet[24]);
            if (sizes == null) sizes = new long[16];
            long key = ((long)source.Width << 32) | (uint)source.Height;
            if (Array.IndexOf(sizes, key) < 0) sizes[nextSize++ & (sizes.Length - 1)] = key;
            var token = source.HostedSheetToken;
            if (token != null)
            {
                for (int i = 0; i < slots.Length && slots[i] != null; ++i)
                {
                    var hit = slots[i];
                    if (hit.Token != token || hit.Pixels != destination.Length) continue;
#if IOS
                    long start = HostedTimeline.Start();
#endif
                    if (!Restore(hit, destination)) break;
#if IOS
                    if (start != 0) HostedTimeline.Finish(HostedTimeline.Kind.LightingSheet, start, hit.Pixels * 4, hit.Bytes);
#endif
                    if (i > 0)
                    {
                        Array.Copy(slots, 0, slots, 1, i);
                        slots[0] = hit;
                    }
                    return;
                }
            }

            source.HostedSheetToken = token = new object();
            source.GetData(destination);
            if (source.HostedSheetToken != token || source.IsDisposed || !ReferenceEquals(slots, sheets)) return;
            Remember(token, destination);
        }

        // A warp may upload a fresh Texture2D for the same atlas. Only keep
        // complete, unscaled RGBA uploads of recently requested dimensions on
        // the same thread. Dimensions are an admission filter, never a hit key.
        internal static void ObserveSheetUpload<T>(Texture2D source, int level, int slice,
            int width, int height, T[] data, int first, int count) where T : struct
        {
            if (sizes == null || level != 0 || slice != 0 || width != source.Width || height != source.Height
                || source.GetType() != typeof(Texture2D) || source.Format != SurfaceFormat.Color
                || source.IsDisposed || (typeof(T) != typeof(Color) && typeof(T) != typeof(byte))
                || Array.IndexOf(sizes, ((long)width << 32) | (uint)height) < 0)
                return;
            var rgba = System.Runtime.InteropServices.MemoryMarshal.Cast<T, Color>(data.AsSpan(first, count));
            if (rgba.Length == 0 || rgba.Length > MaxPixels || rgba.Length != (long)width * height) return;
            var token = new object();
            source.HostedSheetToken = token;
            Remember(token, rgba);
        }

        private static void Remember(object token, ReadOnlySpan<Color> pixels)
        {
            var slots = sheets;
            int packed = TryPack(pixels);
            int bytes = packed > 0 ? packed : pixels.Length * 4;
            if (bytes > MaxBytes - WorkspaceBytes) workspace = null;
            int keep = 0, used = bytes + (workspace?.Length ?? 0);
            int plain = packed > 0 ? 0 : 1;
            while (keep < slots.Length - 1 && slots[keep] is Sheet current)
            {
                if (used + current.Bytes > MaxBytes || (current.Packed == null && ++plain > 8)) break;
                used += current.Bytes;
                ++keep;
            }
            // Only recycle an evicted array of the exact representation and
            // length. The destination is always privately owned.
            Sheet reuse = null;
            for (int i = keep; i < slots.Length && slots[i] != null; ++i)
                if (packed > 0 ? slots[i].Packed?.Length == packed : slots[i].Data?.Length == pixels.Length)
                { reuse = slots[i]; break; }
            if (packed > 0)
            {
                if (reuse == null) reuse = new Sheet { Packed = new byte[packed] };
                Array.Copy(workspace, reuse.Packed, packed);
            }
            else
            {
                if (reuse == null) reuse = new Sheet { Data = new Color[pixels.Length] };
                pixels.CopyTo(reuse.Data);
            }
            reuse.Pixels = pixels.Length;
            reuse.Token = token;
            Array.Clear(slots, keep, slots.Length - keep);
            Array.Copy(slots, 0, slots, 1, keep);
            slots[0] = reuse;
        }
    }
}
