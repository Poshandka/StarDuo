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

    internal static UIDocumentPickerViewController Create() =>
        new([UTTypes.Zip, UTTypes.Folder], asCopy: false) { AllowsMultipleSelection = true };

    // The caller runs this on its library worker. Each selection commits separately.
    internal static string Import(Library library, NSUrl[] urls)
    {
        int count = 0;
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
                    bool folder = url.HasDirectoryPath || !string.Equals(url.PathExtension, "zip", StringComparison.OrdinalIgnoreCase);
                    var children = folder ? Read(url, NSFileCoordinatorReadingOptions.WithoutChanges, CollectionItems) : null;
                    if (children is null)
                    {
                        count += Install(library, url, folder);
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
                            count += Install(library, item, directory);
                        });
                    }
                });
            }
            finally { if (access) url.StopAccessingSecurityScopedResource(); }
        }
        if (failures.Count > 0)
            throw new InvalidDataException($"已导入 {count} 个模组，{failures.Count} 项未导入。\n" + string.Join("\n", failures));
        return $"已导入 {count} 个模组，重启游戏后生效";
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

    private static int Install(Library library, NSUrl url, bool folder)
    {
        // ForUploading gives the reader a temporary zipped snapshot of a directory on disk.
        var options = folder ? NSFileCoordinatorReadingOptions.ForUploading : NSFileCoordinatorReadingOptions.WithoutChanges;
        return Read(url, options, path =>
        {
            using var archive = File.OpenRead(path);
            return library.ImportZip(archive).Count;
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
