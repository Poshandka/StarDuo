using System;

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
        }

        // A small, byte-bounded LRU on the rendering thread. Only used for the
        // inspected mod's whole Color[] sheet reads, never live render targets.
        [ThreadStatic] private static Sheet[] sheets;
        [ThreadStatic] private static long[] sizes;
        [ThreadStatic] private static int nextSize;
        private const int MaxPixels = 12 * 1024 * 1024 / 4;

        public static void ReleaseLightingSheets()
        {
            sheets = null;
            sizes = null;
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
            var slots = sheets ?? (sheets = new Sheet[8]);
            if (sizes == null) sizes = new long[8];
            long key = ((long)source.Width << 32) | (uint)source.Height;
            if (Array.IndexOf(sizes, key) < 0) sizes[nextSize++ & 7] = key;
            var token = source.HostedSheetToken;
            if (token != null)
            {
                for (int i = 0; i < slots.Length && slots[i] != null; ++i)
                {
                    var hit = slots[i];
                    if (hit.Token != token || hit.Data.Length != destination.Length) continue;
                    Array.Copy(hit.Data, destination, destination.Length);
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
            if (source.HostedSheetToken != token || source.IsDisposed) return;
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
            if (rgba.Length != width * height) return;
            var token = new object();
            source.HostedSheetToken = token;
            Remember(token, rgba);
        }

        private static void Remember(object token, ReadOnlySpan<Color> pixels)
        {
            var slots = sheets;
            int keep = 0, count = pixels.Length;
            while (keep < slots.Length - 1 && slots[keep] != null && count + slots[keep].Data.Length <= MaxPixels)
                count += slots[keep++].Data.Length;
            // Reuse only an evicted, privately owned array. No consumer ever
            // gets a reference to it. Refresh every byte before publication.
            Sheet reuse = null;
            for (int i = keep; i < slots.Length && slots[i] != null; ++i)
                if (slots[i].Data.Length == pixels.Length) { reuse = slots[i]; break; }
            if (reuse == null) reuse = new Sheet { Data = new Color[pixels.Length] };
            pixels.CopyTo(reuse.Data);
            reuse.Token = token;
            Array.Clear(slots, keep, slots.Length - keep);
            Array.Copy(slots, 0, slots, 1, keep);
            slots[0] = reuse;
        }
    }
}
