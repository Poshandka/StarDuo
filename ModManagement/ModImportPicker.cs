using System.Runtime.ExceptionServices;
using System.Text.Json;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using Library = StarDuo.ModLibrary.ModLibrary;
using Duplicate = StarDuo.ModLibrary.ModImportDuplicate;

namespace StarDuo.ModManagement;

internal static class ModImportPicker
{
    internal const string Title = "导入Mod";
    internal const string NoSelection = "文件窗口已关闭，Stardew 没有收到所选模组。可先下载到本机再选，或将 ZIP 或模组文件夹粘贴到「Stardew → Mods」。";

#if STARDUO_NATIVE_UI
    [System.Runtime.InteropServices.DllImport("__Internal", EntryPoint = "starduo_watch_import_picker")]
    private static extern void WatchPicker(IntPtr picker);
#endif

    internal static void Present(UIViewController owner, Func<NSUrl[], Task> selected,
        Action<string, bool> closed)
    {
        // Some providers expose valid ZIPs as generic data. Validate their contents
        // during import and keep every selected URL accessible until that work finishes.
        var picker = new UIDocumentPickerViewController([UTTypes.Data, UTTypes.Folder], asCopy: false)
            { AllowsMultipleSelection = true, ShouldShowFileExtensions = true };
        picker.WasCancelled += (_, _) => closed("文件窗口已取消，本次没有导入模组。", false);
        picker.DidPickDocumentAtUrls += async (_, args) =>
        {
            var urls = args.Urls;
            if (urls.Length == 0) { closed(NoSelection, true); return; }
            var grants = new List<NSUrl>();
            try
            {
                foreach (var url in urls)
                    if (url.StartAccessingSecurityScopedResource()) grants.Add(url);
                if (urls.Length == 1)
                {
                    var parent = urls[0];
                    var contents = await Task.Run(() => IsDirectory(parent)
                        ? Read(parent, NSFileCoordinatorReadingOptions.WithoutChanges, CollectionItems) : null);
                    if (contents is not null)
                    {
                        // Files opens folders when tapped. A directory grant lets the player
                        // explicitly check ZIPs and folders together, including on iPad.
                        var candidates = contents.Items.Where(item => !item.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToArray();
                        if (candidates.Length == 0) throw new InvalidDataException("请选择原始模组文件夹或 ZIP。");
                        int[]? indices = candidates.Length == 1 ? [0]
                            : await ModGroupPicker.Choose(owner, picker, contents.Prefix ?? parent.LastPathComponent, candidates);
                        if (indices is null) { closed("已取消导入模组。", false); return; }
                        var children = new List<NSUrl>(indices.Length);
                        try
                        {
                            foreach (int index in indices)
                            {
                                var child = candidates[index];
                                children.Add(parent.Append(contents.Relative(child.Name), child.Attributes.HasFlag(FileAttributes.Directory))
                                    ?? throw new IOException("无法打开所选项目。"));
                            }
                            await selected(children.ToArray());
                        }
                        finally { foreach (var child in children) child.Dispose(); }
                        return;
                    }
                }
                await selected(urls);
            }
            catch (Exception error) { closed("模组导入失败。" + error.Message, true); }
            finally { foreach (var url in grants) url.StopAccessingSecurityScopedResource(); }
        };
#if STARDUO_NATIVE_UI
        WatchPicker(picker.Handle);
#endif
        owner.PresentViewController(picker, true, null);
    }

    // The caller runs this on its library worker. Each selection commits separately.
    internal static string Import(Library library, NSUrl[] urls, bool allowUpdates = false)
    {
        int count = 0;
        var existing = new List<Duplicate>();
        // A folder scan or an in-game import must never replace a running mod.
        var updated = allowUpdates ? new List<Duplicate>() : null;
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
            TryImport(url.LastPathComponent, () =>
            {
                bool folder = IsDirectory(url);
                if (!folder && string.Equals(Path.GetExtension(url.LastPathComponent), ".apk", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(StarDuo.ModLibrary.DesktopModSource.AndroidPackage);
                if (!folder && string.Equals(url.LastPathComponent, "manifest.json", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择包含 manifest.json 的整个模组文件夹。");
                var children = folder ? Read(url, NSFileCoordinatorReadingOptions.WithoutChanges, CollectionItems) : null;
                if (children is null)
                {
                    count += Install(library, url, folder, existing, updated);
                    return;
                }

                // Finish listing the parent before coordinating each child under the same grant.
                foreach (var child in children.Items)
                {
                    TryImport(child.Name, () =>
                    {
                        if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            throw new InvalidDataException("请选择原始模组文件夹或 ZIP。");
                        bool directory = child.Attributes.HasFlag(FileAttributes.Directory);
                        using var item = url.Append(children.Relative(child.Name), directory) ?? throw new IOException("无法打开所选项目。");
                        count += Install(library, item, directory, existing, updated);
                    });
                }
            });
        }
        int changed = updated?.Count ?? 0;
        string summary = $"新增 {count - changed} 项";
        if (changed > 0) summary += $" · 更新 {changed} 项";
        if (existing.Count > 0) summary += $" · 跳过 {existing.Count} 项";
        var details = new List<string>();
        if (updated is not null) details.AddRange(updated.Select(item => item.UpdateLabel));
        foreach (var item in existing.OrderBy(item => item.SameVersion))
            details.Add(allowUpdates ? item.SkipLabel : item.ToString());
        if (details.Count > 5)
            details = [.. details.Take(5), $"另有 {details.Count - 5} 项。"];
        if (changed > 0) details.Add("沿用原有勾选和 config.json，依赖与冲突仍会联动。");
        if (!allowUpdates && existing.Any(item => !item.SameVersion))
            details.Add("要更新已装模组，请在启动游戏前打开「Mod管理」，点「导入/更新」。");
        if (count != 0)
            details.Add(NSUserDefaults.StandardUserDefaults.BoolForKey("StarDuo.LoadMods")
                ? "下次启动游戏时加载已勾选项。" : "请先在设置中打开「启用模组」。");
        if (failures.Count > 0)
            throw new InvalidDataException($"{summary} · 失败 {failures.Count} 项\n" + string.Join("\n", failures.Concat(details)));
        return string.Join("\n", new[] { summary }.Concat(details));
    }

    private static bool IsDirectory(NSUrl url) => Read(url, NSFileCoordinatorReadingOptions.WithoutChanges, path =>
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("请选择原始模组文件夹或 ZIP。");
        return attributes.HasFlag(FileAttributes.Directory);
    });

    private sealed record Collection(string? Prefix, List<(string Name, FileAttributes Attributes)> Items)
    {
        public string Relative(string name) => Prefix == null ? name : Prefix + "/" + name;
    }

    // A mod's own manifest takes precedence over any ZIPs it ships as assets.
    private static Collection? CollectionItems(string path)
    {
        string? prefix = StarDuo.ModLibrary.DesktopModSource.FolderPrefix(path);
        if (prefix != null) path = Path.Combine(path, prefix);
        var items = new List<(string Name, FileAttributes Attributes)>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (entry.Name.StartsWith('.') || entry.Name == "__MACOSX") continue;
            bool directory = entry.Attributes.HasFlag(FileAttributes.Directory);
            if (!directory && entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                if (prefix != null) throw new InvalidDataException("请选择包含 manifest.json 的单个模组目录。");
                return null;
            }
            if (!directory && !entry.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            items.Add((entry.Name, entry.Attributes));
        }
        if (items.Count == 0) throw new InvalidDataException("没有找到 SMAPI 的 manifest.json。请选择完整的模组包。");
        items.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        return new Collection(prefix, items);
    }

    private static int Install(Library library, NSUrl url, bool folder, List<Duplicate> existing, List<Duplicate>? updated)
    {
        // ForUploading gives the reader a temporary zipped snapshot of a directory on disk.
        var options = folder ? NSFileCoordinatorReadingOptions.ForUploading : NSFileCoordinatorReadingOptions.WithoutChanges;
        return Read(url, options, path =>
        {
            using var archive = File.OpenRead(path);
            var skipped = new List<Duplicate>();
            int count = updated is null
                ? library.ImportMissingWithDetails(archive, skipped).Count
                : library.ImportOrUpdate(archive, skipped, updated).Count;
            existing.AddRange(skipped);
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
        if (error is not null) throw new IOException($"文件提供方读取失败。{error.LocalizedDescription}（{error.Domain} {error.Code}）");
        return completed ? result : throw new IOException("文件提供方未返回所选项目。");
    }
}
