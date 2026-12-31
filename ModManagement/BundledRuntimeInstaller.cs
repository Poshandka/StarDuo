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
            ?? throw new InvalidDataException("安装包内的资源索引为空。");
        if (index.Format != "starduo-runtime-v1" || index.Files is null || index.Files.Length is 0 or >30000)
            throw new InvalidDataException("安装包内的资源索引无效。");
        var seen = new HashSet<string>(index.Files.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var file in index.Files)
        {
            if (file is null) throw new InvalidDataException("安装包内有空的资源条目。");
            ValidatePath(file.Path);
            if (!seen.Add(file.Path) || file.Bytes < 0 || file.Sha256 is null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("安装包内的资源条目无效：" + file.Path);
        }
        if (index.Id != Identity(index.Files)) throw new InvalidDataException("安装包的资源索引校验失败。");
        sourceRoot = Path.GetFullPath(sourceRoot); destinationRoot = Path.GetFullPath(destinationRoot);
        Directory.CreateDirectory(destinationRoot);
        if ((File.GetAttributes(destinationRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("游戏安装目录不能是链接。");
        Receipt? previous = ReadReceipt(receiptPath);
        string pendingRoot = Path.Combine(Path.GetDirectoryName(receiptPath)!, "Pending");
        if (Directory.Exists(pendingRoot))
        {
            if ((File.GetAttributes(pendingRoot) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("运行文件的临时目录不能是链接。");
            foreach (string temporary in Directory.EnumerateFiles(pendingRoot, "*.tmp")) File.Delete(temporary);
        }
        var old = previous?.Files.ToDictionary(x => x.File.Path, StringComparer.Ordinal)
            ?? new Dictionary<string, Installed>(StringComparer.Ordinal);
        var installed = new Installed[index.Files.Length];
        int completed = 0;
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
                throw new InvalidDataException("安装包的资源路径含有链接："+entry.Path);
            bool matches = file.Exists && file.Length == entry.Bytes;
            var record = matches ? old.GetValueOrDefault(entry.Path) : null;
            bool recorded = record != null && record.File == entry && record.ModifiedUtcTicks == file.LastWriteTimeUtc.Ticks;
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
            installed[completed++] = recorded ? record! : new(entry, file.LastWriteTimeUtc.Ticks);
            progress?.Report(new(completed, index.Files.Length, copiedBytes));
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
        if (previous?.Id != index.Id || previous.Files.Length != installed.Length || copied > 0 || hashed > 0 || retired > 0)
            AtomicJson(receiptPath, new Receipt(1, index.Id, installed));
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
            var names = new HashSet<string>(receipt.Files.Length, StringComparer.OrdinalIgnoreCase);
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
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.Contains(':'))
            throw new InvalidDataException("安装包的资源路径无效：" + path);
        ReadOnlySpan<char> name = path;
        foreach (var range in name.Split('/'))
        {
            var part = name[range];
            if (part is "" or "." or ".." || range.Start.Value == 0 &&
                (part.Equals("Mods", StringComparison.OrdinalIgnoreCase) ||
                 part.Equals("Saves", StringComparison.OrdinalIgnoreCase) ||
                 part.Equals("Checkpoints", StringComparison.OrdinalIgnoreCase) ||
                 part.Equals("ModLibrary", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("安装包的资源路径无效：" + path);
        }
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
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("安装包的资源路径含有链接：" + relative);
                // Every file is unique in the validated index. Only parents will be revisited.
                if ((attributes & FileAttributes.Directory) != 0) checkedPaths?.Add(current);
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
                throw new InvalidDataException("安装包内的资源文件校验失败：" + entry.Path);
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private static string Identity(IEnumerable<Entry> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Hash the same UTF-8 records without allocating two strings and a byte array per file.
        Span<byte> line = stackalloc byte[1024];
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var file in files.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            if (System.Text.Unicode.Utf8.TryWrite(line, culture, $"{file.Path}\0{file.Bytes}\0{file.Sha256}\n", out int written))
                hash.AppendData(line[..written]);
            else
                hash.AppendData(Encoding.UTF8.GetBytes(file.Path + "\0" + file.Bytes.ToString(culture) + "\0" + file.Sha256 + "\n"));
        }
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
