#if PRECOMPILED_PC_CORE
using StardewValley;
using xTile;
using xTile.Display;

public sealed partial class CoreSceneDelegate
{
    // UIKit registers this class before the game assembly resolver exists.
    // Only use game types inside the late, in-game callbacks.
    private object? nightMaps;
    private int nightDraws;

    private bool StandardDisplay() => !Game1.IsMultiplayer && Game1.mapDisplayDevice is XnaDisplayDevice display &&
        display.GetType().Assembly == smapiCore?.GetType().Assembly &&
        display.GetType().FullName == "StardewModdingAPI.Framework.Rendering.SDisplayDevice";

    private void RememberOvernightMaps(bool loading = false)
    {
        // A Mod can defer an asset swap until the player visits the map.
        // Check the same weak snapshot once more, then replace it.
        if (!loading && nightMaps != null && nightDraws == 0) RetireOvernightMaps();
        nightMaps = null;
        nightDraws = 0;
        try
        {
            if (!StandardDisplay()) return;
            var snapshot = new OvernightMaps<GameLocation, Map>();
            foreach (var location in Game1.locations)
                snapshot.Remember(location, location.map); // the Map getter may load an asset
            nightMaps = snapshot;
        }
        catch (Exception ex) { Console.WriteLine("Skipping overnight snapshot: " + ex.GetType().Name); }
    }

    private void RetireOvernightMaps(bool arrival = false)
    {
        // Content Patcher may finish applying the new day's changes in a
        // subsequent update. Never walk the world on the save worker.
        try
        {
            if (nightDraws > 0 && (SaveGame.IsProcessing || --nightDraws != 0)) return;
            if (nightMaps is not OvernightMaps<GameLocation, Map> snapshot || !StandardDisplay()) return;
            if (arrival && (SaveGame.IsProcessing || Game1.currentLoader != null ||
                !snapshot.Changed(static location => location.map))) return;
            var live = new HashSet<GameLocation>(Game1.locations, ReferenceEqualityComparer.Instance);
            if (Game1.currentLocation is { } current) live.Add(current);
            Utility.ForEachLocation(location => { live.Add(location); return true; }, true, true);
            var replaced = snapshot.Replaced(live, location => location.map);
            if (replaced.Count == 0)
            {
                if (arrival) snapshot.Advance(live, static location => location.map);
                return;
            }
            var shared = new HashSet<xTile.Tiles.TileSheet>(ReferenceEqualityComparer.Instance);
            foreach (var location in live)
                if (location.map is { } active)
                    foreach (var sheet in active.TileSheets) shared.Add(sheet);

            // On the pinned XnaDisplayDevice this only removes a dictionary
            // key. DrawTile lazily rebinds it if a Mod draws the old map again.
            // Never dispose a texture or invalidate a content manager.
            var display = (XnaDisplayDevice)Game1.mapDisplayDevice;
            foreach (var old in replaced)
                foreach (var sheet in old.TileSheets)
                    if (ReferenceEquals(old, sheet.Map) && !shared.Contains(sheet))
                        display.DisposeTileSheet(sheet);
            if (!OriginalLoadMemory) snapshot.Advance(live, static location => location.map);
        }
        catch (Exception ex) { Console.WriteLine("Skipping overnight bindings: " + ex.GetType().Name); }
    }
}
#endif
