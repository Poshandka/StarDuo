#if !MACOS_PC_CORE
using System.Xml;

internal sealed partial class MobileCheckpoint
{
    internal sealed record HistoryItem(string Id, string Slot, string Farm, bool Latest, long SavedAt,
        string Location, int Year, string Season, int Day, int Time);

    // Called on a worker only while the save center is open. Never scan old farms
    // or hash save files to decide whether to show Continue on the home screen.
    internal static List<HistoryItem> History(string documents)
    {
        var items = new List<HistoryItem>();
        string root = Path.Combine(documents, "Checkpoints");
        string complete = Path.Combine(root, "Complete");
        if (!Regular(new DirectoryInfo(root)) || !Regular(new DirectoryInfo(complete))) return items;
        var pointer = ReadPointer(root);
        var farms = new Dictionary<string, (string Name, int Count)>(StringComparer.Ordinal);
        foreach (string folder in Directory.GetDirectories(complete).OrderDescending(StringComparer.Ordinal))
        {
            string generation = Path.GetFileName(folder);
            if (pointer != null && string.CompareOrdinal(generation, pointer.Generation) > 0) continue;
            try
            {
                if (!ManagedFolder(folder) || ReadCandidate(folder) is not { } candidate) continue;
                var row = candidate.Record;
                var farm = farms.GetValueOrDefault(row.SaveKey);
                if (farm.Count == HistoryLimit || !ValidForHistory(candidate)) continue;
                string name = farm.Name ?? FarmLabel(candidate);
                farms[row.SaveKey] = (name, farm.Count + 1);
                long seconds = row.SavedUtc.Kind == DateTimeKind.Utc ? new DateTimeOffset(row.SavedUtc).ToUnixTimeSeconds() : 0;
                items.Add(new(HistoryId(folder), row.SaveKey, name, generation == pointer?.Generation, seconds,
                    row.Location, row.Year, row.Season ?? "", row.Day, row.Time));
            }
            catch (Exception e) when (CheckpointError(e) || e is ArgumentException) { /* Skip this entry only. */ }
        }
        return items;
    }

    private static string FarmLabel(Candidate candidate)
    {
        if (ReadFarmName(candidate) is { } name) return name;
        string key = candidate.Record.SaveKey;
        int split = key.LastIndexOf('_');
        return split > 0 ? key[..split] : key;
    }

    private static string? ReadFarmName(Candidate candidate)
    {
        try
        {
            var generation = new DirectoryInfo(candidate.Folder);
            var saves = new DirectoryInfo(Path.Combine(candidate.Folder, "Saves"));
            var slot = new DirectoryInfo(Path.Combine(saves.FullName, candidate.Record.SaveKey));
            var info = new FileInfo(Path.Combine(slot.FullName, "SaveGameInfo"));
            if (generation.Parent is not { Parent: { } root } complete ||
                !Regular(root) || !Regular(complete) || !Regular(generation) ||
                !Regular(saves) || !Regular(slot) || !Regular(info)) return null;
            using var stream = info.OpenRead();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            });
            if (reader.ReadToFollowing("farmName") && reader.ReadElementContentAsString().Trim() is { Length: > 0 and <= 80 } name)
                return name;
        }
        catch (Exception e) when (CheckpointError(e) || e is XmlException or InvalidOperationException or ArgumentException) { }
        return null;
    }

    private static bool ValidForHistory(Candidate candidate) =>
        candidate.Record.SaveKey.EndsWith("_" + candidate.Record.FarmId, StringComparison.Ordinal) &&
        MatchesInventory(candidate) && Verify(candidate);

    // Bind a row to both its generation and manifest. A stale selection must
    // never silently switch to a different farm or the next available backup.
    private static string HistoryId(string folder) => Path.GetFileName(folder) + ":" + Hash(Path.Combine(folder, "resume.json"));

    internal static Candidate? SelectedCheckpoint(string root, string? id)
    {
        if (id?.Split(':') is not [string generation, _] || !TryGeneration(generation, out _) ||
            !Regular(new DirectoryInfo(root)) || !Regular(new DirectoryInfo(Path.Combine(root, "Complete")))) return null;
        string folder = Path.Combine(root, "Complete", generation);
        return ManagedFolder(folder) && ReadCandidate(folder) is { } candidate && HistoryId(folder) == id &&
            ValidForHistory(candidate) ? candidate : null;
    }
}
#endif
