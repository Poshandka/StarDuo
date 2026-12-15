#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Collections;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Extensions;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

internal sealed partial class MobileMoveIt
{
    private sealed record Part(object Handle, object Body, Point At, Point Grab);
    private sealed record LastMove(GameLocation Map, Part[] Objects, Point Delta);
    private Part[] parts=[];
    private Dictionary<Point,SObject>? movingSources;
    private LastMove? undo;

    // Use the plugin's selection, including its config filters, cropped area
    // and deduplication of objects that occupy several tiles.
    private bool ReadTargets(GameLocation map)
    {
        var found=new List<Part>();
        bool Read(object? token)
        {
            if (token==null || target.GetValue(token) is not { } body || body is Character ||
                !ReferenceEquals(mapOf.GetValue(token),map) || origin.GetValue(token) is not Vector2 at ||
                offset.GetValue(token) is not Vector2 grab) return false;
            found.Add(new Part(token,body,at.ToPoint(),grab.ToPoint()));
            return true;
        }
        if (MultiSelect)
        {
            if (group.GetValue(owned) is not IDictionary sets) return false;
            foreach (IEnumerable items in sets.Values)
                foreach (var item in items)
                    if (!Read(item)) return false;
        }
        else if (!Read(single.GetValue(owned))) return false;
        if (found.Count==0) return false;
        parts=found.ToArray();
        IndexSources();
        return true;
    }

    // Overlapping translations are safe for ordinary 1x1 objects only. A
    // machine or chest must not be overwritten by a later member of a row.
    private void IndexSources()
    {
        movingSources=null;
        foreach (var p in parts)
            if (p.Body is not SObject || p.Body is Furniture || p.Grab!=Point.Zero) return;
        var sources=new Dictionary<Point,SObject>(parts.Length);
        foreach (var p in parts)
            if (!sources.TryAdd(p.At,(SObject)p.Body)) return;
        movingSources=sources;
    }

    private static bool At(GameLocation map,Point tile,SObject item) =>
        map.objects.TryGetValue(tile.ToVector2(),out var found) && ReferenceEquals(found,item)
        && item.TileLocation==tile.ToVector2();

    private bool SourceMatches(GameLocation map, Part part)
    {
        if (!ReferenceEquals(target.GetValue(part.Handle),part.Body) ||
            !ReferenceEquals(mapOf.GetValue(part.Handle),map)) return false;
        var tile=part.At.ToVector2();
        switch (part.Body)
        {
            case Furniture f: return !map.objects.ContainsKey(tile) && f.TileLocation==tile && map.furniture.Contains(f);
            case SObject obj: return At(map,part.At,obj);
            case Building building: return map.buildings.Contains(building) &&
                building.tileX.Value==part.At.X && building.tileY.Value==part.At.Y;
            case ResourceClump clump: return clump.Tile==tile && map.resourceClumps.Contains(clump);
            case Crop crop: return map.terrainFeatures.TryGetValue(tile,out var soil) && soil is HoeDirt dirt &&
                ReferenceEquals(dirt.crop,crop) || map.objects.TryGetValue(tile,out var pot) &&
                pot is IndoorPot indoor && ReferenceEquals(indoor.hoeDirt.Value.crop,crop);
            case TerrainFeature feature when map.terrainFeatures.TryGetValue(tile,out var tf):
                return ReferenceEquals(tf,feature) && tf.Tile==tile;
        }
        var now=lookup.Invoke(null,[map,tile,Point.Zero]);
        return now!=null && ReferenceEquals(target.GetValue(now),part.Body) &&
            origin.GetValue(now) is Vector2 pos && pos==tile;
    }

