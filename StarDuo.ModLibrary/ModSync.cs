using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StarDuo.ModLibrary;

[Flags]
public enum ModSyncScope { Mods = 1, Settings = 2, Both = Mods | Settings }

public sealed record ModSyncPreview
{
    public string Source { get; internal init; } = "";
    internal string Stamp { get; init; } = "";
    internal ModSyncScope Scope { get; init; }
    internal ModSyncPreview() { }
    public string[] Changes { get; internal init; } = Array.Empty<string>();
    public string[] Skipped { get; internal init; } = Array.Empty<string>();
    public int Unchanged { get; internal init; }
    public int Replacements { get; internal init; }
}

// Immutable snapshots travel via Files, never via the game's Steam namespace.
// Only the local catalog owns package paths, pending deletions and activation links.
public sealed partial class ModLibrary
{
    private sealed record SyncMod(string Id, string Version, bool? Enabled);
    private sealed record SyncIndex(int Format, ModSyncScope Scope, SyncMod[] Mods, bool Backup);
    private sealed record SyncPart(string Path, long Size, Func<Stream> Open);
    private sealed record SyncUpdate(SyncMod Item, ModPackage? Local, SyncPart[] Parts, bool Body, bool Config, bool Enabled);
    private const string IndexFile = "StarDuo.json";
    private const string Extension = ".sdsync";
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;

    private static void RequireSync([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool success, string error = "同步包格式不正确，请重新发送。")
    {
        if (!success) throw new InvalidDataException(error);
    }

    private static bool IsConfig(string name) => IdComparer.Equals(name, "config.json");
    private static bool Included(string name) => !name.StartsWith('.') && !name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) &&
        !IdComparer.Equals(name, "Saves") && !IdComparer.Equals(name, "save-backups") &&
        !IdComparer.Equals(name, "ErrorLogs") && !IdComparer.Equals(name, "Logs") &&
        !IdComparer.Equals(name, "__MACOSX") && !name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && !name.Contains('\\');

    private static void CheckOrdinary(FileSystemInfo item)
    {
        RequireSync(item.Exists && item.LinkTarget is null && (item.Attributes & FileAttributes.ReparsePoint) == 0,
            "有文件缺失或指向链接，请检查模组和同步文件夹。");
    }

    private string CheckedFolder(ModPackage package)
    {
        string folder = PackagePath(package.Key);
        CheckOrdinary(new DirectoryInfo(Path.GetDirectoryName(folder)!));
        CheckOrdinary(new DirectoryInfo(folder));
        RequireSync(!unavailable.Contains(package.Key) && (!published.ContainsKey(package.Key) || ReadKey(folder) == package.Key)
            && HasIdentity(folder, package.UniqueID), "找不到已安装的模组或清单已更改，请检查 " + package.UniqueID);
        return folder;
    }

    // Do not follow a link even transiently when discovering a package or a config.
    private IEnumerable<SyncPart> LocalParts(string rootPath, ModSyncScope scope, CancellationToken token)
    {
        var dirs = new Stack<DirectoryInfo>();
        dirs.Push(new DirectoryInfo(rootPath));
        while (dirs.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            CheckOrdinary(dir);
            foreach (var item in dir.EnumerateFileSystemInfos())
            {
                if (!Included(item.Name)) continue;
                string relative = Path.GetRelativePath(rootPath, item.FullName).Normalize();
                bool config = IsConfig(relative);
                if (!scope.HasFlag(config ? ModSyncScope.Settings : ModSyncScope.Mods)) continue;
                CheckOrdinary(item);
                RequireSync(!item.Name.Contains(':') && !item.Name.Any(char.IsControl) &&
                    !item.Name.EndsWith('.') && !item.Name.EndsWith(' '), "模组内存在无法同步的路径。");
                if (item is DirectoryInfo sub) { RequireSync(!config); dirs.Push(sub); continue; }
                var file = (FileInfo)item;
                RequireSync(file.Length <= limits.FileBytes, "单个文件超过同步大小上限。");
                yield return new SyncPart(relative.Replace(Path.DirectorySeparatorChar, '/'), file.Length, () =>
                {
                    file.Refresh();
                    CheckOrdinary(file);
                    return file.OpenRead();
                });
            }
        }
    }

