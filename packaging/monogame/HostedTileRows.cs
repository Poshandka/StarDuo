using System;

namespace Microsoft.Xna.Framework.Graphics
{
    public static partial class HostedDynamicShader
    {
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
                else Array.Clear(rows, 0, rows.Length);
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
