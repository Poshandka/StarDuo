#if PRECOMPILED_PC_CORE
using xTile;
using xTile.Dimensions;
using xTile.Layers;
using xTile.ObjectModel;
using xTile.Tiles;

/// <summary>Round-trip live maps through Stardew's zoom-aware Tbin codec.</summary>
internal static class CheckpointMapCodec
{
    // Doors and map overrides retain tiles from the live map. Replacing that
    // map also replaces its sheets, so those cached tiles fail xTile's
    // ownership check the next time the player enters the location.
    internal static bool RestoreTiles(Map live, Map saved, Size liveTileSize)
    {
        if(saved.Layers[0].TileSize!=liveTileSize || live.Layers.Count!=saved.Layers.Count ||
            live.TileSheets.Count!=saved.TileSheets.Count)return false;
        var owners=new Dictionary<TileSheet,TileSheet>();
        foreach(var source in saved.TileSheets)
        {
            var owner=live.GetTileSheet(source.Id);
            if(owner==null || owner.SheetSize!=source.SheetSize || owner.TileSize!=source.TileSize)return false;
            owners.Add(source,owner);
        }
        foreach(var source in saved.Layers)
            if(live.GetLayer(source.Id) is not Layer target || target.LayerSize!=source.LayerSize)return false;

        foreach(var source in saved.Layers)
        {
            var target=live.GetLayer(source.Id);
            for(int y=0;y<source.LayerHeight;y++)
                for(int x=0;x<source.LayerWidth;x++)
                {
                    var tile=source.Tiles[x,y];
                    var existing=target.Tiles[x,y];
                    if(tile==null)
                    {
                        if(existing!=null)target.Tiles[new Location(x,y)]=null;
                    }
                    else if(!SameTile(tile,existing,owners))
                    {
                        Tile replacement;
                        if(tile is AnimatedTile animated)
                        {
                            var frames=Array.ConvertAll(animated.TileFrames,frame=>Rebind(frame,target,owners));
                            replacement=new AnimatedTile(target,frames,animated.FrameInterval);
                            replacement.Properties.CopyFrom(tile.Properties);
                        }
                        else replacement=Rebind((StaticTile)tile,target,owners);
                        target.Tiles[x,y]=replacement;
                    }
                }
        }
        return true;
    }
    private static StaticTile Rebind(StaticTile source,Layer target,Dictionary<TileSheet,TileSheet> owners)
    {
        var tile=new StaticTile(target,owners[source.TileSheet],source.BlendMode,source.TileIndex);
        tile.Properties.CopyFrom(source.Properties);
        return tile;
    }
    private static bool SameTile(Tile saved,Tile? existing,Dictionary<TileSheet,TileSheet> owners)
    {
        if(existing==null || !SameProperties(saved.Properties,existing.Properties))return false;
        if(saved is StaticTile)
            return existing is StaticTile && owners[saved.TileSheet]==existing.TileSheet &&
                saved.TileIndex==existing.TileIndex && saved.BlendMode==existing.BlendMode;
        if(saved is not AnimatedTile a || existing is not AnimatedTile b || a.FrameInterval!=b.FrameInterval)return false;
        var left=a.TileFrames;var right=b.TileFrames;
        if(left.Length!=right.Length)return false;
        for(int i=0;i<left.Length;i++)
            if(!SameTile(left[i],right[i],owners))return false;
        return true;
    }
    private static bool SameProperties(IPropertyCollection a,IPropertyCollection b)
    {
        if(a.Count!=b.Count)return false;
        foreach(var pair in a)
            if(!b.TryGetValue(pair.Key,out var value) || pair.Value.Type!=value.Type ||
                pair.Value.ToString()!=value.ToString())return false;
        return true;
    }
    internal static Map Load(Stream stream, Layer reference)
    {
        // xTile stores tile size in a static field shared by every layer and
        // every map. Snapshot it before Load; normalizing once per layer would
        // repeatedly divide the same global value and corrupt all map bounds.
        var originalSize=reference.TileSize;
        try
        {
            int zoom=Layer.zoom;
            if(zoom<1)throw new InvalidDataException("The game's map scale is invalid.");
            var map=xTile.Format.FormatManager.Instance.BinaryFormat.Load(stream);
            if(map.Layers.Count==0)throw new InvalidDataException("The checkpoint map has no layers.");
            var loaded=map.Layers[0].TileSize;
            if(loaded.Width%zoom!=0||loaded.Height%zoom!=0)
                throw new InvalidDataException("The checkpoint has invalid tile dimensions.");
            var size=new Size(loaded.Width/zoom,loaded.Height/zoom);
            // Old checkpoints may contain sizes multiplied on every previous
            // restore. Repair only an exact power of the codec's scale factor.
            if(zoom>1)
            {
                var candidate=size;
                while(candidate.Width>originalSize.Width&&candidate.Height>originalSize.Height&&
                    candidate.Width%zoom==0&&candidate.Height%zoom==0)
                {
                    var smaller=new Size(candidate.Width/zoom,candidate.Height/zoom);
                    if(smaller.Width<originalSize.Width||smaller.Height<originalSize.Height)break;
                    candidate=smaller;
                }
                if(candidate==originalSize)size=candidate;
            }
            map.Layers[0].TileSize=size;
            // Map caches its pixel bounds when layers are inserted. Reinsert
            // the same layers in order through its public API to rebuild that
            // cache after correcting the shared tile size.
            var layers=map.Layers.ToArray();
            foreach(var layer in layers)map.RemoveLayer(layer);
            foreach(var layer in layers)map.AddLayer(layer);
            return map;
        }
        catch
        {
            reference.TileSize=originalSize;
            throw;
        }
    }
}
#endif
