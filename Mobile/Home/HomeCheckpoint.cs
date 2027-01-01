using System.Globalization;

// This type runs before the game can be loaded. Only inspect the published
// generation. The game still verifies its complete inventory on restore.
internal sealed record HomeCheckpoint(string Generation, string Farm, DateTime SavedUtc, string Artwork, string Location)
{
    internal bool IsCurrent(string documents) =>
        CheckpointIndex.ReadPointer(Path.Combine(documents, "Checkpoints"))?.Generation == Generation;

    internal static HomeCheckpoint? Read(string documents)
    {
        string root = Path.Combine(documents, "Checkpoints");
        if (CheckpointIndex.ReadPointer(root) is not { } pointer ||
            CheckpointIndex.Latest(root, pointer) is not { } latest) return null;
        string location = latest.Record.Location;
        string artwork = location switch
        {
            "Farm" or "FarmHouse" or "Greenhouse" or "IslandFarmHouse" => "CheckpointFarm",
            "Mine" or "FarmCave" or "SkullCave" => "CheckpointMine",
            "Town" or "Saloon" or "SeedShop" or "CommunityCenter" => "CheckpointTown",
            _ => location.StartsWith("UndergroundMine", StringComparison.Ordinal) ? "CheckpointMine" : "CheckpointValley"
        };
        return new(pointer.Generation, CheckpointIndex.ReadFarmName(latest) ?? "上次进度",
            latest.Record.SavedUtc, artwork, location);
    }

    internal string SavedTime(DateTime localNow)
    {
        // Old checkpoints may lack a wall-clock timestamp. Never substitute
        // the in-game clock or the file's modification time.
        if (SavedUtc.Kind != DateTimeKind.Utc || SavedUtc <= DateTime.UnixEpoch) return "";
        var local = SavedUtc.ToLocalTime();
        string day = (localNow.Date - local.Date).Days switch
        {
            0 => "今天",
            1 => "昨天",
            _ => local.ToString("yyyy/M/d", CultureInfo.InvariantCulture)
        };
        return day + " " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }
}
