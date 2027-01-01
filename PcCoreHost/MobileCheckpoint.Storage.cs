using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

// The launcher's recovery list and retention use the same checkpoint format and ordering.
internal sealed partial class MobileCheckpoint
{
    internal sealed record Actor(string Name,string Location,float X,float Y,int Facing);
    internal sealed record StoredFile(string Path,long Bytes,string Sha256);
    internal sealed record Record(int Format,ulong FarmId,int Year,string Season,int Day,int Time,int Interval,
        string Location,bool Structure,float X,float Y,int Facing,int Tool,int Health,float Energy,
        string SaveKey,Actor[] Actors,StoredFile[] Files,DateTime SavedUtc);
    private sealed record Pointer(string Generation,string? SaveKey);
    internal sealed record Candidate(Record Record,string Folder);

    private const string GenerationFormat = "yyyyMMddTHHmmssfff";

    internal static string NewGeneration(string root, DateTime utc)
    {
#if !MACOS_PC_CORE
        // Recovery orders folders by name. Keep a clock adjustment or a second save
        // in the same millisecond from hiding history. SavedUtc remains the real time.
        if (ReadPointer(root) is { } pointer && TryGeneration(pointer.Generation, out var last) &&
            last < DateTime.MaxValue.AddMilliseconds(-1) && utc < last.AddMilliseconds(1))
            utc = last.AddMilliseconds(1);
#endif
        return utc.ToString(GenerationFormat, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
    }

    internal static StoredFile[] Inventory(string pending) =>
        Directory.EnumerateFiles(pending, "*", SearchOption.AllDirectories)
            .Select(file => new StoredFile(Path.GetRelativePath(pending, file), new FileInfo(file).Length, Hash(file)))
            .ToArray();

    internal static void Publish(string root, string generation, Record record)
    {
        string pending = Path.Combine(root, "Pending", generation);
        string complete = Path.Combine(root, "Complete");
        string saved = Path.Combine(complete, generation);
        AtomicJson(Path.Combine(pending, "resume.json"), record);
#if !MACOS_PC_CORE
        // Read back from disk while the previous latest pointer and history are intact.
        var written = ReadCandidate(pending);
        if (written == null || written.Record.FarmId != record.FarmId || written.Record.SaveKey != record.SaveKey ||
            !written.Record.Files.SequenceEqual(record.Files) || !MatchesInventory(written) || !Verify(written))
            throw new InvalidDataException("The new checkpoint failed verification.");
#endif
        Directory.CreateDirectory(complete);
        Directory.Move(pending, saved);
        try
        {
            AtomicJson(Path.Combine(root, "latest.json"), new Dictionary<string, string> {
                ["generation"] = generation, ["saveKey"] = record.SaveKey
            });
        }
        catch
        {
            // Don't let an unpublished generation take a recovery slot at the next save.
            Directory.Move(saved, pending);
            throw;
        }
#if !MACOS_PC_CORE
        // A cleanup failure must never turn a committed save into a failed save.
        try { TrimHistory(root, generation, record); }
        catch (Exception error) when (CheckpointError(error) || error is ArgumentException)
        {
            Console.WriteLine($"[StarDuo checkpoint] deferred cleanup: {error.GetType().Name}");
        }
#endif
    }

#if !MACOS_PC_CORE
    private const int HistoryLimit = 3;

    private static void TrimHistory(string root, string generation, Record record)
    {
        var pointer = ReadPointer(root);
        if (pointer?.Generation != generation || pointer.SaveKey != record.SaveKey ||
            !record.SaveKey.EndsWith("_" + record.FarmId, StringComparison.Ordinal) ||
            !Regular(new DirectoryInfo(root)) || !Regular(new DirectoryInfo(Path.Combine(root, "Complete"))))
            return;

        int kept = 1; // The verified checkpoint just published.
        foreach (var older in Earlier(root, pointer, null, ManagedFolder))
        {
            if (older.Record.FarmId != record.FarmId || !MatchesInventory(older) || !Verify(older)) continue;
            if (kept < HistoryLimit) { kept++; continue; }
            Directory.Delete(older.Folder, recursive: true);
        }
    }

    private static bool Regular(FileSystemInfo entry) =>
        entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

    private static bool TryGeneration(string name, out DateTime stamp)
    {
        stamp = default;
        return name.Length == 27 && name[18] == '-' && name[19..].All(Uri.IsHexDigit) &&
            DateTime.TryParseExact(name[..18], GenerationFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp);
    }

    private static bool ManagedFolder(string folder) =>
        TryGeneration(Path.GetFileName(folder), out _) && Regular(new DirectoryInfo(folder)) &&
        Regular(new FileInfo(Path.Combine(folder, "resume.json")));

    // Never recursively remove a linked tree, a hand-made backup or unlisted files.
    private static bool MatchesInventory(Candidate candidate)
    {
        var files = new HashSet<string>(StringComparer.Ordinal) { "resume.json" };
        foreach (var file in candidate.Record.Files)
            if (file == null || string.IsNullOrEmpty(file.Path) || !files.Add(file.Path)) return false;
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(candidate.Folder));
        while (folders.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (!Regular(entry)) return false;
                if (entry is DirectoryInfo child) folders.Push(child);
                else if (!files.Remove(Path.GetRelativePath(candidate.Folder, entry.FullName))) return false;
            }
        }
        return files.Count == 0;
    }
