using System.Diagnostics;
using System.Reflection;
using xTile;
using xTile.Tiles;

internal static class ExpansionMaps
{
    // Optional local inputs. Load one map afresh for each pass, including
    // animation state and flags. No map, image or game data is written.
    internal static void Compare(Assembly original, Assembly prepared, string[] paths)
    {
        if (prepared.GetType("TMXTile.TMXFormat")!.GetMethod("ResolveStaticGid",
            BindingFlags.NonPublic | BindingFlags.Instance) == null)
            throw new Exception("TMX preparation was not applied");
        Func<string,Map> Reader(Assembly a)
        {
            var type = a.GetType("TMXTile.TMXFormat",true)!;
            var instance = Activator.CreateInstance(type, 16, 16, 4, 4);
            return path => (Map)type.GetMethod("Load", [typeof(string)])!.Invoke(instance, [path])!;
        }
        var stock = Reader(original);
        var candidate = Reader(prepared);
        int cells = 0, tiles = 0, animations = 0, flags = 0;
        void Equal(Tile? a, Tile? b)
        {
            if (a == null && b == null) return;
            if (a == null || b == null || a.GetType()!=b.GetType() ||
                a.TileSheet.Id!=b.TileSheet.Id || a.BlendMode!=b.BlendMode || a.TileIndex!=b.TileIndex ||
                a.Properties.Count!=b.Properties.Count || a.Properties.Any(p =>
                    !b.Properties.TryGetValue(p.Key,out var other) || other.ToString()!=p.Value.ToString()))
                throw new Exception($"TMX mismatch at {cells}");
            if (a is AnimatedTile x && b is AnimatedTile y)
            {
                ++animations;
                if (x.FrameInterval!=y.FrameInterval || x.TileFrames.Length!=y.TileFrames.Length)
                    throw new Exception("animation mismatch");
                for (int i=0; i<x.TileFrames.Length; i++) Equal(x.TileFrames[i], y.TileFrames[i]);
            }
        }
        bool checkedIdentity = false;
        var pending = typeof(xTile.ObjectModel.Component).GetField(
            "__StarDuo_ZeroTransforms", BindingFlags.Instance | BindingFlags.NonPublic);
        var field = typeof(xTile.ObjectModel.Component).GetField(
            "m_propertyCollection", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (string path in paths)
        {
            var a = stock(path);
            var b = candidate(path);
            var probe = new List<Tile>(2);
            var seen = new HashSet<Tile>(ReferenceEqualityComparer.Instance);
            if (a.Layers.Count!=b.Layers.Count) throw new Exception("layer count");
            for (int n=0; n<a.Layers.Count; n++)
            {
                var l=a.Layers[n]; var r=b.Layers[n];
                if (l.Id!=r.Id || l.LayerWidth!=r.LayerWidth || l.LayerHeight!=r.LayerHeight)
                    throw new Exception("layer mismatch");
                for (int y=0; y<l.LayerHeight; y++)
                for (int x=0; x<l.LayerWidth; x++)
                {
                    ++cells;
                    var tile=r.Tiles[x,y];
                    if (!checkedIdentity && tile != null && probe.Count < 2 &&
                        pending?.GetValue(tile) is true && field!.GetValue(tile) is null)
                    {
                        probe.Add(tile);
                        if (probe.Count == 1)
                        {
                            var reads = new xTile.ObjectModel.IPropertyCollection[16];
                            Parallel.For(0, reads.Length, i => reads[i] = tile.Properties);
                            if (reads.Any(p => !ReferenceEquals(p, reads[0]) || p.Count != 2))
                                throw new Exception("inconsistent first access");
                        }
                    }
                    Equal(l.Tiles[x,y], tile);
                    if (tile==null) continue;
                    ++tiles;
                    if (tile.Properties.Any(p=>p.Key is "@Flip" or "@Rotation" && p.Value.ToString()!="0")) ++flags;
                    if (!ReferenceEquals(tile.Layer, r) || !seen.Add(tile)) throw new Exception("shared tile");
                }
            }
            if (probe.Count == 2)
            {
                var one = probe[0].Properties;
                var two = probe[1].Properties;
                one["@Flip"] = 1;
                if (ReferenceEquals(one, two) || (int)two["@Flip"] != 0 || (int)probe[0].Properties["@Flip"] != 1)
                    throw new Exception("shared TMX transform");
                one.Remove("@Rotation");
                if (probe[0].Properties.ContainsKey("@Rotation")) throw new Exception("rotation resurrected");
                one.Clear();
                if (probe[0].Properties.Count != 0 || two.Count != 2) throw new Exception("cleared bag changed");
                checkedIdentity = true;
            }
            var times = new List<double>[] {new(),new()};
            var alloc = new List<long>[] {new(),new()};
            for(int pass=0;pass<10;pass++)
            for(int which=0;which<2;which++)
            {
                int k=(pass+which)%2;
                var before=GC.GetAllocatedBytesForCurrentThread();
                var start=Stopwatch.GetTimestamp();
                var map=(k==0 ? stock : candidate)(path);
                times[k].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                alloc[k].Add(GC.GetAllocatedBytesForCurrentThread()-before);
                GC.KeepAlive(map);
            }
            Console.WriteLine($"TMX {Path.GetFileName(path)} median ms {times[0].Order().ElementAt(4):F2}/{times[1].Order().ElementAt(4):F2}, allocated bytes {alloc[0].Order().ElementAt(4)}/{alloc[1].Order().ElementAt(4)}");
        }
        Console.WriteLine($"PASS {cells} TMX cells, {tiles} independent tiles, {animations} animated, {flags} flipped/rotated.");
    }
}
