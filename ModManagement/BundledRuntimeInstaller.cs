using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StarDuo.ModManagement;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BundledRuntimeInstaller.Index))]
[JsonSerializable(typeof(BundledRuntimeInstaller.Receipt))]
internal partial class RuntimeIndexJson : JsonSerializerContext { }

/// <summary>Updates only bundle-owned runtime files; player data and imported Mods are outside its index.</summary>
public static class BundledRuntimeInstaller
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public sealed record Entry(string Path, long Bytes, string Sha256);
    public sealed record Index(string Format, string Id, Entry[] Files);
    public sealed record Installed(Entry File, long ModifiedUtcTicks);
    public sealed record Receipt(int Format, string Id, Installed[] Files);
    public sealed record Progress(int CompletedFiles, int TotalFiles, long CopiedBytes);
    public sealed record Result(int Files, int CopiedFiles, long CopiedBytes, int HashedExistingFiles,
        int ReusedFiles, int RetiredFiles, double Milliseconds, string IndexId);

    public static Index CreateIndex(string directory)
    {
        var files = new List<Entry>();
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            ValidatePath(relative);
            NoLinks(directory, relative);
            files.Add(new(relative, new FileInfo(file).Length, Hash(file)));
        }
        Entry[] sorted = files.OrderBy(x => x.Path, StringComparer.Ordinal).ToArray();
        return new("starduo-runtime-v1", Identity(sorted), sorted);
    }

    public static void WriteIndex(string path, Index index) => AtomicJson(path, index);

    public static Result Install(string sourceRoot, string indexPath, string destinationRoot, string receiptPath,
        IProgress<Progress>? progress = null, CancellationToken cancellation = default)
    {
        var timer = Stopwatch.StartNew();
        using var indexStream=File.OpenRead(indexPath);
        var index = JsonSerializer.Deserialize(indexStream,RuntimeIndexJson.Default.Index)
            ?? throw new InvalidDataException("The bundled resource index is empty.");
        if (index.Format != "starduo-runtime-v1" || index.Files is null || index.Files.Length is 0 or >30000)
            throw new InvalidDataException("The bundled resource index is invalid.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in index.Files)
        {
            if (file is null) throw new InvalidDataException("A bundled resource entry is empty.");
            ValidatePath(file.Path);
            if (!seen.Add(file.Path) || file.Bytes < 0 || file.Sha256 is null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid bundled resource entry: " + file.Path);
        }
        if (index.Id != Identity(index.Files)) throw new InvalidDataException("The bundled resource index checksum is invalid.");
        sourceRoot = Path.GetFullPath(sourceRoot); destinationRoot = Path.GetFullPath(destinationRoot);
        Directory.CreateDirectory(destinationRoot);
        if ((File.GetAttributes(destinationRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The installed game directory must not be a link.");
        Receipt? previous = ReadReceipt(receiptPath);
        string pendingRoot = Path.Combine(Path.GetDirectoryName(receiptPath)!, "Pending");
        if (Directory.Exists(pendingRoot))
        {
            if ((File.GetAttributes(pendingRoot) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The runtime staging directory must not be a link.");
            foreach (string temporary in Directory.EnumerateFiles(pendingRoot, "*.tmp")) File.Delete(temporary);
        }
        var old = previous?.Files.ToDictionary(x => x.File.Path, StringComparer.Ordinal)
            ?? new Dictionary<string, Installed>(StringComparer.Ordinal);
        var installed = new List<Installed>(index.Files.Length);
        var checkedTargets = new HashSet<string>(StringComparer.Ordinal);
        var checkedSources = new HashSet<string>(StringComparer.Ordinal);
        int copied = 0, hashed = 0, reused = 0, retired = 0;
        long copiedBytes = 0;
        foreach (var entry in index.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            string? parent=Path.GetDirectoryName(entry.Path);
            if(!string.IsNullOrEmpty(parent)&&!checkedTargets.Contains(Path.Combine(destinationRoot,parent)))
                NoLinks(destinationRoot,parent,checkedTargets);
            string target = Path.Combine(destinationRoot, entry.Path);
            var file = new FileInfo(target);
            var attributes=file.Attributes;
            if(attributes!=(FileAttributes)(-1)&&(attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("A bundle-owned resource path contains a link: "+entry.Path);
            bool matches = file.Exists && file.Length == entry.Bytes;
            bool recorded = matches && old.TryGetValue(entry.Path, out var record)
                && record.File == entry && record.ModifiedUtcTicks == file.LastWriteTimeUtc.Ticks;
            if (matches && !recorded)
            {
                hashed++;
                matches = Hash(target) == entry.Sha256;
            }
            if (!matches)
            {
                NoLinks(sourceRoot, entry.Path, checkedSources);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                CopyVerified(Path.Combine(sourceRoot, entry.Path), target, entry, pendingRoot, cancellation);
                copied++; copiedBytes += entry.Bytes;
                file.Refresh();
            }
            else reused++;
            installed.Add(new(entry, file.LastWriteTimeUtc.Ticks));
            progress?.Report(new(installed.Count, index.Files.Length, copiedBytes));
        }
        // Retire only unchanged, previously bundle-owned files. A modified file
        // stays in place; neither enumeration nor cleanup enters player folders.
        // An update without game assets uses the player's installed Content.
        // Only an asset-bearing package can retire files from that directory.
        bool includesContent = index.Files.Any(file => file.Path.StartsWith("Content/", StringComparison.OrdinalIgnoreCase));
        foreach (var entry in old.Values.Where(x => !seen.Contains(x.File.Path)
            && (includesContent || !x.File.Path.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))))
        {
            cancellation.ThrowIfCancellationRequested();
            NoLinks(destinationRoot, entry.File.Path);
            string path = Path.Combine(destinationRoot, entry.File.Path);
            if (!File.Exists(path) || Hash(path) != entry.File.Sha256) continue;
            string retiredPath = Path.Combine(Path.GetDirectoryName(receiptPath)!, "Retired", index.Id, entry.File.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(retiredPath)!);
            if (File.Exists(retiredPath)) retiredPath += "." + Guid.NewGuid().ToString("N");
            File.Move(path, retiredPath); retired++;
        }
        // Publish the new receipt only after every file succeeds. Interrupted
        // updates resume by checking existing files; each replacement is atomic.
        if (previous?.Id != index.Id || previous.Files.Length != installed.Count || copied > 0 || hashed > 0 || retired > 0)
            AtomicJson(receiptPath, new Receipt(1, index.Id, installed.ToArray()));
        return new(index.Files.Length, copied, copiedBytes, hashed, reused, retired,
            Math.Round(timer.Elapsed.TotalMilliseconds, 2), index.Id);
    }

    private static Receipt? ReadReceipt(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream=File.OpenRead(path);
            var receipt = JsonSerializer.Deserialize(stream,RuntimeIndexJson.Default.Receipt);
            if (receipt?.Format != 1 || receipt.Files is null || receipt.Files.Length > 30000) return null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in receipt.Files)
            {
                if (record?.File is null) return null;
                ValidatePath(record.File.Path);
                if (!names.Add(record.File.Path)) return null;
            }
            return receipt;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException) { return null; }
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains(':')
            || path.Split('/').Any(x => x is "" or "." or "..")
            || new[] { "Mods", "Saves", "Checkpoints", "ModLibrary" }.Contains(path.Split('/')[0], StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid bundle-owned resource path: " + path);
    }

    private static void NoLinks(string root, string relative, HashSet<string>? checkedPaths = null)
    {
        string current = root;
        foreach (string part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            if (checkedPaths?.Contains(current) == true) continue;
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A bundle-owned resource path contains a link: " + relative);
                checkedPaths?.Add(current);
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    private static void CopyVerified(string source, string target, Entry entry, string pendingRoot, CancellationToken cancellation)
    {
        Directory.CreateDirectory(pendingRoot);
        string temporary = Path.Combine(pendingRoot, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // Native copies can clone immutable bundle files on APFS. Verify
            // the staged result before its same-volume atomic replacement.
            File.Copy(source, temporary);
            cancellation.ThrowIfCancellationRequested();
            if (new FileInfo(temporary).Length != entry.Bytes || Hash(temporary) != entry.Sha256)
                throw new InvalidDataException("Bundled resource checksum failed: " + entry.Path);
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private static string Identity(IEnumerable<Entry> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.OrderBy(x => x.Path, StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes(file.Path + "\0" + file.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "\0" + file.Sha256 + "\n"));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static void AtomicJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            { JsonSerializer.Serialize(output, value, Json); output.Flush(true); }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
