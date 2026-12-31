using System.Collections;
using HarmonyLib;
using StardewValley;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private readonly List<WeakReference<xTile.Map>> originalMaps = new();

    private void LogEdge(string tag)
    {
        Log(tag);
        if (MeasureOvernight)
            Log($"edge {tag} n={newDays} heap={GC.GetTotalMemory(false) / 1048576} gen={GC.CollectionCount(GC.MaxGeneration)} " +
                $"total={GC.GetTotalAllocatedBytes(false)} t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    }

    // Retaining the old maps in this observer would invalidate the measurement.
    private void InspectMaps(bool savingNow, bool loading = false)
    {
        var field = AccessTools.Field(typeof(GameLocation), "map");
        var active = new HashSet<xTile.Map>();
        foreach (var location in Game1.locations)
            if (field.GetValue(location) is xTile.Map map) active.Add(map);
        int regular = active.Count;
        // Compare with already loaded interiors too. The Map getter may load a map.
        Utility.ForEachLocation(location =>
        {
            if (field.GetValue(location) is xTile.Map extra) active.Add(extra);
            return true;
        }, true, true);
        var display = Game1.mapDisplayDevice;
        var sheets = (IDictionary)AccessTools.Field(display.GetType(), "m_tileSheetTextures").GetValue(display)!;
        var bound = sheets.Keys.OfType<xTile.Tiles.TileSheet>().Select(sheet => sheet.Map).ToHashSet();
        int retained = 0, attached = 0;
        foreach (var reference in originalMaps)
        {
            if (!reference.TryGetTarget(out var map) || active.Contains(map)) continue;
            retained++;
            if (bound.Contains(map)) attached++;
        }
        Log($"maps save={savingNow} day={Game1.Date.TotalDays} active={active.Count} retained={retained} stillbound={attached} total={bound.Count} " +
            $"regular={regular} outside={bound.Except(active).Count()} t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        if (savingNow || loading)
            foreach (var map in active)
                if (!originalMaps.Any(entry => entry.TryGetTarget(out var prior) && ReferenceEquals(map, prior)))
                    originalMaps.Add(new(map));
    }
}
