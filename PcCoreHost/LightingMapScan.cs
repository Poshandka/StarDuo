using System.Runtime.CompilerServices;
using xTile.Layers;
using xTile.Tiles;

// Keep the mod's original scan quota, layer iteration and invalidation timing.
// Dispatch one contiguous chunk instead of reentering xTile per tile from the interpreter.
internal static class LightingMapScan
{
    internal static ulong MixRange(object source, int start, int end, ulong hash)
    {
        var layer = (Layer)source;
        int width = layer.LayerWidth;
        var tiles = layer.Tiles;
        unchecked
        {
            for (int i = start; i < end; ++i)
            {
                var tile = tiles[i % width, i / width];
                ulong id = 0;
                if (tile != null)
                {
                    id = (uint)RuntimeHelpers.GetHashCode(tile.TileSheet);
                    var frames = (tile as AnimatedTile)?.TileFrames;
                    int index = frames is { Length: > 0 } ? frames[0].TileIndex : tile.TileIndex;
                    id = id * 16777619UL ^ (uint)index;
                    if (frames != null) id = id * 16777619UL ^ (uint)frames.Length;
                    ++id;
                }
                hash = (hash ^ id) * 1099511628211UL;
            }
        }
        return hash;
    }

    // Keep allocation and the output arrays in DynamicShader. Visit the same
    // cells, in the same order, in one AOT call per layer instead of crossing
    // into xTile from the interpreter on every tile.
    internal static void Populate(object source, int group, int width, int height,
        object lookup, object aliases, int[] sheets, int[] indices)
    {
        var layer = (Layer)source;
        var ids = (System.Collections.Generic.Dictionary<TileSheet, int>)lookup;
        var frames = (System.Collections.Generic.List<(int, int, int, long)>)aliases;
        int cols = System.Math.Min(width, layer.LayerWidth);
        int rows = System.Math.Min(height, layer.LayerHeight);
        var tiles = layer.Tiles;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                var tile = tiles[x, y];
                if (tile == null || !ids.TryGetValue(tile.TileSheet, out int sheet)) continue;
                int cell = y * width + x;
                sheets[cell] = sheet;
                var animation = (tile as AnimatedTile)?.TileFrames;
                int index = animation is { Length: > 0 } ? animation[0].TileIndex : tile.TileIndex;
                indices[cell] = index;
                if (group == 0 || animation is not { Length: > 1 }) continue;
                long key = ((long)cell << 28) | ((long)sheet << 20) | (uint)index;
                for (int i = 1; i < animation.Length; i++)
                {
                    var frame = animation[i];
                    if (ids.TryGetValue(frame.TileSheet, out int other) &&
                        (other != sheet || frame.TileIndex != index))
                        frames.Add((cell, other, frame.TileIndex, key));
                }
            }
        }
    }
}