    private bool Fits(Part p, GameLocation map, Point dest, bool allowOverlap, bool cloning)
    {
        var tile=dest.ToVector2();
        if (!map.isTileOnMap(tile)) return false;
        if (map.objects.TryGetValue(tile,out var there))
        {
            // A translated row is committed far end first. Check again with
            // the actual mod predicate once its destination is vacant.
            return !cloning && allowOverlap && movingSources!=null &&
                movingSources.TryGetValue(dest,out var leaving) && ReferenceEquals(leaving,there) &&
                !map.terrainFeatures.ContainsKey(tile) && map.isTilePassable(tile);
        }
        if (p.Body is Crop && (!map.terrainFeatures.TryGetValue(tile,out var feature) ||
            feature is not HoeDirt { crop:null })) return false;
        if (p.Body is TerrainFeature && map.terrainFeatures.ContainsKey(tile)) return false;
        if (p.Body is Building building)
        {
            if (building.daysOfConstructionLeft.Value>0 || building.daysUntilUpgrade.Value>0 ||
                !map.IsBuildableLocation() || cloning && (building.buildingType.Value is "Farmhouse" or "Cabin"
                    || building.GetIndoorsName()?.StartsWith("FarmHouse",StringComparison.Ordinal)==true)) return false;
            var top=tile-p.Grab.ToVector2();
            for (int y=0;y<building.tilesHigh.Value;y++)
            for (int x=0;x<building.tilesWide.Value;x++)
            {
                var cell=top+new Vector2(x,y);
                if (!map.isTileOnMap(cell) || map.objects.ContainsKey(cell) || !map.isBuildable(cell)) return false;
            }
            foreach (var extra in building.GetAdditionalPlacementTiles())
            foreach (var pt in extra.TileArea.GetPoints())
            {
                var cell=top+pt.ToVector2();
                if (!map.isTileOnMap(cell) || map.objects.ContainsKey(cell) || !map.isBuildable(cell,extra.OnlyNeedsToBePassable)) return false;
            }
        }
        if (p.Body is ResourceClump clump)
        {
            var bounds=clump.getBoundingBox();
            for (int y=0;y<bounds.Height/64;y++)
            for (int x=0;x<bounds.Width/64;x++)
            {
                var cell=tile+new Vector2(x,y);
                if (!map.isTileOnMap(cell) || map.objects.ContainsKey(cell)) return false;
            }
        }
        return occupied.Invoke(p.Handle,[map,tile]) is false;
    }

    // Match Selection.Draw exactly. Single targets render at the cursor,
    // even if we grabbed the far side of a multi-tile table or rock.
    private Point Destination(Part part,Point cursor) =>
        MultiSelect ? cursor+(part.At-source) : cursor;

    private bool CanPlace(GameLocation map,Point point,bool cloning)
    {
        if (point==source || parts.Length==0) return false;
        foreach (var p in parts)
            if (!Fits(p,map,Destination(p,point),true,cloning)) return false;
        return true;
    }

    // CopyTo does not clear the selection; a null return value tells us
    // nothing. Inspect the actual destination without changing the original.
    private static bool Placed(GameLocation map,Part p,Point dest,bool cloned)
    {
        bool Match(object? current) => current!=null && ReferenceEquals(current,p.Body)!=cloned;
        var tile=dest.ToVector2();
        switch (p.Body)
        {
            case Furniture f:
                int y=f.GetModifiedWallTilePosition(map,dest.X,dest.Y);
                return Match(map.GetFurnitureAt(new Vector2(dest.X,y)));
            case SObject: return map.objects.TryGetValue(tile,out var obj) && Match(obj);
            case Building: return Match(map.getBuildingAt(tile));
            case ResourceClump: return map.resourceClumps.Any(c=>c.Tile==tile && Match(c));
            case Crop: return map.terrainFeatures.TryGetValue(tile,out var soil) && soil is HoeDirt dirt && Match(dirt.crop);
            case TerrainFeature:
                return map.terrainFeatures.TryGetValue(tile,out var tf) && Match(tf) ||
                    map.largeTerrainFeatures!=null && map.largeTerrainFeatures.Any(t=>t.Tile==tile && Match(t));
            default: return false;
        }
    }

