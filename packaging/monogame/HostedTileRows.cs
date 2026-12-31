using System;

namespace Microsoft.Xna.Framework.Graphics
{
    public static partial class HostedDynamicShader
    {
        public static void MeasureQuad(in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br,
            out float left, out float right, out float top, out float bottom)
        {
            left = MathF.Min(MathF.Min(tl.Position.X, tr.Position.X), MathF.Min(bl.Position.X, br.Position.X));
            right = MathF.Max(MathF.Max(tl.Position.X, tr.Position.X), MathF.Max(bl.Position.X, br.Position.X));
            top = MathF.Min(MathF.Min(tl.Position.Y, tr.Position.Y), MathF.Min(bl.Position.Y, br.Position.Y));
            bottom = MathF.Max(MathF.Max(tl.Position.Y, tr.Position.Y), MathF.Max(bl.Position.Y, br.Position.Y));
        }

        // The original bgt comparisons are ordered. An unordered extent
        // must still reach the mod's classifier, even when its UVs are invalid.
        public static bool MeasureTileQuad(in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br,
            out float left, out float right, out float top, out float bottom)
        {
            MeasureQuad(in tl, in tr, in bl, in br, out left, out right, out top, out bottom);
            return !(MathF.Abs(right - left - 64f) > .02f || MathF.Abs(bottom - top - 64f) > .02f);
        }

        // Materialize the mod's six original values in one renderer call.
        // Never hold a reference into the batch across EmitReplacement.
        public static void ReadTileQuad(object source, out Texture2D texture, out float key,
            out VertexPositionColorTexture tl, out VertexPositionColorTexture tr,
            out VertexPositionColorTexture bl, out VertexPositionColorTexture br)
        {
            var item = (SpriteBatchItem)source;
            texture = item.Texture;
            key = item.SortKey;
            tl = item.vertexTL;
            tr = item.vertexTR;
            bl = item.vertexBL;
            br = item.vertexBR;
        }

        // Preserve round-to-even, the original tolerance and the two unordered
        // comparisons. The caller still uses the unrounded X later.
        public static bool TileCell(float x, float y, out float col, out float row)
        {
            col = MathF.Round(x / 64f);
            row = MathF.Round(y / 64f);
            return !(MathF.Abs(x - col * 64f) > .02f || MathF.Abs(y - row * 64f) > .02f);
        }

        // Each edit replaces one original sprite with zero or more appended
        // sprites. Keep the displaced item in the reusable tail, exactly once.
        // The mod still emits replacements and owns the final copy and clear.
        public static void MergeTileEdit(object[] items, object[] order, int index, int outputEnd,
            ref int source, ref int replacement, ref int write, ref int recycled)
        {
            CopyTileRun(items, source, order, ref write, index - source);
            CopyTileRun(items, replacement, order, ref write, outputEnd - replacement);
            order[recycled++] = items[index];
            source = index + 1;
            replacement = outputEnd;
        }

        private static void CopyTileRun(object[] items, int from, object[] order, ref int write, int count)
        {
            if (count == 0) return;
            if (count == 1) order[write] = items[from];
            else Array.Copy(items, from, order, write, count);
            write += count;
        }

        // One bounded table per rendering thread. A sorted layer and a front
        // layer can repeatedly evict each other from a direct-mapped table.
        // Keep four adjacent entries per bucket, with a FIFO eviction on a
        // full bucket. Hits never write, and the total capacity is unchanged.
        private const int TileRowCapacity = 8192;
        private const int Ways = 4;
        [ThreadStatic] private static object tileRowOwner;
        [ThreadStatic] private static TileRows[] tileRows;

        // A disabled effect won't request another resolver and would otherwise
        // keep the previous location's entire rule graph alive on this thread.
        public static void ReleaseMapRows()
        {
            tileRowOwner = null;
            if (tileRows != null) Array.Clear(tileRows, 0, tileRows.Length);
        }

        private struct TileRows
        {
            public object Semantics;
            public int X, Y, Sheet, Tile, Roof;
            public float Left, Right;
            public int Result;

            public bool Matches(int x, int y, int sheet, int tile, object semantics)
                => X == x && Y == y && Sheet == sheet && Tile == tile && ReferenceEquals(Semantics, semantics);
        }

        private static int TileRowSlot(int x, int y, int sheet, int tile)
            => (unchecked(x * 73856093 ^ y * 19349663 ^ sheet * 83492791 ^ tile * 105943)
                & (TileRowCapacity / Ways - 1)) * Ways;

        public static int ReadTileRows(object resolver, int x, int y, object semantics, int sheet, int tile,
            out float left, out float right, out int roof)
        {
            left = right = -1;
            roof = -1;
            if (resolver == null) return -1;
            var rows = tileRows;
            if (!ReferenceEquals(tileRowOwner, resolver))
            {
                if (rows == null) rows = tileRows = new TileRows[TileRowCapacity];
                else if (tileRowOwner != null) Array.Clear(rows, 0, rows.Length);
                tileRowOwner = resolver;
                return -1;
            }
            int first = TileRowSlot(x, y, sheet, tile);
            for (int i = first; i < first + Ways; ++i)
            {
                ref var found = ref rows[i];
                if (found.Result == 0) break;
                if (!found.Matches(x, y, sheet, tile, semantics)) continue;
                left = found.Left;
                right = found.Right;
                roof = found.Roof;
                return found.Result - 1;
            }
            return -1;
        }

        public static void RememberTileRows(object resolver, int x, int y, object semantics, int sheet, int tile,
            ref float left, ref float right, ref int roof, bool upright)
        {
            if (resolver == null || !ReferenceEquals(tileRowOwner, resolver)) return;
            var rows = tileRows;
            int first = TileRowSlot(x, y, sheet, tile);
            int i = first;
            for (; i < first + Ways; ++i)
                if (rows[i].Result == 0 || rows[i].Matches(x, y, sheet, tile, semantics)) break;
            if (i == first + Ways)
            {
                // A full bucket is rare. Move entries only on eviction so a
                // walking camera can retire tiles from the previous view.
                for (i = first; i < first + Ways - 1; ++i) rows[i] = rows[i + 1];
            }
            rows[i] = new TileRows
            {
                X = x, Y = y, Semantics = semantics, Sheet = sheet, Tile = tile,
                Left = left, Right = right, Roof = roof, Result = upright ? 2 : 1
            };
        }
    }
}
