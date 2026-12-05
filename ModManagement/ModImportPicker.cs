using System.Runtime.ExceptionServices;
using System.Text.Json;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

internal static class ModImportPicker
{
    internal const string Title = "导入模组";

    internal static void ChooseSource(UIViewController owner, Action<bool> open, Action cancelled)
    {
        var choice = UIAlertController.Create(Title, "ZIP 可以多选，已解压的模组请选择文件夹。也可以直接粘贴到「文件 → Stardew → Mods」，回到 App 后自动导入。", UIAlertControllerStyle.Alert);
        void Select(bool folders)
        {
            // The Files sheet needs the presenter back after the alert's dismissal.
            if (choice.PresentingViewController == null) open(folders);
            else choice.DismissViewController(true, () => open(folders));
        }
        choice.AddAction(UIAlertAction.Create("选择 ZIP 文件", UIAlertActionStyle.Default, _ => Select(false)));
        choice.AddAction(UIAlertAction.Create("选择模组文件夹", UIAlertActionStyle.Default, _ => Select(true)));
        choice.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, _ => cancelled()));
        owner.PresentViewController(choice, true, null);
    }

    internal static UIDocumentPickerViewController Create(bool folders) =>
        // Some Files providers expose ZIPs as generic data. The importer checks the archive itself.
        new([folders ? UTTypes.Folder : UTTypes.Data], asCopy: false) { AllowsMultipleSelection = !folders };

    // The caller runs this on its library worker. Each selection commits separately.
    internal static string Import(Library library, NSUrl[] urls, bool folder)
    {
        int count = 0;
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        void TryImport(string? name, Action import)
        {
            try { import(); }
            catch (JsonException error)
            {
                string position = error.LineNumber is { } line ? $"，请检查第 {line + 1} 行附近的内容" : "";
                failures.Add($"「{name}」模组清单的 JSON 格式有误{position}。");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException)
            {
                failures.Add($"「{name}」{ex.Message}");
            }
        }
        foreach (var url in urls)
        {
            bool access = url.StartAccessingSecurityScopedResource();
            try
            {
                TryImport(url.LastPathComponent, () =>
                {
                    if (!folder && string.Equals(url.LastPathComponent, "manifest.json", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("请选择「选择模组文件夹」，导入包含 manifest.json 的整个目录。");
                    var children = folder ? Read(url, NSFileCoordinatorReadingOptions.WithoutChanges, CollectionItems) : null;
                    if (children is null)
                    {
                        count += Install(library, url, folder, existing);
                        return;
                    }

                    // The selected parent grants access to its children. Finish listing it before coordinating each child.
                    foreach (var child in children)
                    {
                        TryImport(child.Name, () =>
                        {
                            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                                throw new InvalidDataException("请选择原始模组文件夹或 ZIP。");
                            bool directory = child.Attributes.HasFlag(FileAttributes.Directory);
                            using var item = url.Append(child.Name, directory) ?? throw new IOException("无法打开所选项目。");
                            count += Install(library, item, directory, existing);
                        });
                    }
                });
            }
            finally { if (access) url.StopAccessingSecurityScopedResource(); }
        }
        string summary = $"已导入 {count} 个模组";
        if (existing.Count > 0) summary += $"，{existing.Count} 个已安装，保留原版本和勾选";
        if (failures.Count > 0)
            throw new InvalidDataException($"{summary}，{failures.Count} 项未导入。\n" + string.Join("\n", failures));
        if (count == 0) return summary + "。";
        return summary + (NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.LoadMods")
            ? "。下次进入游戏时加载已勾选项。" : "。请在 App 设置打开「启用模组」后再开始游戏。");
    }

    // A mod's own manifest takes precedence over any ZIPs it ships as assets.
    private static List<(string Name, FileAttributes Attributes)>? CollectionItems(string path)
    {
        var items = new List<(string Name, FileAttributes Attributes)>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (entry.Name.StartsWith('.') || entry.Name == "__MACOSX") continue;
            bool directory = entry.Attributes.HasFlag(FileAttributes.Directory);
            if (!directory && entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) return null;
            if (!directory && !entry.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            items.Add((entry.Name, entry.Attributes));
        }
        if (items.Count == 0) throw new InvalidDataException("没有找到 SMAPI 的 manifest.json。请选择完整的模组包。");
        items.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        return items;
    }

    private static int Install(Library library, NSUrl url, bool folder, HashSet<string> existing)
    {
        // ForUploading gives the reader a temporary zipped snapshot of a directory on disk.
        var options = folder ? NSFileCoordinatorReadingOptions.ForUploading : NSFileCoordinatorReadingOptions.WithoutChanges;
        return Read(url, options, path =>
        {
            using var archive = File.OpenRead(path);
            var skipped = new List<StarDuo.ModLibrary.ModPackage>();
            int count = library.ImportMissing(archive, skipped).Count;
            foreach (var package in skipped) existing.Add(package.UniqueID);
            return count;
        });
    }

    private static T Read<T>(NSUrl url, NSFileCoordinatorReadingOptions options, Func<string, T> reader)
    {
        using var coordinator = new NSFileCoordinator();
        T result = default!;
        bool completed = false;
        ExceptionDispatchInfo? failure = null;
        coordinator.CoordinateRead(url, options, out var error, readable =>
        {
            try
            {
                result = reader(readable.Path ?? throw new IOException("无法读取所选项目。"));
                completed = true;
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        failure?.Throw();
        if (error is not null) throw new IOException(error.LocalizedDescription);
        return completed ? result : throw new IOException("文件提供方未返回所选项目。");
    }
}