    private bool Apply(Part p,GameLocation map,Point dest,bool cloned)
    {
        if (!SourceMatches(map,p) || !Fits(p,map,dest,false,cloned)) return false;
        (cloned?duplicate:move).Invoke(p.Handle,[map,dest.ToVector2(),false]);
        return Placed(map,p,dest,cloned) && (!cloned || SourceMatches(map,p));
    }

    // Resolve fresh handles for undo. Never serialize a chest or rewind the
    // items, ownership, or processing time inside it.
    private Part? FromObject(GameLocation map,Point tile,SObject item)
    {
        if (!At(map,tile,item)) return null;
        var token=lookup.Invoke(null,[map,tile.ToVector2(),Point.Zero]);
        return token!=null && ReferenceEquals(target.GetValue(token),item)
            ? new Part(token,item,tile,Point.Zero) : null;
    }

    private bool MoveObjects(GameLocation map,Point delta)
    {
        static long Along(Point a,Point d) => (long)a.X*d.X+(long)a.Y*d.Y;
        if (parts.Length>1)
            Array.Sort(parts,(a,b)=>Along(b.At,delta).CompareTo(Along(a.At,delta)));
        int completed=0;
        try
        {
            foreach (var p in parts)
            {
                if (!Apply(p,map,p.At+delta,false)) return false;
                completed++;
            }
            return true;
        }
        finally
        {
            if (completed!=parts.Length)
                for (int i=completed-1;i>=0;i--)
                {
                    var p=parts[i];
                    var reverse=FromObject(map,p.At+delta,(SObject)p.Body);
                    if (reverse==null || !Apply(reverse,map,p.At,false))
                    { Hint("有物品状态已变化，请检查原位置");break; }
                }
        }
    }

    private void Commit()
    {
        releasePending=false;
        var map=location;
        if (!drawn || map==null || !Free || map!=Game1.currentLocation || !Enabled() ||
            owned==null || !ReferenceEquals(owned,selection.GetValue(null))) return;
        foreach (var p in parts)
            if (!SourceMatches(map,p))
            { Stop();Hint("原位置已变化，请重新选择");return; }
        if (!CanPlace(map,preview,CopyMode))
        { allowed=false;Hint("这里不能放置，请换一格");return; }
        var delta=preview-source;
        undo=null;
        if (movingSources!=null && !CopyMode)
        {
            if (!MoveObjects(map,delta)) { Stop();Hint("搬移未完成，请检查物品位置");return; }
            undo=new LastMove(map,parts,delta);
        }
        else
        {
            int done=0;
            foreach (var p in parts)
            {
                if (!Apply(p,map,Destination(p,preview),CopyMode))
                {
                    Hint($"已放置 {done}/{parts.Length} 件，剩余物品未继续处理");
                    Stop();return;
                }
                done++;
            }
        }
        if (CopyMode && Continuous)
        {
            // Retain the source for another copy, never repeat a drop.
            pressing=dragging=drawn=allowed=false;
            preview=source;
            refreshPreview=0;
        }
        else if (Continuous) Deselect(); else Stop();
        sound();
    }

    internal void Undo()
    {
        if (!CanUndo || undo is not { } last || selection.GetValue(null)!=null) return;
        try
        {
            if (!Enabled()) return;
            var map=last.Map;
            parts=new Part[last.Objects.Length];
            for (int i=0;i<parts.Length;i++)
            {
                var p=last.Objects[i];
                if (FromObject(map,p.At+last.Delta,(SObject)p.Body) is not { } current)
                { undo=null;Hint("物品已变化，无法撤销");return; }
                parts[i]=current;
            }
            IndexSources();
            foreach (var p in parts)
                if (!Fits(p,map,p.At-last.Delta,true,false))
                { Hint("原位置已被占用");return; }
            undo=null;
            if (MoveObjects(map,Point.Zero-last.Delta)) Hint("已撤销上次搬移");
            else Hint("无法撤销，请检查物品位置");
        }
        catch(Exception e) { Abort(e); }
        finally { Deselect(); }
    }
}
#endif
