using System.Diagnostics;
using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModDiagnostics
{
    private sealed record FarmStep(string Name, long Elapsed, long? Resident, long? Available);
    public sealed record RefreshStats(long DurationMs, long PatcherMs, long SeasonsMs, int Editors, int Uploads, int Waits, int Windows = 1);
    private sealed record FarmRecord(int Format, DateTime Started, string Build, int Selected, FarmStep[] Steps, RefreshStats? Refresh = null);
    // A second window is only meaningful between first save and first draw.
    public bool AwaitingFarmReady => Volatile.Read(ref creating)?.Refresh is { Windows: 1 };
    public void FinishRefresh(RefreshStats stats)
    {
        lock (creationGate)
        {
            // The next terminal checkpoint writes the aggregate, never one file per editor.
            if (creating is not { } farm || !farm.Steps.Any(s => s.Name == "refresh")) return;
            if (farm.Refresh is { } first)
            {
                if (first.Windows != 1) return;
                stats = new(first.DurationMs + stats.DurationMs, first.PatcherMs + stats.PatcherMs,
                    first.SeasonsMs + stats.SeasonsMs, first.Editors + stats.Editors,
                    first.Uploads + stats.Uploads, first.Waits + stats.Waits, 2);
            }
            Volatile.Write(ref creating, farm with { Refresh = stats });
        }
    }
    private readonly object creationGate = new();
    private FarmRecord? creating;
    private readonly Stopwatch creationTimer = new();
    private string CreationFile => Path.Combine(root, "farm-creation.json");
    public bool CreatingFarm => Volatile.Read(ref creating) != null;

    // Synchronous, tiny, atomic checkpoints at lifecycle boundaries only. A
    // terminated process cannot flush a queued final write on the next frame.
    // This file never arms startup recovery or changes the selected Mods.
    public bool RecordCreation(string step, long? resident = null, long? available = null)
    {
        lock (creationGate)
        {
            if (step is "confirm" or "intro")
            {
                creationTimer.Restart();
                var launch = Current;
                creating = new(1, DateTime.UtcNow, launch?.EnvironmentInfo?.Build ?? "",
                    launch?.SelectedIDs.Length ?? 0, Array.Empty<FarmStep>());
            }
            else if (creating == null || step is not ("maps" or "day" or "save" or "refresh" or "warning" or "world" or "oom" or "failed" or "title")
                     || creating.Steps.Any(s => s.Name == step)) return false;
            var record = creating;
            if (step == "refresh" && !record.Steps.Any(s => s.Name == "save")) return false;
            if (step == "world" && !record.Steps.Any(s => s.Name is "maps" or "save")) return false;
            var entry = new FarmStep(step, creationTimer.ElapsedMilliseconds, resident, available);
            record = record with { Steps = record.Steps.Append(entry).ToArray() };
            Volatile.Write(ref creating, step is "world" or "oom" or "failed" or "title" ? null : record);
            try { AtomicWrite(CreationFile, JsonSerializer.SerializeToUtf8Bytes(record)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            { PersistenceError = "创建角色记录写入失败"; }
            return true;
        }
    }

    private void DescribeCreation(Action<string> line)
    {
        try
        {
            var file = new FileInfo(CreationFile);
            if (!file.Exists) return;
            if (file.Length > 8192) throw new InvalidDataException();
            var farm = JsonSerializer.Deserialize<FarmRecord>(File.ReadAllBytes(file.FullName));
            if (farm is not { Format: 1, Steps.Length: > 0 and <= 10 } ||
                farm.Steps.Any(s => s is null)) throw new InvalidDataException();
            line($"最近一次创建角色 · {Utc(farm.Started)} · 构建 {Number(farm.Build)} · 已选 {farm.Selected} 项");
            foreach (var step in farm.Steps)
            {
                string name = step.Name switch
                {
                    "confirm" => "已确认角色（跳过开场）", "intro" => "已确认角色（播放开场）",
                    "maps" => "开始加载农场地图", "day" => "开始初始化第一天", "save" => "开始首次保存",
                    "refresh" => "首次保存后开始刷新", "warning" => "收到系统内存警告", "world" => "已绘制农场画面",
                    "oom" => "捕获内存不足异常", "failed" => "收到游戏错误", "title" => "已返回标题", _ => "未知步骤"
                };
                line($"  +{step.Elapsed} ms  {name}" +
                    (step.Resident > 0 ? $" · 驻留 {step.Resident} MiB" : "") +
                    (step.Available > 0 ? $" · 可用 {step.Available} MiB" : ""));
            }
            if (farm.Refresh is { } stats)
            {
                line($"  首日事件 {stats.DurationMs} ms（{stats.Windows} 段） · Content Patcher {stats.PatcherMs} ms · Gradual Seasons {stats.SeasonsMs} ms");
                line($"  贴图编辑 {stats.Editors} 次 · 区域上传 {stats.Uploads} 次 · 显式同步 {stats.Waits} 次");
            }
            if (farm.Steps[^1].Name is not ("world" or "title" or "oom" or "failed"))
                line("尚未记录进入农场。可能仍在加载、已退出或发生中断，仅凭最后一步无法确定原因。");
            line("");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or NotSupportedException)
        { line("创建角色记录无法读取，其他报告仍可查看。"); }
    }
}
