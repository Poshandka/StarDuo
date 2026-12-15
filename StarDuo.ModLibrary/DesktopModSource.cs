namespace StarDuo.ModLibrary;

/// <summary>Only a Cinderbox desktop profile contains PC mods. Never merge the
/// parallel mobile profile, bundled game, loader, or saves into that selection.</summary>
public static class DesktopModSource
{
    public const string AndroidPackage = "这是 Android 安装包。请从 Cinderbox 选择 desktop/Mods 文件夹或它的 ZIP。";
    private const string NoProfile = "没有找到桌面模组。请选择 Cinderbox 的 desktop/Mods 文件夹。";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    // This runs after path, case collision and link validation but before
    // extraction. ZIPs don't have to include explicit directory entries.
    internal static string? ArchivePrefix(HashSet<string> dirs, Dictionary<string,bool> paths)
    {
        if (paths.ContainsKey("AndroidManifest.xml") &&
            (paths.ContainsKey("classes.dex") || paths.ContainsKey("resources.arsc")))
            throw new InvalidDataException(AndroidPackage);
        if (paths.ContainsKey("manifest.json")) return null;
        string? selected = null;
        bool profile = false;
        foreach (string dir in dirs)
        {
            if (dir.Contains('/') || dir.StartsWith('.') || Names.Equals(dir, "__MACOSX")) continue;
            if (paths.ContainsKey(dir + "/manifest.json")) continue;
            string? target = null;
            if (Names.Equals(dir, "desktop") && dirs.Contains(dir + "/Mods"))
                target = dir + "/Mods/";
            else if (dirs.Contains(dir + "/desktop/Mods"))
                target = dir + "/desktop/Mods/";
            else if (Names.Equals(dir, "Mods") && (dirs.Contains("GameFiles") || dirs.Contains("Saves") ||
                     dirs.Contains("SaveBackups") || paths.ContainsKey("config.ini")))
                target = dir + "/";
            else if (Names.Equals(dir, "mobile") && dirs.Contains(dir + "/Mods") ||
                     dirs.Contains(dir + "/mobile/Mods") || dirs.Contains(dir + "/cinderbox-internal") ||
                     Names.Equals(dir, "cinderbox-internal"))
                profile = true;
            if (target == null) continue;
            if (selected != null) throw new InvalidDataException("找到多个桌面模组目录，请一次选择一个 desktop/Mods。");
            selected = target;
        }
        if (selected == null && profile) throw new InvalidDataException(NoProfile);
        return selected;
    }

    // The picker and Files drop folder must make the same choice before
    // NSFileCoordinator snapshots anything. Never coordinate a whole game.
    public static string? FolderPrefix(string path)
    {
        var parent = new DirectoryInfo(path);
        var roots = parent.EnumerateFileSystemInfos().ToArray();
        if (roots.Any(item => Names.Equals(item.Name, "manifest.json"))) return null;
        static DirectoryInfo? Child(IEnumerable<FileSystemInfo> siblings, string name)
        {
            var matches = siblings.Where(i => Names.Equals(i.Name, name)).ToArray();
            if (matches.Length == 0) return null;
            if (matches.Length != 1 || matches[0].Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("请从原始目录选择一个 desktop/Mods 文件夹。");
            return matches[0] as DirectoryInfo;
        }
        if (Child(roots, "desktop") is { } desktop &&
            Child(desktop.EnumerateFileSystemInfos(), "Mods") is { } mods)
            return desktop.Name + "/" + mods.Name;
        if (Child(roots, "Mods") is { } flat &&
            (Names.Equals(parent.Name, "desktop") || roots.Any(x => Names.Equals(x.Name, "GameFiles") ||
                Names.Equals(x.Name, "Saves") || Names.Equals(x.Name, "SaveBackups") || Names.Equals(x.Name, "config.ini"))))
        {
            if (Names.Equals(parent.Name, "mobile")) throw new InvalidDataException(NoProfile);
            return flat.Name;
        }
        if (roots.Any(x => Names.Equals(x.Name, "cinderbox-internal")) ||
            Child(roots, "mobile") is { } mobile && Child(mobile.EnumerateFileSystemInfos(), "Mods") != null)
            throw new InvalidDataException(NoProfile);
        return null;
    }
}
