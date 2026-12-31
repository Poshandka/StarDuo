#if PRECOMPILED_PC_CORE
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using StardewValley;

// Capture on the game thread. Only paths and scalar IDs cross into the backup worker.
internal sealed record MapRepairBackup(string Saves, string Slot, ulong FarmId, string? Documents = null, string? Checkpoint = null)
{
    // SaveRootOverride is cleared before the player can choose repair. Remember the exact
    // generation that was restored, including when the player chose an earlier checkpoint.
    private static (WeakReference<Farmer> Player, int Day, string Folder)? resumed;

    internal static void NoteCheckpoint(Farmer player, string folder) =>
        resumed = (new(player), Game1.Date.TotalDays, folder);

    internal static MapRepairBackup Capture()
    {
        if (Game1.IsMultiplayer || SaveGame.IsProcessing || Game1.currentLoader != null)
            throw new InvalidOperationException("The save is not ready for backup.");
        string saves = StardewValley.Program.GetSavesFolder();
        string slot = SaveGame.FilterFileName(Game1.GetSaveGameName(false)) + "_" + Game1.uniqueIDForThisGame;
        string? checkpoint = resumed is { } last && last.Player.TryGetTarget(out var player) &&
            ReferenceEquals(Game1.player, player) && last.Day == Game1.Date.TotalDays ? last.Folder : null;
#if MACOS_PC_CORE
        string? documents = null;
#else
        string? documents = Environment.GetEnvironmentVariable("DM_ROOT");
#endif
        return new(saves, slot, Game1.uniqueIDForThisGame, documents, checkpoint);
    }