#endif

    private static bool CheckpointError(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
    private static bool IsName(string? value)=>!string.IsNullOrEmpty(value)&&value is not ("." or "..")&&Path.GetFileName(value)==value;
    private static Pointer? ReadPointer(string root)
    {
        try
        {
            var data=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(root,"latest.json")));
            if(data==null||!data.TryGetValue("generation",out var id)||!IsName(id)||id.Length>80||id.Contains(".."))return null;
            data.TryGetValue("saveKey",out var key);
            return new(id,IsName(key)?key:null);
        }
        catch(Exception error)when(CheckpointError(error)){return null;}
    }
    private static Candidate? ReadCandidate(string folder)
    {
        try
        {
            var record=JsonSerializer.Deserialize<Record>(File.ReadAllText(Path.Combine(folder,"resume.json")));
            if(record==null||record.Format!=1||record.Health<=0||!float.IsFinite(record.X)||!float.IsFinite(record.Y)||!float.IsFinite(record.Energy)||
                record.Time<600||record.Time>2600||!IsName(record.SaveKey)||string.IsNullOrEmpty(record.Location)||
                record.Actors==null||record.Files==null||record.Files.Length>20000)return null;
            string save=Path.Combine("Saves",record.SaveKey,record.SaveKey);
            if(!record.Files.Any(file=>file?.Path==save)||!record.Files.Any(file=>file?.Path=="location.xml")||
                !File.Exists(Path.Combine(folder,save))||!File.Exists(Path.Combine(folder,"location.xml")))return null;
            return new(record,folder);
        }
        catch(Exception error)when(CheckpointError(error)){return null;}
    }
    private static Candidate? Latest(string root,Pointer? pointer)
        =>pointer==null?null:ReadCandidate(Path.Combine(root,"Complete",pointer.Generation));
    private static IEnumerable<Candidate> Earlier(string root,Pointer? pointer,Candidate? latest,Func<string,bool>? include=null)
    {
        string[] folders;
        try { folders=Directory.GetDirectories(Path.Combine(root,"Complete")); }
        catch(Exception error)when(CheckpointError(error)){yield break;}
        string? key=latest?.Record.SaveKey??pointer?.SaveKey;
        var older=folders.OrderByDescending(folder=>folder,StringComparer.Ordinal)
            .Where(folder=>pointer==null||string.CompareOrdinal(Path.GetFileName(folder),pointer.Generation)<0)
            .Where(folder=>include==null||include(folder))
            .Select(ReadCandidate).OfType<Candidate>();
        if(key==null)
        {
            // A damaged old pointer need not identify the farm. Only offer
            // recovery here when the surviving history is unambiguous.
            var candidates=older.ToArray();
            if(candidates.Select(value=>value.Record.SaveKey).Distinct(StringComparer.Ordinal).Take(2).Count()==1)
                foreach(var candidate in candidates)yield return candidate;
            yield break;
        }
        foreach(var candidate in older)
            if(candidate.Record.SaveKey==key)yield return candidate;
    }
#if !MACOS_PC_CORE
    internal static (DateTime? LatestUtc, string? Location, string? Farm) LaunchOptions(
        string documents, bool includeFarm = false)
    {
        var root=Path.Combine(documents,"Checkpoints");
        var pointer=ReadPointer(root);
        var latest=Latest(root,pointer);
        // Keep startup light. The card only needs the current generation's small
        // SaveGameInfo, never a history scan or validation of the save payload.
        string? farm = includeFarm && latest != null ? ReadFarmName(latest) : null;
        // Only a missing candidate is null. A legacy record without a timestamp
        // still offers resume, with no date shown by the launcher.
        return (latest?.Record.SavedUtc, latest?.Record.Location, farm);
    }
#endif
    private static bool Verify(Candidate candidate)
    {
        try
        {
            foreach(var file in candidate.Record.Files)
            {
                if(file is null||string.IsNullOrEmpty(file.Path))return false;
                string path=Path.GetFullPath(Path.Combine(candidate.Folder,file.Path));
                if(!path.StartsWith(candidate.Folder+Path.DirectorySeparatorChar,StringComparison.Ordinal)||
                    new FileInfo(path).Length!=file.Bytes||Hash(path)!=file.Sha256)return false;
            }
            return true;
        }
        catch(Exception error)when(CheckpointError(error)||error is ArgumentException){return false;}
    }

    private static string Hash(string path)
    {using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
    private static void AtomicJson<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);string temp=path+".pending";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(stream,value,new JsonSerializerOptions{WriteIndented=true});stream.Flush(true);}
        File.Move(temp,path,true);
    }
}
