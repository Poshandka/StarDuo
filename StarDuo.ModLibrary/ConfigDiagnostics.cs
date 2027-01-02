using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModDiagnostics
{
    // Independent of launch recovery. Keep a failed attempt across a successful
    // retry, replacing the checkpoint for the current attempt in place.
    private sealed record ConfigStep(DateTime Started, int Build, int Selected, string Mod, string[] Fields,
        bool Exit, string Stage, int Completed, int Total, long Elapsed, long Longest, long Initial, long Peak, long Available);
    private readonly object configGate = new();
    private ConfigStep[]? configs;
    private string ConfigFile => Path.Combine(root, "config-save.json");
    private const int ConfigLimit = 4;

    private ConfigStep[] ReadConfigs()
    {
        var file = new FileInfo(ConfigFile);
        if (!file.Exists) return Array.Empty<ConfigStep>();
        if (file.LinkTarget != null || file.Length > 32768) throw new InvalidDataException();
        var rows = JsonSerializer.Deserialize<ConfigStep[]>(File.ReadAllBytes(file.FullName));
        if (rows == null || rows.Length > ConfigLimit ||
            rows.Any(r => r == null || r.Fields == null || r.Fields.Length > 12))
            throw new InvalidDataException();
        return rows;
    }

    public void RecordConfigSave(DateTime started, string mod, string[] fields, bool exit, string stage,
        int completed, int total, long elapsed, long longest, long initial, long peak, long available)
    {
        if (Current is not { } run || ConfigStage(stage) == null) return;
        int.TryParse(run.EnvironmentInfo?.Build, out int build);
        var row = new ConfigStep(started, build, run.SelectedIDs.Length, Id(mod), fields.Take(12).Select(Id).ToArray(),
            exit, stage, completed, total, elapsed, longest, initial, peak, available);
        lock (configGate)
        {
            if (configs == null)
            {
                try { configs = ReadConfigs(); }
                catch (Exception e) when (BadConfig(e)) { configs = Array.Empty<ConfigStep>(); }
            }
            configs = configs.Where(r => r.Started != started).Append(row).TakeLast(ConfigLimit).ToArray();
            try { AtomicWrite(ConfigFile, JsonSerializer.SerializeToUtf8Bytes(configs)); }
            catch (Exception e) when (BadConfig(e)) { } // a full disk mustn't interrupt the save
        }
    }

    private static bool BadConfig(Exception e) => e is IOException or InvalidDataException or JsonException
        or UnauthorizedAccessException or NotSupportedException;

    private static string? ConfigStage(string stage) => stage switch
    {
        "prepare" => "保存前检查", "write" => "调用 Mod 保存", "apply" => "应用设置",
        "refresh" => "刷新素材", "done" => "已完成", "cancel" => "界面已切换，已取消",
        "io" => "配置写入失败", "callback" => "保存或退出回调异常", "error" => "刷新异常",
        _ => null
    };

    private void DescribeConfigSaves(Action<string> line)
    {
        ConfigStep[] rows;
        try { lock (configGate) rows = configs ?? ReadConfigs(); }
        catch (Exception e) when (BadConfig(e)) { line("Mod 设置保存记录无法读取。"); return; }
        if (rows.Length == 0) return;
        line("");
        line("【最近保存 Mod 设置】内存为阶段采样，记录中断不能单独确认闪退原因。");
        static string Memory(long bytes) => bytes > 0 ? (bytes >> 20) + " MiB" : "未知";
        foreach (var row in rows)
        {
            var stage = ConfigStage(row.Stage);
            if (stage == null) continue;
            string action = row.Exit ? "保存并退出" : "保存";
            string keys = row.Fields.Length > 0 ? string.Join(", ", row.Fields.Select(Id)) : "未识别到改动";
            line($"{Utc(row.Started)} · 构建 {row.Build} · 已选 {row.Selected} 项 · {Id(row.Mod)} · {action} · {stage}");
            line($"  选项（最多 12 项） {keys} · 素材 {row.Completed}/{row.Total} · 耗时 {row.Elapsed} ms · 最长一批 {row.Longest} ms");
            line($"  进程占用 {Memory(row.Initial)} → 峰值 {Memory(row.Peak)} · 最少可用 {Memory(row.Available)}");
        }
    }
}