    internal string Create()
    {
        if (string.IsNullOrEmpty(Slot) || Slot.IndexOfAny(['/', '\\', ':']) >= 0 ||
            !Slot.EndsWith("_" + FarmId, StringComparison.Ordinal) || !Path.IsPathFullyQualified(Saves))
            throw new InvalidDataException("Invalid save slot.");

        var saves = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Saves));
        var home = Documents == null ? saves.Parent! : new DirectoryInfo(Documents);
        // SharedSaveFolder exposes the ordinary Documents/Saves directory via a relative
        // link from the game's legacy path. Never follow a different save-root link.
        if (Documents != null && saves.LinkTarget is { } link)
        {
            string target = Path.GetFullPath(link, saves.Parent!.FullName);
            if (target != Path.Combine(home.FullName, "Saves")) throw new IOException("Unexpected save mapping.");
            saves = new DirectoryInfo(target);
        }
        RequireRegular(saves);
        RequireRegular(home);
        var root = Directory.CreateDirectory(Path.Combine(home.FullName, "MapRepairBackups"));
        RequireRegular(root);
        string generation = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..8];
        string pending = Path.Combine(root.FullName, ".pending-" + generation);
        string published = Path.Combine(root.FullName, generation);
        if (Directory.Exists(pending) || new DirectoryInfo(pending).LinkTarget != null) throw new IOException("Backup already exists.");
        Directory.CreateDirectory(pending);
        try
        {
            var slot = new DirectoryInfo(Path.Combine(saves.FullName, Slot));
            if (slot.LinkTarget != null) throw new IOException("Linked slot.");
            // A same-day checkpoint can exist without a previous overnight save.
            if (Checkpoint == null || slot.Exists || File.Exists(slot.FullName))
            {
                string destination = Path.Combine(pending, "Saves", Slot);
                CopyVerified(slot, destination);
                VerifyPair(destination);
            }
            if (Checkpoint != null)
            {
                var checkpoint = new DirectoryInfo(Checkpoint);
                if (checkpoint.Parent?.Name != "Complete" || checkpoint.Parent.Parent?.Name != "Checkpoints")
                    throw new InvalidDataException("Unexpected checkpoint folder.");
                RequireRegular(checkpoint.Parent.Parent);
                RequireRegular(checkpoint.Parent);
                string destination = Path.Combine(pending, "Checkpoint");
                var files = CopyVerified(checkpoint, destination);
                VerifyPair(Path.Combine(destination, "Saves", Slot));
                VerifyCheckpoint(destination, files);
            }
            Directory.Move(pending, published);
            return published;
        }
        catch
        {
            try { Directory.Delete(pending, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void RequireRegular(FileSystemInfo entry)
    {
        entry.Refresh();
        if (!entry.Exists || entry.LinkTarget != null || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Missing or linked backup path.");
    }

    private static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    // Include every file (also _old and mod sidecars) and every empty directory.
    // A second pass checks the complete inventory and both copies of every file.
    private static Dictionary<string, string?> CopyVerified(DirectoryInfo source, string destination)
    {
        var entries = new Dictionary<string, string?>(StringComparer.Ordinal);
        int verified = 0;
        void Walk(DirectoryInfo directory, string relative, bool copy)
        {
            RequireRegular(directory);
            if (copy) Directory.CreateDirectory(Path.Combine(destination, relative));
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                RequireRegular(entry);
                if (!copy) verified++;
                string name = Path.Combine(relative, entry.Name);
                string target = Path.Combine(destination, name);
                if (entry is DirectoryInfo nested)
                {
                    if (copy) entries.Add(name, null);
                    else if (!entries.TryGetValue(name, out var before) || before != null || !Directory.Exists(target))
                        throw new IOException("Save directories changed.");
                    Walk(nested, name, copy);
                }
                else if (copy)
                {
                    entries.Add(name, Hash(entry.FullName));
                    File.Copy(entry.FullName, target, overwrite: false);
                }
                else if (!entries.TryGetValue(name, out var before) || before != Hash(entry.FullName) || before != Hash(target))
                    throw new IOException("Save files changed.");
            }
        }
        Walk(source, "", true);
        Walk(source, "", false);
        if (entries.Count != verified)
            throw new IOException("Save inventory changed.");
        return entries;
    }

    private void VerifyPair(string folder)
    {
        var player = ReadPlayer(Path.Combine(folder, Slot), true);
        if (player != ReadPlayer(Path.Combine(folder, "SaveGameInfo"), false))
            throw new InvalidDataException("The two save files do not match.");
    }

    private (string Name, string? Id) ReadPlayer(string path, bool main)
    {
        using var input = File.OpenRead(path);
        bool compressed = input.ReadByte() == 0x78;
        input.Position = 0;
        using Stream data = compressed ? new ZLibStream(input, CompressionMode.Decompress) : input;
        using var xml = XmlReader.Create(data, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != (main ? "SaveGame" : "Farmer"))
            throw new InvalidDataException("Unexpected save XML.");
        string? name = null, id = null;
        ulong? farm = null;
        bool player = !main;
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element) continue;
            if (main && xml.Depth == 1)
            {
                player = xml.LocalName == "player";
                if (xml.LocalName == "uniqueIDForThisGame" && ulong.TryParse(xml.ReadString(), out ulong value))
                    farm = value;
            }
            if (!player || xml.Depth != (main ? 2 : 1)) continue;
            if (xml.LocalName == "name") name = xml.ReadString();
            if (xml.LocalName == "UniqueMultiplayerID") id = xml.ReadString();
        }
        if (string.IsNullOrEmpty(name) || main && farm != FarmId) throw new InvalidDataException("Unexpected farm.");
        return (name, id);
    }

    private void VerifyCheckpoint(string folder, Dictionary<string, string?> files)
    {
        using var stream = File.OpenRead(Path.Combine(folder, "resume.json"));
        using var json = JsonDocument.Parse(stream);
        var record = json.RootElement;
        if (record.GetProperty("Format").GetInt32() != 1 ||
            record.GetProperty("FarmId").GetUInt64() != FarmId || record.GetProperty("SaveKey").GetString() != Slot ||
            !files.ContainsKey("location.xml") || !files.ContainsKey("map.tbin"))
            throw new InvalidDataException("Wrong or incomplete checkpoint.");
        var verified = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in record.GetProperty("Files").EnumerateArray())
        {
            string? path = file.GetProperty("Path").GetString();
            if (path == null || !verified.Add(path) || !files.TryGetValue(path, out var hash) || hash == null ||
                new FileInfo(Path.Combine(folder, path)).Length != file.GetProperty("Bytes").GetInt64() ||
                !hash.Equals(file.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Checkpoint verification failed.");
        }
        if (!verified.IsSupersetOf(["location.xml", "map.tbin", Path.Combine("Saves", Slot, Slot),
            Path.Combine("Saves", Slot, "SaveGameInfo")])) throw new InvalidDataException("Incomplete checkpoint manifest.");
    }
}
#endif
