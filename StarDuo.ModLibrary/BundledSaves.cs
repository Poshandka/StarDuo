using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace StarDuo.ModLibrary;

/// <summary>Seed a missing farm once. This is never a sync or update operation.</summary>
public static class BundledSaves
{
    public const string Folder = "BundledSaves";
    private const long MaxFile = 128L * 1024 * 1024;

    public static int Install(string bundleRoot, string saves, string stateRoot)
    {
        var source = new DirectoryInfo(Path.Combine(bundleRoot, Folder));
        if (!source.Exists) return 0;
        int added = 0;
        try
        {
            Regular(source);
            var target = Directory.CreateDirectory(saves);
            Regular(target);
            var receipts = Directory.CreateDirectory(Path.Combine(stateRoot, "ImportedFarms"));
            Regular(receipts);
            foreach (var farm in source.EnumerateDirectories())
            {
                try
                {
                    Regular(farm);
                    string slot = farm.Name;
                    int sep = slot.LastIndexOf('_');
                    if (sep <= 0 || sep == slot.Length - 1 || slot[0] == '.' ||
                        slot.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)) ||
                        slot.Skip(sep + 1).Any(c => c < '0' || c > '9')) continue;
                    string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        slot.Normalize().ToUpperInvariant())));
                    string receipt = Path.Combine(receipts.FullName, id);
                    if (File.Exists(receipt)) continue;
                    string dest = Path.Combine(target.FullName, slot);
                    // A same-volume, non-replacing move publishes the complete pair at once.
                    if (!target.EnumerateFileSystemInfos().Any(x =>
                        string.Equals(x.Name.Normalize(), slot.Normalize(), StringComparison.OrdinalIgnoreCase)))
                    {
                        string temp = Path.Combine(target.FullName, ".import-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(temp);
                        try
                        {
                            var main = Copy(farm, slot, temp);
                            var info = Copy(farm, "SaveGameInfo", temp);
                            var player = Player(main, "SaveGame");
                            var farmer = Player(info, "Farmer");
                            if (player.Name != farmer.Name || player.Id != null && farmer.Id != null && player.Id != farmer.Id)
                                throw new InvalidDataException("Unmatched save files.");
                            const string sidecar = "spacecore-serialization.json";
                            if (File.Exists(Path.Combine(farm.FullName, sidecar))) Copy(farm, sidecar, temp);
                            Directory.Move(temp, dest);
                            added++;
                        }
                        finally
                        {
                            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
                        }
                    }
                    // Also remember conflicts. Deleting an existing farm must not bring it back.
                    using var done = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (Exception error) when (Expected(error)) { Warn(error); }
            }
        }
        catch (Exception error) when (Expected(error)) { Warn(error); }
        return added;
    }

    private static bool Expected(Exception e) => e is IOException or InvalidDataException or
        UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException;

    private static void Warn(Exception e) =>
        Console.Error.WriteLine("随包存档导入未完成，保留原有进度。 " + e.GetType().Name);

    private static void Regular(FileSystemInfo path)
    {
        if ((path.Attributes & FileAttributes.ReparsePoint) != 0 || path.LinkTarget != null)
            throw new IOException("Linked save path.");
    }

    private static string Copy(DirectoryInfo farm, string name, string staging)
    {
        var file = new FileInfo(Path.Combine(farm.FullName, name));
        Regular(file);
        if (file.Length is <= 0 or > MaxFile) throw new InvalidDataException("Invalid save size.");
        string to = Path.Combine(staging, name);
        // Do not inherit the read-only flags on app bundle resources.
        using var read = file.OpenRead();
        using var write = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        read.CopyTo(write);
        return to;
    }

    private static (string Name, string? Id) Player(string file, string root)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxFile
        });
        if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != root)
            throw new InvalidDataException("Invalid save root.");
        string? name = null, id = null;
        bool player = root == "Farmer";
        int depth = player ? 1 : 2;
        while (reader.Read())
        {
            if (root == "SaveGame" && reader.Depth == 1)
                player = reader.NodeType == XmlNodeType.Element && reader.Name == "player";
            if (reader.NodeType != XmlNodeType.Element || !player || reader.Depth != depth) continue;
            if (reader.Name == "name") name = reader.ReadString().Trim();
            else if (reader.Name == "UniqueMultiplayerID") id = reader.ReadString().Trim();
        }
        return !string.IsNullOrEmpty(name) ? (name, id) : throw new InvalidDataException("Missing farmer.");
    }
}
