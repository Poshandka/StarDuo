using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModLibrary
{
    private const string FishSheet = "assets/.VFStatue.png";
    private static bool IsVisibleFish(ModPackage package) =>
        package is { UniqueID: "shekurika.WaterFish", Version: "0.4.2", EntryDll: "showFishInWater.dll", ContentPackFor: null };

    // Only accept the original PNG for the matching map. Never copy donor code
    // or replace an existing file, including a local recolor.
    private static bool CanAddFishSheet(string original, string donor)
    {
        const string map = "31F8BD93DFEEEAB1E33D2282C39A05A12C34D94B92295F34E89CDE750B0A6D0F";
        const string image = "7C0DC04620FB353FC24DD1B834D176519BE4A7D608D2D33BFE7A8DFCA2778F91";
        static bool Matches(string root, string relative, int length, string hash)
        {
            var file = new FileInfo(Path.Combine(root, relative));
            return file.Exists && file.LinkTarget == null && file.Length == length &&
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.FullName))) == hash;
        }
        return OrdinaryDirectory(Path.Combine(original, "assets")) && !LocalFile(original, FishSheet)
            && Matches(original, "assets/statue.tmx", 1730, map) && Matches(donor, "assets/statue.tmx", 1730, map)
            && Matches(donor, FishSheet, 681, image);
    }

    // Manual import only. Build a new package from the *installed* tree so an
    // equal/older archive cannot downgrade the DLL, content edits or settings.
    private (string Folder, string Summary)? StageSupplement(ModPackage current, ModPackage source, string donor, string staging)
    {
        const string rsv = "Rafseazz.RSVCP";
        if (current.UniqueID != source.UniqueID || current.ContentPackFor != source.ContentPackFor ||
            current.EntryDll != source.EntryDll) return null;
        // Expansion components own separate i18n folders. Never borrow a sibling's locale.
        bool supported = current.UniqueID switch
        {
            rsv or "FlashShifter.StardewValleyExpandedCP" or "PeacefulEnd.AlternativeTextures" or "Rafseazz.RidgesideVillage" => true,
            "FlashShifter.SVECode" => current.EntryDll == "StardewValleyExpanded.dll",
            "Rafseazz.RSVCC" => current.ContentPackFor == "PeacefulEnd.CustomCompanions",
            _ => false
        };
        bool fish = IsVisibleFish(current) && IsVisibleFish(source);
        if (!supported && !fish) return null;
        bool same = current.Version == source.Version;
        bool music = current.UniqueID == rsv && current.ContentPackFor == "Pathoschild.ContentPatcher"
            && current.Version is "2.5.17" or "2.5.18" && (same || source.Version == "2.5.17");
        if (!same && !music) return null;

        string original = PackagePath(current.Key);
        if (new DirectoryInfo(original).LinkTarget != null) throw new InvalidDataException("不能补装到链接目录。");
        List<string> extra = new();
        if (music)
        {
            var names = RidgesideMusicNames(donor).ToHashSet(StringComparer.Ordinal);
            foreach (string name in RidgesideMusicNames(original))
            {
                string relative = Path.Combine("Assets", "Music", name);
                if (names.Contains(name) && !LocalFile(original, "Assets/Music/" + name)
                    && IsVorbisCandidate(Path.Combine(donor, relative))) extra.Add(relative);
            }
        }
        int tracks = extra.Count;
        // Only pair a new translation with the same author's exact base strings.
        // Existing translations (including regional variants) always win.
        if (fish && CanAddFishSheet(original, donor)) extra.Add(FishSheet);
        if (supported && same && CanAddChinese(original, donor)) extra.Add(Path.Combine("i18n", "zh.json"));
        if (extra.Count == 0) return null;

        string next = Path.Combine(staging, ".repair-" + Guid.NewGuid().ToString("N"));
        long available = limits.TotalBytes;
        int remaining = limits.Entries;
        CopyTree(original, next, 0);
        foreach (string relative in extra)
        {
            string target = Path.Combine(next, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyFile(new FileInfo(Path.Combine(donor, relative)), target);
        }
        string summary = fish ? "补入雕像贴图" : tracks == 0 ? "补入简体中文" : $"补入 {tracks} 个音乐文件" + (extra.Count > tracks ? "和简体中文" : "");
        return (next, summary);

        void CopyTree(string from, string to, int depth)
        {
            if (depth > 64) throw new InvalidDataException("补装目录层级过深。");
            Directory.CreateDirectory(to);
            foreach (var child in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0 || --remaining < 0)
                    throw new InvalidDataException("现有模组包含链接或文件过多，未补装。");
                string target = Path.Combine(to, child.Name);
                if (child is DirectoryInfo dir) CopyTree(dir.FullName, target, depth + 1);
                else CopyFile((FileInfo)child, target);
            }
        }
        void CopyFile(FileInfo item, string target)
        {
            if (item.Length > limits.FileBytes || item.Length > available)
                throw new InvalidDataException("补装后会超过导入大小上限。");
            available -= item.Length;
            File.Copy(item.FullName, target, overwrite: false);
        }
    }

    private static bool CanAddChinese(string installed, string donor)
    {
        string folder = Path.Combine(installed, "i18n");
        string file = Path.Combine(donor, "i18n", "zh.json");
        if (!File.Exists(file) || !Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget != null
            || new FileInfo(file).Length > 12 * 1024 * 1024
            || Directory.EnumerateFileSystemEntries(folder).Any(f => Path.GetFileName(f).StartsWith("zh", StringComparison.OrdinalIgnoreCase)))
            return false;
        string a = Path.Combine(folder, "default.json"), b = Path.Combine(donor, "i18n", "default.json");
        if (!File.Exists(a) || !File.Exists(b) || new FileInfo(a).LinkTarget != null
            || new FileInfo(a).Length > 12 * 1024 * 1024 || new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var input = File.OpenRead(a);
        using var other = File.OpenRead(b);
        using var hash = System.Security.Cryptography.SHA256.Create();
        if (!hash.ComputeHash(input).SequenceEqual(hash.ComputeHash(other))) return false;
        try
        {
            using var doc = ReadManifest(file);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.EnumerateObject().Any()
                && doc.RootElement.EnumerateObject().All(x => x.Value.ValueKind == JsonValueKind.String);
        }
        catch (JsonException) { return false; }
    }

    // Check the container and first identification packet, not the playable
    // duration or the samples. The game remains responsible for decoding.
    private static bool IsVorbisCandidate(string path)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        if (stream.Length < 58) return false;
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x5367674f || reader.ReadByte() != 0 || reader.ReadByte() != 2) return false;
        stream.Position = 26;
        int segments = reader.ReadByte();
        if (segments == 0 || reader.ReadByte() < 30 || stream.Length < 27 + segments + 30) return false;
        stream.Position = 27 + segments;
        return reader.ReadByte() == 1 && System.Text.Encoding.ASCII.GetString(reader.ReadBytes(6)) == "vorbis";
    }
}
