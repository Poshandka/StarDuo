#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

// One question belongs to one loaded save. No game objects are accessed on the backup worker.
internal sealed class MapRepair(MapBounds offered, bool zh)
{
    private readonly Farmer player = Game1.player;
    private readonly GameLocation location = Game1.currentLocation;
    private readonly ulong farmId = Game1.uniqueIDForThisGame;
    private readonly int day = Game1.Date.TotalDays;
    private DialogueBox? question;
    private Task<bool>? backup;
    private bool accepted;
    private HUDMessage? progress;

    internal void Ask(string text)
    {
        location.createQuestionDialogue(text,
            [new Response("StarDuoMapRepair", zh ? "备份并一键修复" : "Back up and repair"),
             new Response("No", zh ? "暂不修复" : "Leave unchanged")], Answer);
        question = Game1.activeClickableMenu as DialogueBox;
    }

    private void Answer(Farmer who, string choice)
    {
        accepted = choice == "StarDuoMapRepair" && who == player &&
            question != null && question == Game1.activeClickableMenu;
    }

    internal void Cancel()
    {
        if (location.afterQuestion == Answer) location.afterQuestion = null;
        if (progress != null) progress.timeLeft = 0;
        question = null;
        accepted = false;
    }

    // The original dialogue owns its closing animation. Don't replace another menu,
    // repair during a warp, or apply a completed backup to a new day or another save.
    internal bool Update()
    {
        if (Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer ||
            Game1.player != player || Game1.currentLocation != location ||
            Game1.uniqueIDForThisGame != farmId || Game1.Date.TotalDays != day) return false;
        if (question != null && Game1.activeClickableMenu == question) return true;
        if (!accepted) return false;
        // A menu can temporarily cover a background backup. Keep the request until
        // it closes, then recheck both the saved world above and the live targets below.
        if (Game1.activeClickableMenu != null || Game1.dialogueUp) return true;

        if (backup == null)
        {
            try
            {
                var files = MapRepairBackup.Capture();
                backup = Task.Run(() => Copy(files));
                progress = new MapCompatibility.Warning(zh ? "正在备份存档…" : "Backing up save…") { noIcon = true };
                Game1.addHUDMessage(progress);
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

        // Recheck after the dialogue and asynchronous copy. Mod callbacks and NPC schedules
        // can change the world. Only move objects present in both scans on the same map.
        int moved = Apply(offered, MapCompatibility.Inspect());
        var remaining = MapCompatibility.Inspect();
        Console.WriteLine($"[StarDuo map] moved={moved}, remaining={remaining.Total}, skipped={remaining.Skipped}");
        string report = zh ? "已备份到 MapRepairBackups。" : "Backup saved in MapRepairBackups.";
        report += zh ? $"\n已修复 {moved} 处越界。" : $"\nRepaired {moved}.";
        if (remaining.Total != 0)
            report += zh ? $"还有 {remaining.Total} 处，请检查地图或空地。" :
                $" Still out of bounds: {remaining.Total}. Check the map.";
        if (remaining.Skipped != 0)
            report += zh ? "\n有对象无法检查。" : "\nSome objects could not be checked.";
        if (moved > 0)
            report += zh ? "\n确认位置后正常保存即可。" : "\nCheck the new positions, then save normally.";
        Game1.addHUDMessage(new MapCompatibility.Warning(report) { noIcon = true });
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
            if (!offered.Actors.Any(old => old.Location == item.Location && old.Actor == item.Actor) ||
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
