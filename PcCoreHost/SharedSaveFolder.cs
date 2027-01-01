internal static class SharedSaveFolder
{
    // Settings can show the save center before a first launch or an upgrade.
    // Only Prepare may move folders or publish a link.
    internal static string ForSettings(string documents, string legacy)
    {
        string shared = Path.Combine(documents, "Saves");
        var original = new DirectoryInfo(legacy);
        if (new DirectoryInfo(shared).LinkTarget != null || File.Exists(shared) || File.Exists(legacy))
            throw new IOException("存档路径异常。");
        if (original.LinkTarget is not { } link)
            return original.Exists ? legacy : shared;
        if (link != Path.GetRelativePath(Path.GetDirectoryName(legacy)!, shared))
            throw new IOException("原存档目录已有其他链接。");
        return shared;
    }

    // Keep the path used by the PC game and older builds working. Files sees a real
    // directory, and the relative link survives iOS moving the app's data container.
    internal static string Prepare(string documents, string legacy)
    {
        string shared = Path.Combine(documents, "Saves");
        string parent = Path.GetDirectoryName(legacy)!;
        string target = Path.GetRelativePath(parent, shared);
        Directory.CreateDirectory(parent);
        if (new DirectoryInfo(shared).LinkTarget is not null || File.Exists(shared))
            throw new IOException("Saves 需要是普通文件夹。");
        if (new DirectoryInfo(legacy).LinkTarget is { } link)
        {
            if (link != target) throw new IOException("原存档目录已有其他链接。");
            Directory.CreateDirectory(shared);
            return shared;
        }

        // Prepare the link before moving any farm. A launch interrupted between the
        // directory rename and link rename can finish using the same pending link.
        string pending = Path.Combine(parent, ".stardew-saves-link");
        if (new DirectoryInfo(pending).LinkTarget is { } prepared)
        {
            if (prepared != target) throw new IOException("存档链接准备失败。");
        }
        else Directory.CreateSymbolicLink(pending, target);

        if (Directory.Exists(legacy))
        {
            if (Directory.Exists(shared))
            {
                // Some players created Saves themselves. Keep the established farm
                // when names collide and preserve the complete incoming copy separately.
                string conflicts = Path.Combine(documents, "存档冲突", Guid.NewGuid().ToString("N"));
                foreach (var item in new DirectoryInfo(shared).EnumerateFileSystemInfos())
                {
                    string destination = Path.Combine(legacy, item.Name);
                    if (Path.Exists(destination) || new FileInfo(destination).LinkTarget is not null)
                    {
                        Directory.CreateDirectory(conflicts);
                        destination = Path.Combine(conflicts, item.Name);
                    }
                    if (item is DirectoryInfo directory) directory.MoveTo(destination);
                    else ((FileInfo)item).MoveTo(destination);
                }
                Directory.Delete(shared, recursive: false);
            }
            Directory.Move(legacy, shared);
        }
        else Directory.CreateDirectory(shared);
        try { Directory.Move(pending, legacy); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!Path.Exists(legacy) && new DirectoryInfo(legacy).LinkTarget is null)
                Directory.Move(shared, legacy);
            throw;
        }
        return shared;
    }
}
