#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;

// Capture the backup inputs on the game thread. Never move a live object
// until the worker has verified and published the complete backup.
internal sealed class MapRepair(MapBounds offered, bool zh, Func<MapRepairBackup> capture)
{
    private readonly Farmer player = Game1.player;
    private readonly ulong farmId = Game1.uniqueIDForThisGame;
    private readonly int day = Game1.Date.TotalDays;
    private Task<bool>? backup;

    internal bool Update()
    {
        if (Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer ||
            Game1.player != player || Game1.uniqueIDForThisGame != farmId ||
            Game1.Date.TotalDays != day) return false;

        if (backup == null)
        {
            try
            {
                var files = capture();
                backup = Task.Run(() => Copy(files));
                return true;
            }
            catch (Exception error)
            {
                LogFailure(error);
                return BackupFailed();
            }
        }
        if (!backup.IsCompleted) return true;
        if (!backup.IsCompletedSuccessfully || !backup.Result) return BackupFailed();

        // Recheck after the asynchronous copy. Mod callbacks and NPC schedules
        // can change the world. Only move objects present in both scans on the same map.
        int moved = Apply(offered, MapCompatibility.Inspect(offered));
        var remaining = MapCompatibility.Inspect(offered);
        Console.WriteLine($"[StarDuo map] moved={moved}, remaining={remaining.Total}, skipped={remaining.Skipped}");
        if (remaining.Total > 0)
            Game1.addHUDMessage(new MapCompatibility.Warning(MapCompatibility.Format(remaining, zh)) { noIcon = true });
        else if (remaining.Skipped > 0)
            Game1.addHUDMessage(new MapCompatibility.Warning(zh ? "有对象无法检查。" : "Some objects could not be checked.") { noIcon = true });
        return false;
    }

    private bool BackupFailed()
    {
        Game1.addHUDMessage(new MapCompatibility.Warning(zh
            ? "备份失败，未移动任何对象。\n请检查存档完整性和剩余空间后重新读档。"
            : "Backup failed. Nothing moved.\nCheck your save and free space, then reload.") { noIcon = true });
        return false;
    }

    private static bool Copy(MapRepairBackup files)
    {
        try { files.Create(); return true; }
        catch (Exception error) { LogFailure(error); return false; }
    }

    private static void LogFailure(Exception error) =>
        Console.WriteLine("[StarDuo map] backup failed: " + error.GetType().Name);

    internal static int Apply(MapBounds offered, MapBounds current)
    {
        int moved = 0;
        // Refresh occupancy as each move succeeds. Give the house priority over other
        // buildings and reserve all their new footprints before placing characters.
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var item in current.Structures.OrderByDescending(x => x.House))
        {
            if (!offered.Structures.Any(old => old.Location == item.Location && old.Building == item.Building &&
                old.House == item.House) || !seen.Add(item.Building)) continue;
            try
            {
                if (MapBuildingRepair.TryMove(item.Location, item.Building, item.House)) moved++;
            }
            catch (Exception error) { Console.WriteLine("[StarDuo map] skipped building: " + error.GetType().Name); }
        }
        foreach (var item in current.Actors)
        {
            // A building callback can move an NPC after the second scan.
            if (!offered.Actors.Any(old => old.Location == item.Location && old.Actor == item.Actor) ||
                offered.ChangedPosition(item.Location, item.Actor) ||
                !seen.Add(item.Actor)) continue;
            try
            {
                if (MapCharacterRepair.TryMove(item.Location, item.Actor)) moved++;
            }
            catch (Exception error) { Console.WriteLine("[StarDuo map] skipped character: " + error.GetType().Name); }
        }
        return moved;
    }

    // Expand from the closest column, opening each row only once. Every edge goes
    // outwards, so the queue yields exact squared distance order without sorting a map.
    internal static Point? Nearest(int width, int height, int x, int y, Func<Point, bool> available)
    {
        if (width <= 0 || height <= 0) return null;
        int cx = Math.Clamp(x, 0, width - 1), cy = Math.Clamp(y, 0, height - 1);
        var queue = new PriorityQueue<Point, (decimal Distance, int Row, int Column)>();
        void Add(int column, int row)
        {
            if ((uint)column >= width || (uint)row >= height) return;
            decimal dx = (long)column - x;
            decimal dy = (long)row - y;
            queue.Enqueue(new(column, row), (dx * dx + dy * dy, row, column));
        }

        Add(cx, cy);
        while (queue.TryDequeue(out var p, out _))
        {
            if (available(p)) return p;
            if (p.X == cx)
            {
                if (p.Y <= cy) Add(cx, p.Y - 1);
                if (p.Y >= cy) Add(cx, p.Y + 1);
            }
            if (p.X <= cx) Add(p.X - 1, p.Y);
            if (p.X >= cx) Add(p.X + 1, p.Y);
        }
        return null;
    }
}
#endif
