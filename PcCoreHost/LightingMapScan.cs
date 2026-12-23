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
}