    private static string CopyAndHash(Stream input, Stream? output, long size, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                size -= read;
                RequireSync(size >= 0, "文件大小已变化，请重试。");
                hash.AppendData(buffer, 0, read);
                output?.Write(buffer, 0, read);
            }
            RequireSync(size == 0, "同步文件未下载完整。");
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string Fingerprint(IEnumerable<SyncPart> parts, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts.OrderBy(p => p.Path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            using var input = part.Open();
            hash.AppendData(Encoding.UTF8.GetBytes(part.Path + "\0" + CopyAndHash(input, null, part.Size, token)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void CheckScope(ModSyncScope scope) =>
        RequireSync(scope is ModSyncScope.Mods or ModSyncScope.Settings or ModSyncScope.Both, "请至少选择一个同步项目。");

    // One snapshot may contain many independent imports. Keep each file bounded and
    // apply a separate aggregate ceiling without changing normal ZIP import limits.
    private ImportLimits SyncLimits => new(Math.Min(200000, 8 * limits.Entries),
        Math.Min(8L << 30, 4 * limits.TotalBytes), limits.FileBytes);

    public string SendSnapshot(string directory, ModSyncScope scope, CancellationToken token = default)
    {
        lock (transaction)
            return WriteSnapshot(directory, scope, entries.Where(p => !p.PendingDelete).ToArray(), false, token);
    }

    private string WriteSnapshot(string directory, ModSyncScope scope, ModPackage[] selected, bool backup, CancellationToken token)
    {
        CheckScope(scope);
        token.ThrowIfCancellationRequested();
        RequireSync(selected.Length is > 0 and <= 4096, "没有可同步的模组或数量超过上限。");
        var output = new DirectoryInfo(directory);
        RequireSync(!IsWithin(output.FullName, root) && !IsWithin(output.FullName, activeRoot) &&
            !IsWithin(output.FullName, Path.Combine(Path.GetDirectoryName(root)!, "Saves")) &&
            (filesRoot == null || !IsWithin(output.FullName, filesRoot)), "请在模组和存档目录以外选择同步文件夹。");
        output.Create();
        CheckOrdinary(output);
        string temporary = Path.Combine(output.FullName, "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            var index = new List<SyncMod>();
            var bound = SyncLimits;
            long bytes = 0;
            int count = 1;
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (var package in selected)
                {
                    token.ThrowIfCancellationRequested();
                    var folder = CheckedFolder(package);
                    var seen = new HashSet<string>(IdComparer);
                    foreach (var part in LocalParts(folder, scope, token))
                    {
                        RequireSync(++count <= bound.Entries && (bytes += part.Size) <= bound.TotalBytes,
                            "模组数量或体积超过同步上限。");
                        RequireSync(seen.Add(part.Path), "模组中有重名文件。");
                        using var input = part.Open();
                        using var destination = zip.CreateEntry(index.Count + "/" + part.Path, CompressionLevel.Fastest).Open();
                        CopyAndHash(input, destination, part.Size, token);
                    }
                    if (scope.HasFlag(ModSyncScope.Mods)) RequireSync(seen.Contains("manifest.json"));
                    index.Add(new SyncMod(package.UniqueID, package.Version, scope.HasFlag(ModSyncScope.Settings) ? package.Enabled : null));
                }
                var meta = JsonSerializer.SerializeToUtf8Bytes(new SyncIndex(1, scope, index.ToArray(), backup));
                RequireSync(meta.Length <= Math.Min(2 << 20, limits.FileBytes) && bytes + meta.Length <= bound.TotalBytes);
                using var manifest = zip.CreateEntry(IndexFile).Open();
                manifest.Write(meta);
            }
            string hash;
            using (var input = File.OpenRead(temporary)) hash = CopyAndHash(input, null, input.Length, token);
            token.ThrowIfCancellationRequested();
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            string target = Path.Combine(output.FullName, $"StarDuo-{stamp}-{(int)scope}-{hash}{Extension}");
            File.Move(temporary, target);
            return target;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public ModSyncPreview CompareSnapshot(string file, ModSyncScope scope, CancellationToken token = default)
    {
        lock (transaction) return ReadSnapshot(file, scope, null, token);
    }

    public void ReceiveSnapshot(ModSyncPreview approved, CancellationToken token = default)
    {
        lock (transaction) ReadSnapshot(approved.Source, approved.Scope, approved, token);
    }

    private ModSyncPreview ReadSnapshot(string file, ModSyncScope scope, ModSyncPreview? approved, CancellationToken token)
    {
        CheckScope(scope);
        token.ThrowIfCancellationRequested();
        var source = new FileInfo(file);
        CheckOrdinary(source);
        RequireSync(source.Length <= SyncLimits.TotalBytes + (256L << 20) && source.Extension == Extension);
        using var stream = source.OpenRead();
        string hash = CopyAndHash(stream, null, stream.Length, token);
        RequireSync(source.Name.EndsWith("-" + hash + Extension, StringComparison.Ordinal),
            "同步包校验失败，请等待云盘下载完成或重新发送。");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var paths = ValidateArchive(zip, token, SyncLimits);
        var info = zip.GetEntry(IndexFile);
        if (info == null || info.Length > 2 << 20) throw new InvalidDataException("未找到同步清单。");
        SyncIndex index;
        using (var input = info.Open())
        using (var metadata = new MemoryStream())
        {
            CopyAndHash(input, metadata, info.Length, token);
            index = JsonSerializer.Deserialize<SyncIndex>(metadata.ToArray()) ?? throw new InvalidDataException("同步清单为空。");
        }
        CheckScope(index.Scope);
        RequireSync(index.Format == 1 && index.Mods is {Length: > 0 and <= 4096} && index.Scope.HasFlag(scope),
            "这份快照没有包含所选项目，请调整开关后重试。");
        var groups = index.Mods.Select(_ => new List<SyncPart>()).ToArray();
        foreach (var (entry, name) in paths)
        {
            if (name == IndexFile) continue;
            int slash = name.IndexOf('/');
            if (slash < 1 || !int.TryParse(name[..slash], out int n) || (uint)n >= groups.Length || name[..slash] != n.ToString())
                throw new InvalidDataException("同步包有多余或无效的目录。");
            string relative = name[(slash+1)..];
            RequireSync(!entry.FullName.EndsWith('/') && relative.Split('/').All(Included) &&
                index.Scope.HasFlag(IsConfig(relative) ? ModSyncScope.Settings : ModSyncScope.Mods));
            groups[n].Add(new SyncPart(relative, entry.Length, entry.Open));
        }

        var seen = new HashSet<string>(IdComparer);
        var byId = entries.ToDictionary(p => p.UniqueID, IdComparer);
        var changes = new List<string>();
        var updates = new List<SyncUpdate>();
        var skipped = new List<string>();
        var stamp = new StringBuilder(hash);
        for (int n = 0; n < index.Mods.Length; n++)
        {
            token.ThrowIfCancellationRequested();
            SyncMod item = index.Mods[n];
            RequireSync(item?.Id != null && IdPattern.IsMatch(item.Id) && seen.Add(item.Id) &&
                !string.IsNullOrWhiteSpace(item.Version) && item.Version.Length <= 256 && !item.Version.Any(char.IsControl)
                && item.Enabled.HasValue == index.Scope.HasFlag(ModSyncScope.Settings));
            byId.TryGetValue(item.Id, out var local);
            bool mods = scope.HasFlag(ModSyncScope.Mods), settings = scope.HasFlag(ModSyncScope.Settings);
            if (local?.PendingDelete == true || !mods && local?.Version != item.Version)
            {
                skipped.Add(item.Id + (local?.PendingDelete == true ? " · 待删除" : local == null ? " · 未安装" : " · 版本不符"));
                continue;
            }
            if (mods) RequireSync(groups[n].Any(part => IdComparer.Equals(part.Path, "manifest.json")), "同步包缺少模组清单。");
            var remote = groups[n].Where(p => IsConfig(p.Path) ? settings : mods).ToArray();
            SyncPart[] here = local == null ? Array.Empty<SyncPart>() :
                LocalParts(CheckedFolder(local), mods ? ModSyncScope.Both : scope, token).ToArray();
            string bodyHash = Fingerprint(here.Where(p => !IsConfig(p.Path)), token);
            string configHash = Fingerprint(here.Where(p => IsConfig(p.Path)), token);
            stamp.Append('|').Append(local?.Key).Append(local?.Enabled).Append(bodyHash).Append(configHash);
            bool body = mods && (local == null || local.Version != item.Version ||
                bodyHash != Fingerprint(remote.Where(p => !IsConfig(p.Path)), token));
            bool config = settings && (index.Backup || remote.Any(p => IsConfig(p.Path))) &&
                configHash != Fingerprint(remote.Where(p => IsConfig(p.Path)), token);
            bool enabled = (settings ? item.Enabled : local?.Enabled) == true;
            if (!body && !config && enabled == local?.Enabled) continue;
            changes.Add(item.Id + "  " + (body ? (local == null ? "新增 " : local.Version + " → ") + item.Version : "") +
                (config ? " 配置" : "") + (enabled != local?.Enabled ? enabled ? " 启用" : " 停用" : ""));
            updates.Add(new SyncUpdate(item, local, remote, body, config, enabled));
        }

        var plan = new ModSyncPreview { Source = source.FullName, Scope = scope, Stamp = stamp.ToString(),
            Changes = changes.ToArray(), Skipped = skipped.ToArray(), Unchanged = index.Mods.Length - updates.Count - skipped.Count,
            Replacements = updates.Count(u => u.Local != null) };
        if (approved != null)
        {
            RequireSync(approved.Stamp == plan.Stamp && approved.Changes.SequenceEqual(plan.Changes) &&
                approved.Skipped.SequenceEqual(plan.Skipped), "确认后本机或同步包有变化，请重新比较。");
            if (updates.Count != 0) InstallSnapshot(updates, token);
        }
        return plan;
    }

    // Prepare a complete new generation before changing the catalog. This keeps a
    // running activation and every installed folder intact on a failed transfer.
    private void InstallSnapshot(List<SyncUpdate> updates, CancellationToken token)
    {
        string stage = Path.Combine(root, ".sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var staged = new List<(string Path, ModPackage Package)>();
        var moved = new List<string>();
        var next = entries.ToList();
        try
        {
            foreach (var update in updates)
            {
                token.ThrowIfCancellationRequested();
                var old = update.Local;
                ModPackage package;
                if (update.Body || update.Config)
                {
                    string folder = Path.Combine(stage, staged.Count.ToString());
                    Directory.CreateDirectory(folder);
                    if (!update.Body)
                    {
                        // A settings-only receive cannot introduce a DLL or another
                        // package file, even when the source is a combined snapshot.
                        CopyLocalForSettings(CheckedFolder(old!), folder, token);
                    }
                    else
                    {
                        foreach (var part in update.Parts.Where(p => !IsConfig(p.Path)))
                        {
                            token.ThrowIfCancellationRequested();
                            string path = Path.GetFullPath(Path.Combine(folder, part.Path));
                            RequireSync(IsWithin(path, folder));
                            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                            using var input = part.Open();
                            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                            CopyAndHash(input, output, part.Size, token);
                        }
                        if (old != null) PreserveConfig(old, folder);
                    }
                    if (update.Config)
                    {
                        foreach (var path in Directory.EnumerateFiles(folder).Where(f => IsConfig(Path.GetFileName(f))))
                            File.Delete(path);
                        if (update.Parts.SingleOrDefault(p => IsConfig(p.Path)) is { } config)
                        {
                            RequireSync(config.Size <= 16L << 20, "模组配置文件过大。");
                            string path = Path.Combine(folder, "config.json");
                            using (var input = config.Open())
                            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                                CopyAndHash(input, output, config.Size, token);
                            using var document = ReadManifest(path);
                            RequireSync(document.RootElement.ValueKind == JsonValueKind.Object, "模组配置不是 JSON 对象。");
                        }
                    }
                    package = ParseManifest(FindManifest(folder));
                    RequireSync(IdComparer.Equals(package.UniqueID, update.Item.Id) && package.Version == update.Item.Version &&
                        (old == null || (old.EntryDll == null) == (package.EntryDll == null) &&
                        IdComparer.Equals(old.ContentPackFor, package.ContentPackFor)), "模组身份、类型或版本与清单不一致。");
                    if (old != null)
                        package = package with { ReplacedKeys = (old.ReplacedKeys ?? Array.Empty<string>()).Append(old.Key).ToArray() };
                    staged.Add((folder, package));
                }
                else package = old!;
                package = package with { Enabled = update.Enabled };
                if (old == null) next.Add(package);
                else next[next.IndexOf(old)] = package;
            }
            var replaced = updates.Select(u => u.Local).OfType<ModPackage>().ToArray();
            if (replaced.Length > 0)
            {
                string backups = Path.Combine(Path.GetDirectoryName(root)!, "Mod同步备份");
                WriteSnapshot(backups, updates.Any(u => u.Body && u.Local != null) ? ModSyncScope.Both : ModSyncScope.Settings,
                    replaced, true, token);
            }
            token.ThrowIfCancellationRequested();
            foreach (var (folder, package) in staged)
            {
                string target = Path.Combine(packages, package.Key);
                Directory.Move(folder, target);
                moved.Add(target);
            }
            Save(next);
            moved.Clear();
            foreach (var (_, package) in staged) PublishFolder(package);
        }
        finally
        {
            foreach (string path in moved) Directory.Delete(path, true);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static void CopyLocalForSettings(string source, string target, CancellationToken token)
    {
        var dirs = new Stack<(string Source, string Target)>();
        dirs.Push((source, target));
        while (dirs.TryPop(out var dir))
        {
            foreach (var item in new DirectoryInfo(dir.Source).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (dir.Source == source && (IdComparer.Equals(item.Name, Receipt) || IsConfig(item.Name))) continue;
                CheckOrdinary(item);
                string path = Path.Combine(dir.Target, item.Name);
                if (item is DirectoryInfo)
                {
                    Directory.CreateDirectory(path);
                    dirs.Push((item.FullName, path));
                }
                else File.Copy(item.FullName, path);
            }
        }
    }
}
