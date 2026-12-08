#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

// Cell revisions describe the pixels actually sent. A client can skip any
// number of snapshots and still keep only those cells which match its image.
internal sealed class InventoryAtlas
{
    internal const int Columns = 12, Cell = 64;
    private const int MaxCachedCells = 96;
    private readonly string session = Guid.NewGuid().ToString("N");
    private long[] stamps = [];
    private Color[] pixels = [], readback = [];
    private Slot[] previous = [], pending = [];
    private bool valid, allStock;
    private Rectangle dirty;
    internal string Session => session;
    internal long[] Stamps => stamps;

    private readonly record struct Slot(string? Id, int Quality);

    internal void Begin(int count)
    {
        if (count > MaxCachedCells)
        {
            valid = false;
            pixels = readback = [];
            stamps = [];
            previous = pending = [];
            return;
        }
        if (pending.Length != count)
        {
            pending = new Slot[count];
            previous = new Slot[count];
            valid = false;
        }
        dirty = Rectangle.Empty;
        allStock = true;
    }

    internal void Observe(int index, Item? item, bool fixedSprite)
    {
        if (index >= pending.Length) return;
        allStock &= item == null || fixedSprite;
        var key = new Slot(item?.QualifiedItemId, item?.Quality ?? 0);
        pending[index] = key;
        if (key != previous[index])
        {
            // Include neighbouring cells for vanilla decorations at a cell edge.
            var area = new Rectangle((index % Columns - 1) * Cell, (index / Columns - 1) * Cell, 3 * Cell, 3 * Cell);
            dirty = dirty.IsEmpty ? area : Rectangle.Union(dirty, area);
        }
    }

    private bool previousStock;
    internal Rectangle Region(int height, bool force)
    {
        var full = new Rectangle(0, 0, Columns * Cell, height);
        if (force || !valid || !previousStock || !allStock || dirty.IsEmpty) return full;
        var clip = Rectangle.Intersect(dirty, full);
        return clip.Width * clip.Height < full.Width * full.Height / 2 ? clip : full;
    }

    // Read the exact area just rendered, including any mod decorations in a
    // full fallback. Compare visible pixels before changing native slot stamps.
    internal Color[] Read(RenderTarget2D target, Rectangle region, int height, long revision)
    {
        int width = Columns * Cell, n = region.Width * region.Height;
        if (pending.Length == 0)
        {
            var raw = new Color[n];
            target.GetData(raw);
            return raw;
        }
        if (readback.Length < n) readback = new Color[n];
        target.GetData(0, new Rectangle(0, 0, region.Width, region.Height), readback, 0, n);
        if (pixels.Length != width * height) { pixels = new Color[width * height]; valid = false; }
        var next = valid ? (long[])stamps.Clone() : new long[Columns * height / Cell];
        for (int y = 0; y < region.Height; ++y)
        {
            int row = (region.Y + y) * width + region.X;
            for (int x = 0; x < region.Width; x += Cell)
            {
                var src = readback.AsSpan(y * region.Width + x, Cell);
                var dst = pixels.AsSpan(row + x, Cell);
                if (valid && src.SequenceEqual(dst)) continue;
                src.CopyTo(dst);
                next[(region.Y + y) / Cell * Columns + (region.X + x) / Cell] = revision;
            }
        }
        stamps = next;
        return pixels;
    }

    internal void Finish(bool accepted)
    {
        valid = accepted && pending.Length > 0;
        if (!valid) return;
        previousStock = allStock;
        (previous, pending) = (pending, previous);
    }
}
#endif
