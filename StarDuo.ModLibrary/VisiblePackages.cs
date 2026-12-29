using System.Collections.Concurrent;
using System.Text;
namespace StarDuo.ModLibrary;

public sealed partial class ModLibrary
{
    // The catalog still owns the opaque keys. A hidden receipt travels with the
    // real folder, even across a sandbox relocation or a rename in Files.
    private const string Receipt = ".starduo-package";
    private readonly string? filesRoot;
    private readonly ConcurrentDictionary<string, string> published = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);

    private static bool OrdinaryDirectory(string path) =>
        Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null;

    private static string? ReadKey(string directory)
    {
        try
        {
            var file = new FileInfo(Path.Combine(directory, Receipt));
            if (file.Exists && file.Length == 32 && file.LinkTarget is null)
            {
                string key = File.ReadAllText(file.FullName);
                if (Guid.TryParseExact(key, "N", out _)) return key;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool HasIdentity(string folder, string id)
    {
        try
        {
            var file = new FileInfo(FindManifest(folder));
            if (!file.Exists || file.LinkTarget is not null || file.Length > 1024 * 1024) return false;
            using var manifest = ReadManifest(file.FullName);
            return id.Equals(String(manifest.RootElement, "UniqueID"), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        { return false; }
    }

    private string PackagePath(string key) => published.TryGetValue(key, out var folder)
        ? folder : Path.Combine(packages, key);

    // Only a catalog-owned package should be excluded from the drop scanner.
    // A ZIP or a folder from another installation remains importable.
    public bool IsInstalledFolder(string path)
    {
        if (filesRoot is null || ReadKey(path) is not string key) return false;
        lock (transaction) return published.ContainsKey(key) || unavailable.Contains(key);
    }

    private void OpenFiles()
    {
        if (filesRoot is null) return;
        Directory.CreateDirectory(filesRoot);
        if (!OrdinaryDirectory(filesRoot) || !OrdinaryDirectory(root) || !OrdinaryDirectory(packages))
            throw new IOException("请使用普通的 Mods 和 ModLibrary 目录。");
        var keys = entries.SelectMany(p => (p.ReplacedKeys ?? Array.Empty<string>()).Append(p.Key)
            .Select(key => (key, p.UniqueID))).ToDictionary(pair => pair.key, pair => pair.UniqueID);
        if (keys.Count == 0) return;
        foreach (var path in Directory.EnumerateDirectories(filesRoot))
        {
            string leaf = Path.GetFileName(path);
            if (leaf.StartsWith('.') || leaf is "已导入" or "__MACOSX" || !OrdinaryDirectory(path)) continue;
            if (ReadKey(path) is not string key || !keys.TryGetValue(key, out var id) || unavailable.Contains(key)) continue;
            if (Directory.Exists(Path.Combine(packages, key)) || !HasIdentity(path, id) || !published.TryAdd(key, path))
            {
                // Never choose an owner by enumeration order or move a user's duplicate.
                published.TryRemove(key, out _);
                unavailable.Add(key);
            }
        }
        foreach (var entry in entries)
        {
            if (unavailable.Contains(entry.Key)) continue;
            if (!published.ContainsKey(entry.Key)) PublishFolder(entry);
            if (!OrdinaryDirectory(PackagePath(entry.Key))) unavailable.Add(entry.Key);
        }
    }

    private static string DisplayFolder(ModPackage package)
    {
        var name = new StringBuilder();
        foreach (Rune c in package.Name.Normalize().EnumerateRunes())
        {
            if (name.Length >= 56) break;
            name.Append(Rune.IsControl(c) || "/\\:*?\"<>|".Contains(c.ToString()) ? "_" : c.ToString());
        }
        string leaf = name.ToString().Trim().Trim('.').Trim();
        return leaf is "" or "__MACOSX" or "已导入" or "导入结果.txt" ? "Mod " + package.Key[..8] : leaf;
    }

    // The package is already committed in Packages. Attach the receipt before
    // an atomic rename on the same volume. A crash at either side of the rename
    // leaves one complete owner. Never copy, merge or overwrite an existing tree.
    private void PublishFolder(ModPackage package)
    {
        if (filesRoot is null) return;
        try
        {
            string source = Path.Combine(packages, package.Key);
            if (!OrdinaryDirectory(source) || !OrdinaryDirectory(filesRoot)) return;
            string leaf = DisplayFolder(package), path = Path.Combine(filesRoot, leaf);
            for (int i = 2; Directory.Exists(path) || File.Exists(path) || new FileInfo(path).LinkTarget != null; i++)
                path = Path.Combine(filesRoot, $"{leaf} ({i})");
            string marker = Path.Combine(source, Receipt);
            if (ReadKey(source) != package.Key)
            {
                string temp = marker + "-" + Guid.NewGuid().ToString("N");
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    output.Write(Encoding.ASCII.GetBytes(package.Key));
                File.Move(temp, marker, overwrite: true);
            }
            Directory.Move(source, path);
            published[package.Key] = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The original package remains usable. Retry publication on next launch.
            Console.WriteLine("Stardew Mods: 文件目录同步延后 " + e.GetType().Name);
        }
    }
}
