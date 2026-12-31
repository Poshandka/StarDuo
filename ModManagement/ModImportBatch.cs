using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Foundation;
using Duplicate = StarDuo.ModLibrary.ModImportDuplicate;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

// One serial writer. Only the immutable progress snapshot is read from UIKit.
internal sealed class ModImportBatch(ModInput[] selection, bool allowUpdates, CancellationToken cancel)
{
    internal sealed record Status(string Stage, string Name, int Done, int Total, int Failed, long Started);
    internal volatile Status Current = new("准备导入", selection.FirstOrDefault()?.Name ?? "", 0, selection.Length, 0, Stopwatch.GetTimestamp());
    private readonly List<ModInput> inputs = [.. selection];
    private readonly List<ModInput> failed = [];
    private readonly List<string> reasons = [];
    private readonly List<Duplicate> existing = [];
    private readonly List<Duplicate>? updated = allowUpdates ? [] : null;
    private readonly StringBuilder report = new();
    private int cursor, count;
    private bool scanned;
    private bool folder;
    internal string? Result { get; private set; }
    internal ModInput[] Pending => [.. failed, .. inputs.Skip(cursor)];
    internal bool HasFailures => failed.Count != 0;

    private void Show(string stage) => Current = new(stage, inputs[cursor].Name, cursor, inputs.Count,
        failed.Count, Stopwatch.GetTimestamp());

    // A single collection needs explicit selection. Do this before locking the
    // library so a blocked folder can be cancelled before we even have a file list.
    internal ModInput[]? InspectSingle()
    {
        try
        {
            var children = Inspect(inputs[0]);
            scanned = children == null;
            return children;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) when (Recoverable(ex)) { Fail(ex); cursor++; }
        Finish();
        return null;
    }

    internal void Import(Library library)
    {
        while (cursor < inputs.Count && !cancel.IsCancellationRequested)
        {
            var input = inputs[cursor];
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (!scanned && Inspect(input) is { } children)
                {
                    inputs.RemoveAt(cursor);
                    inputs.InsertRange(cursor, children);
                    continue;
                }
                scanned = false;
                if (!folder && string.Equals(Path.GetExtension(input.Name), ".apk", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(StarDuo.ModLibrary.DesktopModSource.AndroidPackage);
                if (!folder && string.Equals(input.Name, "manifest.json", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择包含 manifest.json 的整个模组文件夹。");
                Show("读取文件");
                using var archive = ModFileAccess.Snapshot(input, folder, cancel);
                cancel.ThrowIfCancellationRequested();
                Show("校验并导入");
                var skipped = new List<Duplicate>();
                int installed = updated is null
                    ? library.ImportMissingWithDetails(archive, skipped, cancel).Count
                    : library.ImportOrUpdate(archive, skipped, updated, cancel).Count;
                count += installed;
                existing.AddRange(skipped);
                Log($"导入 {installed} · 跳过 {skipped.Count}", start);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
            catch (Exception ex) when (Recoverable(ex)) { Fail(ex); }
            cursor++;
        }
        Finish();
    }

    private ModInput[]? Inspect(ModInput input)
    {
        Show("读取目录或文件信息");
        var description = ModFileAccess.Read(input, cancel, (path, stop) =>
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("请选择原始模组文件夹或 ZIP。");
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            return (directory, children: directory && input.Relative == null ? CollectionItems(input, path, stop) : null);
        });
        folder = description.directory;
        return description.children;
    }

    private static ModInput[]? CollectionItems(ModInput input, string path, CancellationTokenSource stop)
    {
        string? prefix = StarDuo.ModLibrary.DesktopModSource.FolderPrefix(path);
        if (prefix != null) path = Path.Combine(path, prefix);
        var items = new List<ModInput>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            ModFileAccess.Progress(stop);
            if (entry.Name.StartsWith('.') || entry.Name == "__MACOSX") continue;
            bool directory = entry.Attributes.HasFlag(FileAttributes.Directory);
            // A mod's own manifest takes precedence over any ZIPs it ships as assets.
            if (!directory && entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                if (prefix != null) throw new InvalidDataException("请选择包含 manifest.json 的单个模组目录。");
                return null;
            }
            if (!directory && !entry.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            items.Add(new(input.Root, prefix == null ? entry.Name : prefix + "/" + entry.Name, directory));
        }
        if (items.Count == 0) throw new InvalidDataException("没有找到 SMAPI 的 manifest.json。请选择完整的模组包。");
        return items.OrderBy(item => item.Name, StringComparer.Ordinal).ToArray();
    }

    private static bool Recoverable(Exception ex) => ex is JsonException or IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or TimeoutException
        or ArgumentException or NSErrorException;

    private void Fail(Exception ex)
    {
        failed.Add(inputs[cursor]);
        var message = ex switch
        {
            JsonException json => "清单 JSON 格式有误" + (json.LineNumber is { } n ? $"，请检查第 {n + 1} 行。" : "。"),
            TimeoutException => ex.Message,
            IOException or UnauthorizedAccessException or NSErrorException => "读取或写入失败，请检查授权、本机下载和可用空间。",
            _ => ex.Message
        };
        reasons.Add($"「{Current.Name}」{Current.Stage} · {message}");
        // Never put provider paths, manifest values, stack traces or configuration into the shareable report.
        Log(Current.Stage + " · " + (ex is TimeoutException ? "读取超时" : ex.GetType().Name), Current.Started);
    }

    private void Log(string outcome, long start)
    {
        string name = Current.Name.ReplaceLineEndings(" ").Replace('\t', ' ');
        report.AppendLine($"{cursor + 1}\t{name}\t{outcome}\t{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
    }

    private void Finish()
    {
        int remaining = inputs.Count - cursor;
        if (remaining > 0) Log(Current.Stage + " · 已取消", Current.Started);
        Current = new("刷新模组列表", "", cursor, inputs.Count, failed.Count, Stopwatch.GetTimestamp());
        Result = Summary(remaining);
    }

    internal const string ReportName = "Mod导入诊断.txt";
    // Keep the failure context when retrying. Bound history in memory and never
    // re-read an editable file from Documents as a trusted previous report.
    internal string Diagnostic(string? previous)
    {
        const int limit = 256 * 1024;
        var text = $"Stardew {NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString")} " +
            $"({NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion")}) · {DateTimeOffset.Now:O}\n" +
            $"{Result?.Split('\n')[0]} · 无进度超时阈值 {ModFileAccess.IdleSeconds} 秒\n序号\t文件名\t结果\t耗时\n{report}";
        if (previous != null) text += "\n── 上次导入 ──\n" + previous;
        if (text.Length <= limit) return text;
        int end = text.LastIndexOf('\n', limit);
        return text[..Math.Max(0, end)] + "\n记录过长，已截断。\n";
    }

    internal static bool SaveReport(string text)
    {
        var root = AppContext.GetData("StarDuo.IsolatedReports") as string
            ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var temp = Path.Combine(root, ".mod-report-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, Path.Combine(root, ReportName), overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private string Summary(int remaining)
    {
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
                ? "下次启动游戏时加载已勾选项。" : "请先在设置中打开「启用Mod」。");
        if (failed.Count > 0) summary += $" · 失败 {failed.Count} 项";
        if (remaining > 0) summary = $"已取消 · {summary} · 未处理 {remaining} 项";
        if (reasons.Count > 3) details.Insert(0, $"另有 {reasons.Count - 3} 项失败。");
        return string.Join("\n", new[] { summary }.Concat(reasons.Take(3)).Concat(details));
    }
}
