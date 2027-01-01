using System.Text.Json;
using System.Xml;

// The standalone home is available before Steam assemblies have been loaded.
// Keep the checkpoint metadata reader independent of MobileCheckpoint and game types.
internal static partial class CheckpointIndex
{
    internal sealed record Actor(string Name,string Location,float X,float Y,int Facing);
    internal sealed record StoredFile(string Path,long Bytes,string Sha256);
    internal sealed record Record(int Format,ulong FarmId,int Year,string Season,int Day,int Time,int Interval,
        string Location,bool Structure,float X,float Y,int Facing,int Tool,int Health,float Energy,
        string SaveKey,Actor[] Actors,StoredFile[] Files,DateTime SavedUtc);
    internal sealed record Pointer(string Generation,string? SaveKey);
    internal sealed record Candidate(Record Record,string Folder);

    internal static bool CheckpointError(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
    private static bool IsName(string? value)=>!string.IsNullOrEmpty(value)&&value is not ("." or "..")&&Path.GetFileName(value)==value;
    internal static Pointer? ReadPointer(string root)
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
    internal static Candidate? ReadCandidate(string folder)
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
    internal static Candidate? Latest(string root,Pointer? pointer)
        =>pointer==null?null:ReadCandidate(Path.Combine(root,"Complete",pointer.Generation));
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

    internal static bool Regular(FileSystemInfo entry) =>
        entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

    internal static string? ReadFarmName(Candidate candidate)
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
#endif
}
