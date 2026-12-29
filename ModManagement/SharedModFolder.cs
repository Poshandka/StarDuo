using Foundation;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

public sealed class SharedModFolder(string documents)
{
    private readonly string root = Path.Combine(documents, "Mods");
    private const string Pending = ".stardew-importing", Archive = "已导入";
    private readonly object gate = new();

    // Make the drop folder visible to Files even before a vanilla cold launch.
    // Never import or initialize the library on the home screen.
    public void EnsureInbox()
    {
        try { Folder(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Console.WriteLine("Stardew Mods: inbox unavailable (" + e.GetType().Name + ")"); }
    }

    // Run on the library worker. An empty drop folder must not initialize SMAPI or the catalog.
    public void Scan(Func<Library> open)
    {
        lock (gate)
        {
            try
            {
                var inbox = Folder(root);
                string working = Path.Combine(root, Pending);
                var items = new List<(FileSystemInfo Source, bool Claimed)>();
                if (Directory.Exists(working))
                    items.AddRange(Candidates(Folder(working)).Select(f => (f, true)));
                items.AddRange(Candidates(inbox).Where(f => f.Name != Archive).Select(f => (f, false)));
                if (items.Count == 0) return;

                Library library = open();
                var messages = new List<string>();
                foreach (var (source, claimed) in items)
                {
                    string current = source.FullName;
                    bool folder = source is DirectoryInfo;
                    if (!claimed && folder && library.IsInstalledFolder(current)) continue;
                    try
                    {
                        if (!claimed)
                        {
                            string next = AvailableName(Folder(working), source.Name);
                            // Files may still be pasting a tree when Stardew comes to the foreground.
                            // Coordinate the claim, then read the same item from its private location.
                            using var url = NSUrl.FromFilename(current);
                            using var coordinator = new NSFileCoordinator();
                            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(ModFileAccess.IdleSeconds));
                            using var registration = deadline.Token.Register(coordinator.Cancel);
                            Exception? failure = null;
                            bool moved = false;
                            coordinator.CoordinateWrite(url, NSFileCoordinatorWritingOptions.ForMoving, out var error, actual =>
                            {
                                try { deadline.Token.ThrowIfCancellationRequested(); Move(actual.Path!, next, folder); moved = true; }
                                catch (Exception ex) { failure = ex; }
                            });
                            if (!moved && deadline.IsCancellationRequested) throw new TimeoutException("文件仍在复制或被占用，下次将重新扫描。");
                            if (!moved) throw new IOException(failure?.Message ?? error?.LocalizedDescription ?? "文件还在复制。");
                            current = next;
                        }
                        using var item = NSUrl.FromFilename(current);
                        string result = ModImportPicker.Import(library, [item]);
                        Move(current, AvailableName(Folder(Path.Combine(root, Archive)), source.Name), folder);
                        messages.Add(source.Name + "　" + result);
                    }
                    catch (Exception error)
                    {
                        messages.Add(source.Name + "　" + error.Message);
                        // A bad ZIP can be corrected and retried without losing the source.
                        if ((claimed || current != source.FullName) && Path.Exists(current))
                            Move(current, AvailableName(inbox, source.Name), folder);
                    }
                }
                if (messages.Count != 0) Log(string.Join("\n", messages));
            }
            catch (Exception error)
            {
                // Imported files are optional; a provider error must not stop the base game.
                Log(error.Message);
            }
        }
    }

    private void Log(string message)
    {
        Console.WriteLine("Stardew Mods: " + message);
        try
        {
            string log = Path.Combine(Folder(root).FullName, "导入结果.txt");
            string next = Path.Combine(root, ".stardew-result-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(next, message);
            File.Move(next, log, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static DirectoryInfo Folder(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.LinkTarget is not null) throw new IOException("请选择普通模组文件夹。");
        directory.Create();
        return directory;
    }

    private static IEnumerable<FileSystemInfo> Candidates(DirectoryInfo directory) =>
        directory.EnumerateFileSystemInfos().Where(f => !f.Name.StartsWith('.') && f.Name != "__MACOSX" &&
            !f.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
            (f is DirectoryInfo || f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)));

    private static string AvailableName(DirectoryInfo directory, string name)
    {
        string result = Path.Combine(directory.FullName, name);
        for (int copy = 2; Path.Exists(result) || new FileInfo(result).LinkTarget is not null; copy++)
            result = Path.Combine(directory.FullName, $"{Path.GetFileNameWithoutExtension(name)} ({copy}){Path.GetExtension(name)}");
        return result;
    }

    private static void Move(string from, string to, bool folder)
    {
        if (folder) Directory.Move(from, to);
        else File.Move(from, to);
    }
}
