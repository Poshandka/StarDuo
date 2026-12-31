using System.Text.Json;

namespace StarDuo.ModLibrary;

// Only numeric facts from Apple's own callbacks. Never keep call stacks,
// raw reports, process lists, file paths, or user-provided incident text.
public sealed partial class ModDiagnostics
{
    private sealed record CrashWindow(DateTime Start, DateTime End, int Count, int? Signal, int? Exception);
    private sealed record ExitWindow(DateTime Start, DateTime End, long ForegroundLimit, long BackgroundLimit,
        long BackgroundPressure, long ForegroundWatchdog, long BackgroundWatchdog);
    private sealed record SystemFacts(CrashWindow? Crash, ExitWindow? Exits);
    private static readonly object systemGate = new();
    private string SystemPath => Path.Combine(root, "system-exits.json");

    private SystemFacts ReadSystemFacts()
    {
        var file = new FileInfo(SystemPath);
        if (!file.Exists || file.Length > 2048 || file.LinkTarget != null) return new(null, null);
        return JsonSerializer.Deserialize<SystemFacts>(File.ReadAllBytes(file.FullName)) ?? new(null, null);
    }

    public void NoteSystemCrash(DateTime start, DateTime end, int count, int? signal, int? exception)
    {
        if (count > 0 && start <= end)
            StoreSystemFacts(new(start, end, count, signal, exception), null);
    }

    public void NoteSystemExits(DateTime start, DateTime end, long foregroundLimit, long backgroundLimit,
        long backgroundPressure, long foregroundWatchdog, long backgroundWatchdog)
    {
        if (start <= end && foregroundLimit >= 0 && backgroundLimit >= 0 && backgroundPressure >= 0 &&
            foregroundWatchdog >= 0 && backgroundWatchdog >= 0)
            StoreSystemFacts(null, new(start, end, foregroundLimit, backgroundLimit,
                backgroundPressure, foregroundWatchdog, backgroundWatchdog));
    }

    // Delivery can be delayed, repeated, out of order, or on a background queue.
    private void StoreSystemFacts(CrashWindow? crash, ExitWindow? exits)
    {
        lock (systemGate)
        {
            try
            {
                SystemFacts prior;
                try { prior = ReadSystemFacts(); }
                catch (JsonException) { prior = new(null, null); }
                if (crash != null && (prior.Crash == null || crash.End >= prior.Crash.End))
                    prior = prior with { Crash = crash };
                else if (exits != null && (prior.Exits == null || exits.End >= prior.Exits.End))
                    prior = prior with { Exits = exits };
                else return;
                AtomicWrite(SystemPath, JsonSerializer.SerializeToUtf8Bytes(prior));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
    }

    private void DescribeSystemFacts(Action<string> line)
    {
        try
        {
            SystemFacts facts;
            lock (systemGate) facts = ReadSystemFacts();
            if (facts.Crash == null && facts.Exits == null) return;
            line("");
            line("【iOS 自动诊断 · MetricKit】以下是本应用收到的系统记录，统计时段可能覆盖多次运行。");
            if (facts.Crash is { } crash)
            {
                line($"  {Utc(crash.Start)} 至 {Utc(crash.End)} · 崩溃诊断 {crash.Count} 条");
                if (crash.Count == 1)
                {
                    if (crash.Signal is int signal) line($"  信号 {signal}");
                    if (crash.Exception is int type) line($"  异常类型 {type}");
                }
            }
            if (facts.Exits is { } exits)
            {
                line($"  {Utc(exits.Start)} 至 {Utc(exits.End)} · 退出统计");
                line($"  内存超限 · 前台 {exits.ForegroundLimit} 次 · 后台 {exits.BackgroundLimit} 次 · 后台内存压力 {exits.BackgroundPressure} 次");
                line($"  无响应超时 · 前台 {exits.ForegroundWatchdog} 次 · 后台 {exits.BackgroundWatchdog} 次");
            }
            line("请按时间核对，汇总次数无法确定某一次退出原因。");
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        { line("系统诊断摘要暂不可用。"); }
    }
}
