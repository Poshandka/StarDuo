using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Graphics
{
    public partial class Texture2D
    {
        // A slot retains a token, never the texture or device. Writes and
        // reloads retire the token even when dimensions stay the same.
        internal volatile object HostedSheetToken;
#if IOS
        // Read-only ticket for one GL level-zero read on the render thread.
        // Writes, reloads and context resets invalidate the same generation
        // used by the sheet cache. Never accept a render target or Mod subtype.
        public int HostedReadTicket(out object generation)
        {
            generation = null;
            if (GetType() != typeof(Texture2D) || IsDisposed || Format != SurfaceFormat.Color ||
                LevelCount != 1 || glTexture <= 0 || HostedWaiting) return 0;
            generation = HostedSheetToken;
            if (generation == null) HostedSheetToken = generation = new object();
            return glTexture;
        }
        public bool HostedReadValid(object generation) =>
            !IsDisposed && generation != null && ReferenceEquals(HostedSheetToken, generation);
#endif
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
            internal byte[][] Blocks;
            internal int BlockBytes;
            internal bool Compressed => Packed != null || Blocks != null;
            internal int Bytes => Blocks != null ? BlockBytes : Packed?.Length ?? Pixels * 4;
        }

        // A small, byte-bounded LRU on the rendering thread. Only used for the
        // inspected mod's whole Color[] sheet reads, never live render targets.
        [ThreadStatic] private static Sheet[] sheets;
        [ThreadStatic] private static long[] sizes;
        [ThreadStatic] private static int nextSize;
        private const int MaxBytes = 12 * 1024 * 1024;
        private const int MaxPixels = MaxBytes / 4;
        // Reserve both numerical result slots inside the original 12 MiB.
        private const int SheetBudget = MaxBytes - HostedLightingKernels.TerrainBudget;
        private const int WorkspaceBytes = 1024 * 1024;
        private const int MinPackedPixels = 32768;
        [ThreadStatic] private static byte[] workspace;
        private static bool codecUnavailable;

        // The renderer tests only a few 16px lights in each multi-MiB atlas.
        // Keep immutable copies of those exact texels, not a Texture2D or map.
        // Reserve 1 MiB of pixels plus room for the fixed index from the same
        // 12 MiB pool. No new admission for mutable render targets.
        private const int ArtCapacity = 1024;
        private const int ArtBytes = 1536 * 1024;
        [ThreadStatic] private static CatalogTiles catalog;
        private sealed class CatalogTiles
        {
            internal readonly Dictionary<(object, int, int), Color[]> Tiles = new Dictionary<(object, int, int), Color[]>(ArtCapacity);
            internal readonly (object, int, int)[] Keys = new (object, int, int)[ArtCapacity];
            // Never publish an old visit's pixels under a new upload token.
            internal readonly System.Runtime.CompilerServices.ConditionalWeakTable<Color[], object> Origins = new System.Runtime.CompilerServices.ConditionalWeakTable<Color[], object>();
            internal int Next;
        }

        // Only the isolated expansion route installs the three counters.
        public static int[] CatalogCounters { private get; set; }
        private static readonly bool LegacyArt =
            Environment.GetEnvironmentVariable("STARDUO_FULL_LIGHTING_CATALOG") == "1";

        // This runs once per catalogue comparison, including the English-art
        // fallback. Keep both temporary arrays on the stack. Never cache a
        // decision across a sheet edit. -1 dispatches to the original method.
        public static int MatchCatalogArt(Color[] pixels, int stride, Rectangle tile, ushort[][] patterns)
        {
            if (pixels == null || patterns == null || tile.Width != 16 || tile.Height != 16 ||
                stride < 16 || tile.X < 0 || tile.X > stride - 16 ||
                tile.Y < 0 || tile.Y > pixels.Length / stride - 16)
                return -1;

            Span<float> light = stackalloc float[256];
            Span<float> sorted = stackalloc float[256];
            int count = 0;
            for (int y = 0; y < 16; y++)
            {
                int row = (tile.Y + y) * stride + tile.X;
                for (int x = 0; x < 16; x++)
                {
                    Color c = pixels[row + x];
                    float value = -1f;
                    if (c.A >= 128)
                    {
                        value = .2126f * c.R + .7152f * c.G + .0722f * c.B;
                        sorted[count++] = value;
                    }
                    light[y * 16 + x] = value;
                }
            }

            // Lower median, strict greater-than, and bit zero on the left.
            // A fully transparent tile still takes part with an all-zero mask.
            sorted.Slice(0, count).Sort();
            float median = count == 0 ? 0f : sorted[(count - 1) / 2];
            Span<ushort> rows = stackalloc ushort[16];
            for (int y = 0; y < 16; y++)
            {
                int bits = 0;
                for (int x = 0; x < 16; x++)
                    if (light[y * 16 + x] > median) bits |= 1 << x;
                rows[y] = (ushort)bits;
            }
            foreach (var pattern in patterns)
            {
                if (pattern == null || pattern.Length < 16) return -1;
                int distance = 0;
                for (int y = 0; y < 16; y++)
                {
                    distance += System.Numerics.BitOperations.PopCount((uint)(rows[y] ^ pattern[y]));
                    if (distance > 24) break;
                }
                if (distance <= 24) return 1;
            }
            return 0;
        }

        // 'visit' is the original per-build dictionary shared with PairGlow.
        // The original match, English fallback and glow calculations are
        // untouched. English artwork keeps its original coordinates.
        public static Color[] ReadCatalogTile(Texture2D texture, Dictionary<Texture2D, Color[]> visit,
            Rectangle rect, out int stride, out Rectangle local)
        {
            stride = texture.Width;
            local = rect;
            bool eligible = !LegacyArt && texture.GetType() == typeof(Texture2D) &&
                !texture.IsDisposed && texture.Format == SurfaceFormat.Color &&
                rect.Width == 16 && rect.Height == 16 && rect.X >= 0 && rect.Y >= 0 &&
                rect.X <= stride - 16 && rect.Y <= texture.Height - 16 &&
                (long)stride * texture.Height <= MaxPixels;
            var counts = CatalogCounters;
            if (counts != null) ++counts[0];
            var token = texture.HostedSheetToken;
            if (eligible && token != null && catalog != null &&
                catalog.Tiles.TryGetValue((token, rect.X, rect.Y), out var hot))
            {
                stride = 16;
                local = new Rectangle(0, 0, 16, 16);
                if (counts != null) ++counts[1];
                return hot;
            }
            bool fresh = !visit.TryGetValue(texture, out var sheet);
            if (fresh)
            {
                if (counts != null) ++counts[2];
                sheet = new Color[stride * texture.Height];
                token = ReadSheet(texture, sheet);
                visit[texture] = sheet;
            }
            if (!eligible || token == null || texture.HostedSheetToken != token) return sheet;
            if (!fresh && (catalog == null || !catalog.Origins.TryGetValue(sheet, out var origin) || origin != token))
                return sheet;
            if (catalog == null)
            {
                int retained = workspace?.Length ?? 0;
                if (sheets != null)
                    for (int i = 0; i < sheets.Length && sheets[i] != null; ++i)
                    {
                        retained += sheets[i].Bytes;
                        if (retained <= SheetBudget - ArtBytes) continue;
                        Array.Clear(sheets, i, sheets.Length - i);
                        break;
                    }
                catalog = new CatalogTiles();
            }
            var cache = catalog;
            if (fresh) cache.Origins.Add(sheet, token);
            var copy = new Color[256];
            for (int y = 0; y < 16; ++y)
                Array.Copy(sheet, (rect.Y + y) * stride + rect.X, copy, y * 16, 16);
            var key = (token, rect.X, rect.Y);
            if (cache.Keys[cache.Next].Item1 != null) cache.Tiles.Remove(cache.Keys[cache.Next]);
            cache.Keys[cache.Next] = key;
            cache.Next = (cache.Next + 1) % ArtCapacity;
            cache.Tiles[key] = copy;
            stride = 16;
            local = new Rectangle(0, 0, 16, 16);
            return copy;
        }

        // Reuse the native codec already shipped for the game. The workspace
        // counts against the same 12 MiB, never against a second cache. Only
        // attempt a full block when at least 25% of storage can be saved.
        [DllImport("__Internal", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default")]
        internal static extern unsafe int Pack(IntPtr env, IntPtr type, void* src, void* dst, int bytes, int limit);
        [DllImport("__Internal", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe")]
        internal static extern unsafe int Unpack(IntPtr env, IntPtr type, void* src, void* dst, int bytes, int limit);

        private static unsafe int TryPack(ReadOnlySpan<Color> pixels, bool tail = false)
        {
            if (codecUnavailable || (!tail && pixels.Length < MinPackedPixels) || sizeof(Color) != 4) return 0;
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

        // A 400 x 4096 sheet can compress well but still overflow the 1 MiB
        // output buffer. Keep independent lossless blocks under the same LRU
        // limit, without allocating a second full sheet or a larger workspace.
        private const int BlockPixels = WorkspaceBytes / 4;
        private static readonly bool WholeSheets =
            Environment.GetEnvironmentVariable("STARDUO_WHOLE_LIGHTING_SHEETS") == "1";

        private static Sheet TryBlocks(ReadOnlySpan<Color> pixels)
        {
            if (codecUnavailable) return null;
            var blocks = new byte[(pixels.Length + BlockPixels - 1) / BlockPixels][];
            int bytes = 0;
            for (int i = 0; i < blocks.Length; ++i)
            {
                int offset = i * BlockPixels;
                var block = pixels.Slice(offset, Math.Min(BlockPixels, pixels.Length - offset));
                int n = TryPack(block, true);
                if (n <= 0) return null;
                bytes += n;
                blocks[i] = workspace.AsSpan(0, n).ToArray();
            }
            return new Sheet { Blocks = blocks, BlockBytes = bytes };
        }

        private static unsafe bool Restore(Sheet sheet, Color[] pixels)
        {
            if (!sheet.Compressed)
            {
                Array.Copy(sheet.Data, pixels, pixels.Length);
                return true;
            }
            try
            {
                if (sheet.Blocks != null)
                {
                    int offset = 0;
                    foreach (var block in sheet.Blocks)
                    {
                        int n = Math.Min(BlockPixels, pixels.Length - offset);
                        if (n <= 0) return false;
                        fixed (byte* src = block)
                        fixed (Color* dst = &pixels[offset])
                            if (Unpack(IntPtr.Zero, IntPtr.Zero, src, dst, block.Length, n * 4) != n * 4)
                                return false;
                        offset += n;
                    }
                    return offset == pixels.Length;
                }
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
#if IOS
            global::MonoGame.Framework.Utilities.HostedLzxBuffer.Trim();
#endif
            HostedLightingKernels.ReleaseTerrain();
            catalog = null;
            sheets = null;
            sizes = null;
            workspace = null;
            nextSize = 0;
        }

        public static void ReadLightingSheet(Texture2D source, Color[] destination)
            => ReadSheet(source, destination);

        private static object ReadSheet(Texture2D source, Color[] destination)
        {
            if (source.GetType() != typeof(Texture2D) || source.IsDisposed || source.Format != SurfaceFormat.Color
                || destination == null || destination.Length != (long)source.Width * source.Height
                || destination.Length > MaxPixels || destination.Length == 0)
            {
                source.GetData(destination);
                return null;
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
                    return token;
                }
            }

            // An LRU eviction is not a texture write. Keep the identity for
            // cached catalog tiles until SetData or device reset retires it.
            if (token == null) source.HostedSheetToken = token = new object();
            source.GetData(destination);
            if (source.HostedSheetToken != token || source.IsDisposed || !ReferenceEquals(slots, sheets)) return null;
#if IOS
            // Until first bind, GetData already reads our compressed backing.
            // Never keep a second CPU copy for a level still in that state.
            if (source.HostedWaiting) return token;
#endif
            Remember(token, destination);
            return token;
        }

        [ThreadStatic] private static Texture2D uprightOutput;

        // Keep normal uploads and token invalidation. Derived layers of the
        // exact same dimensions must not displace their source before night
        // emission and Radiance consume it.
        public static void UploadUpright(Texture2D texture, Color[] pixels)
        {
            var outer = uprightOutput;
            uprightOutput = texture;
            try { texture.SetData(pixels); }
            finally { uprightOutput = outer; }
        }

        private static readonly bool OriginalPatchReads =
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_MAP_READS") == "1";

        // A validated SMAPI overlay can reuse the exact bytes previously sent
        // to GL. Expand at most one small source per lookup, never a render
        // target. The expanded snapshot replaces its packed slot in the LRU.
        private static Color[] EditableSheet(Texture2D source, object token, Rectangle rect)
        {
            var slots = sheets;
            if (OriginalPatchReads || token == null || slots == null || source.GetType() != typeof(Texture2D)
                || source.IsDisposed || source.LevelCount != 1 || source.Format != SurfaceFormat.Color
                || rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0
                || rect.X > source.Width - rect.Width || rect.Y > source.Height - rect.Height
                || (long)source.Width * source.Height > 640 * 1024)
                return null;

            for (int i = 0; i < slots.Length && slots[i] != null; ++i)
            {
                var hit = slots[i];
                if (hit.Token != token || hit.Pixels != source.Width * source.Height) continue;
                if (hit.Compressed)
                {
                    var pixels = new Color[hit.Pixels];
                    if (!Restore(hit, pixels)) return null;
                    hit.Data = pixels;
                    hit.Packed = null;
                    hit.Blocks = null;
                    hit.BlockBytes = 0;
                }
                if (i > 0)
                {
                    Array.Copy(slots, 0, slots, 1, i);
                    slots[0] = hit;
                }
                int remaining = SheetBudget - (catalog == null ? 0 : ArtBytes) - (workspace?.Length ?? 0);
                int plain = 0;
                for (int j = 0; j < slots.Length && slots[j] != null; ++j)
                {
                    var item = slots[j];
                    remaining -= item.Bytes;
                    if (remaining < 0 || (!item.Compressed && ++plain > 8))
                    {
                        Array.Clear(slots, j, slots.Length - j);
                        break;
                    }
                }
                return hit.Data;
            }
            return null;
        }

        public static bool TryReadMapPatch(Texture2D source, Rectangle rect, Color[] buffer)
        {
            var token = source.HostedSheetToken;
            if (buffer == null || buffer.Length < (long)rect.Width * rect.Height) return false;
            var pixels = EditableSheet(source, token, rect);
            if (pixels == null) return false;
            for (int y = 0; y < rect.Height; ++y)
                Array.Copy(pixels, (rect.Y + y) * source.Width + rect.X, buffer, y * rect.Width, rect.Width);
            return source.HostedSheetToken == token;
        }

        // A warp may upload a fresh Texture2D for the same atlas. Only keep
        // complete, unscaled RGBA uploads of recently requested dimensions on
        // the same thread. Dimensions are an admission filter, never a hit key.
        internal static void ObserveSheetUpload<T>(Texture2D source, int level, int slice,
            int width, int height, T[] data, int first, int count, object previous = null, int x = 0, int y = 0) where T : struct
        {
            if (sizes == null || ReferenceEquals(source, uprightOutput) || level != 0 || slice != 0)
                return;
            if (width != source.Width || height != source.Height)
            {
                // SetData retired the old identity before the GL call. Carry
                // rows forward only after success and issue a new generation
                // for all other consumers, including cached 16px light tiles.
                if (previous == null || source.HostedSheetToken != null || typeof(T) != typeof(Color)
                    || (long)width * height != count || first < 0 || count > data.Length - first) return;
                var pixels = EditableSheet(source, previous, new Rectangle(x, y, width, height));
                if (pixels == null) return;
                var rows = MemoryMarshal.Cast<T, Color>(data.AsSpan(first, count));
                for (int row = 0; row < height; ++row)
                    rows.Slice(row * width, width).CopyTo(pixels.AsSpan((row + y) * source.Width + x, width));
                source.HostedSheetToken = sheets[0].Token = new object();
                return;
            }
            if (source.GetType() != typeof(Texture2D) || source.Format != SurfaceFormat.Color
                || source.IsDisposed || (typeof(T) != typeof(Color) && typeof(T) != typeof(byte))
                || Array.IndexOf(sizes, ((long)width << 32) | (uint)height) < 0)
                return;
#if IOS
            if (source.HostedWaiting) return;
#endif
            var rgba = System.Runtime.InteropServices.MemoryMarshal.Cast<T, Color>(data.AsSpan(first, count));
            if (rgba.Length == 0 || rgba.Length > MaxPixels || rgba.Length != (long)width * height) return;
            // An upload invalidates its previous generation even when the
            // dimensions are unchanged. Don't fill the LRU with dead copies.
            if (previous != null)
            {
                for (int i = 0; i < sheets.Length && sheets[i] != null; i++)
                {
                    if (sheets[i].Token != previous) continue;
                    Array.Copy(sheets, i + 1, sheets, i, sheets.Length - i - 1);
                    sheets[sheets.Length - 1] = null;
                    break;
                }
            }
            var token = new object();
            source.HostedSheetToken = token;
            Remember(token, rgba);
        }

        private static void Remember(object token, ReadOnlySpan<Color> pixels)
        {
            var slots = sheets;
            bool large = !WholeSheets && pixels.Length > 4 * BlockPixels;
            var split = large ? TryBlocks(pixels) : null;
            int packed = large ? 0 : TryPack(pixels);
            int bytes = split?.Bytes ?? (packed > 0 ? packed : pixels.Length * 4);
            int budget = catalog == null ? SheetBudget : SheetBudget - ArtBytes;
            if (bytes > budget - WorkspaceBytes) workspace = null;
            if (bytes > budget) return;
            int keep = 0, used = bytes + (workspace?.Length ?? 0);
            int plain = split != null || packed > 0 ? 0 : 1;
            while (keep < slots.Length - 1 && slots[keep] is Sheet current)
            {
                if (used + current.Bytes > budget || (!current.Compressed && ++plain > 8)) break;
                used += current.Bytes;
                ++keep;
            }
            // Only recycle an evicted array of the exact representation and
            // length. The destination is always privately owned.
            Sheet reuse = null;
            for (int i = keep; i < slots.Length && slots[i] != null; ++i)
                if (packed > 0 ? slots[i].Packed?.Length == packed : slots[i].Data?.Length == pixels.Length)
                { reuse = slots[i]; break; }
            if (split != null) reuse = split;
            else if (packed > 0)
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
