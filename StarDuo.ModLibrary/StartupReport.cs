using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StarDuo.ModLibrary;

public sealed record LaunchEnvironment(string Version, string Build, string SystemVersion,
    string Runtime, string Profile, bool LoadMods)
{
    public string? Hardware { get; init; }
    public string[]? InvalidBundles { get; init; }
}
public sealed record LaunchSample(string Step, long HostMilliseconds, long? ResidentMiB, string Thermal)
{
    public string? AssemblyVersion { get; init; }
}

public sealed record LaunchWork(string Stage, string Id, long StartedMs, long DurationMs = 0);

public sealed record LaunchStall(LaunchWork Work, ulong[] Frames, bool Recovered);

public sealed partial class ModDiagnostics
{
    public const int StartupWaitSeconds = 30;

    // Called from a worker. A late sample must not be attributed to the next
    // Mod or another launch. One bounded snapshot survives recovery or a kill.
    public void NoteStall(string run, LaunchWork? expected, long elapsedMs, ulong[] frames)
    {
        if (elapsedMs < StartupWaitSeconds * 1000) return;
        lock (ioGate)
        {
            if (launchSuspended) return;
            lock (gate)
            {
                if (current is not { Healthy: false, Phase: not "failed" } record || record.RunID != run ||
                    !ReferenceEquals(record.ActiveWork, expected)) return;
                var work = expected ?? new LaunchWork(record.ModsReady ? "display" : "startup", "", 0);
                var stall = new LaunchStall(work with { DurationMs = elapsedMs },
                    frames.Where(f => (f >> 32) is >= 1 and <= 7).Take(16).ToArray(), false);
                Volatile.Write(ref current, record with { Stall = stall });
            }
            Persist();
        }
    }

    private static LaunchStall? Resumed(LaunchStall? stall) =>
        stall is { Recovered: false } ? stall with { Recovered = true } : stall;

    private static string? DescribeFrame(ulong frame)
    {
        string? image = (frame >> 32) switch {
            1 => "PcCoreHost", 2 => "Mono", 3 => "kernel", 4 => "pthread",
            5 => "dispatch", 6 => "CoreFoundation", 7 => "UIKitCore", _ => null
        };
        return image == null ? null : $"{image}+{(uint)frame:x}";
    }

    // Only at SMAPI startup boundaries. Never retain a mod instance, its
    // delegate, or an unbounded series of samples. Pending writes coalesce.
    public void NoteStartupWork(LaunchWork work, long? elapsedMs, long? headroomMiB)
    {
        lock (gate)
        {
            if (current is not { Healthy: false, Phase: not "failed" } record) return;
            if (elapsedMs.HasValue && !ReferenceEquals(record.ActiveWork, work)) return;
            var slow = record.SlowestWork;
            if (elapsedMs is long ms && ms > (slow?.DurationMs ?? 0))
                slow = work with { DurationMs = ms };
            long? low = record.MinimumHeadroomMiB;
            if (headroomMiB is >= 0 && (low == null || headroomMiB < low)) low = headroomMiB;
            Volatile.Write(ref current, record with {
                ActiveWork = elapsedMs.HasValue ? null : work, Stall = Resumed(record.Stall),
                SlowestWork = slow, MinimumHeadroomMiB = low
            });
        }
        // Assembly/Entry transitions already publish host notifications.
        // GameLaunched callbacks can run for seconds before the first draw.
        if (work.Stage == "launched") QueueWrite();
    }

    // Checkpoints belong to the same launch as the Mod list, not to the next
    // process which happens to export it. Never sample on periodic draws.
    public void NoteLaunchSample(LaunchSample sample)
    {
        lock (gate)
        {
            if (current is not { Healthy: false, Phase: not "failed" } record) return;
            var samples = record.Samples ?? Array.Empty<LaunchSample>();
            if (samples.Length >= 8 || samples.Any(s => s.Step == sample.Step)) return;
            Volatile.Write(ref current, record with { Samples = samples.Append(sample).ToArray() });
        }
        QueueWrite();
    }

    /// <summary>Read-only export. No arbitrary log lines, paths, exception messages or run identifiers.</summary>
    public string ExportStartupReport(string appVersion, string build, string systemVersion, string deviceModel,
        string? startupError = null)
    {
        var now = Current;
        var latest = now ?? Previous;
        var issue = now?.Phase == "failed" ? now
            : PreviousIncomplete && Previous != null ? Previous : LastFailure;
        const int limit = 64 * 1024;
        var text = new StringBuilder();
        bool truncated = false;
        void Line(string value)
        {
            if (truncated) return;
            if (text.Length + value.Length + 64 > limit)
            {
                truncated = true;
                text.AppendLine("〔报告达到长度上限，后续条目已省略〕");
                return;
            }
            text.AppendLine(value);
        }
        Line("StarDuo 启动报告 · v1");
        Line($"导出于 {Utc(DateTime.UtcNow)}");
        string device = deviceModel is "iPhone" or "iPad" ? deviceModel : "设备";
        Line($"导出环境  {device} · 系统 {Number(systemVersion)} · {Number(appVersion)} ({Number(build)})");
        DescribeSystemFacts(Line);
        DescribeConfigSaves(Line);
        DescribeTravel(Line);
        DescribeCreation(Line);
        if (ReadError != null) Line("部分诊断记录无法读取，以下信息可能不完整。");
        if (PersistenceError != null) Line("启动记录写入异常，磁盘记录可能滞后。");
        if (PreviousIncomplete && Previous == null) Line("上次启动未完成，缺少可读的中断记录。");
        if (!string.IsNullOrWhiteSpace(startupError)) Line("恢复页错误类别  " + ErrorClue(startupError));
        if (issue != null)
            Describe(issue, issue == now ? "本次启动失败" :
                PreviousIncomplete && issue == Previous ? "上次启动未完成" : "历史中断或失败");
        if (latest != null && latest.RunID != issue?.RunID)
            Describe(latest, now != null ? "本次启动" : "最近一次启动记录");
        if (issue == null && latest == null) Line("暂无可用的启动记录。请在问题重现后重新导出。");
        return text.ToString();

        void Describe(ModLaunchRecord record, string title)
        {
            Line("");
            Line($"【{title}】{Utc(record.StartedUtc)}");
            if (record.EnvironmentInfo is { } info)
            {
                var runtime = info.Runtime is "portable-interpreter" or "precompiled-game" ? info.Runtime : "?";
                var profile = info.Profile is "game" or "bcl" or "all" ? info.Profile : "?";
                if (info.Hardware is { Length: <= 32 } product && Regex.IsMatch(product, @"\A(?:Simulator )?i(?:Phone|Pad)[0-9]{1,3},[0-9]{1,3}\z"))
                    Line("设备型号  " + product);
                if (info.InvalidBundles is { Length: > 0 } invalid)
                {
                    Line($"随包模组导入失败 {invalid.Length} 项。其他模组继续准备，请检查原始 ZIP 和清单。");
                    foreach (var id in invalid.Take(20)) Line("  " + Id(id ?? ""));
                }
                Line($"当时版本  {Number(info.Version)} ({Number(info.Build)}) · 系统 {Number(info.SystemVersion)}");
                Line($"{runtime} / {profile} · {(info.LoadMods ? "SMAPI" : "原版")}");
            }
            else Line("当时版本未记录，请勿以导出版本推断。");
            Line(record.SafeMode ? "恢复启动 · 未加载用户模组" : "普通启动");
            string phase = record.Phase switch
            {
                "preparing" => "准备游戏与模组", "loading-mods" => "加载模组",
                "waiting-for-title" => "等待游戏画面", "failed" => "启动失败",
                "ready" when record.Healthy => "已进入游戏画面（只确认启动，创建角色另记）", _ => "未知"
            };
            Line($"最后阶段  {phase} · 加载器就绪信号{(record.ModsReady ? "已收到" : "未记录")}");
            if (record.Error.Length > 0) Line("启动异常  " + ErrorClue(record.Error));
            else if (!record.Healthy && record == issue) Line("未记录导致中断的异常，原因未确认。");
            if (record.CurrentMod.Length > 0)
                Line("最后正在初始化  " + Id(record.CurrentMod) + "（不能据此判定原因）");
            Line(record.StartupMemoryWarning ? "收到系统内存警告，不能单独据此判定原因。" : "未记录系统内存警告。");
            string Stage(string name) => name switch
            {
                "assembly" => "加载组件", "entry" => "初始化", "launched" => "首帧前回调",
                "startup" => "准备游戏", "display" => "等待游戏画面", _ => "未知阶段"
            };
            if (record.ActiveWork is { } active)
                Line($"最近记录的启动步骤  {Stage(active.Stage)} · {Id(active.Id)}（不能据此认定原因）");
            if (record.Stall is { Work: { } slowStep } stall)
            {
                string item = string.IsNullOrEmpty(slowStep.Id) ? "" : " · " + Id(slowStep.Id);
                string recovery = stall.Recovered || record.Healthy ? "之后已推进" : "未记录后续进展";
                Line($"启动等待采样  {Stage(slowStep.Stage)}{item} · 已等待 {slowStep.DurationMs / 1000} 秒 · {recovery}（不能据此判定原因）");
                var frames = (stall.Frames ?? Array.Empty<ulong>()).Take(16).Select(DescribeFrame).Where(f => f != null).ToArray();
                if (frames.Length > 0) Line("主线程原生调用栈（模块内偏移）  " + string.Join(" ← ", frames));
            }
            if (record.SlowestWork is { } slow)
                Line($"已完成步骤中耗时最长  {Stage(slow.Stage)} · {Id(slow.Id)} · {slow.DurationMs} ms");
            if (record.MinimumHeadroomMiB is >= 0)
                Line($"启动节点可用内存最低采样  {record.MinimumHeadroomMiB} MiB（不代表退出原因）");
            if (record.Samples is { Length: > 0 } samples)
            {
                Line("启动节点 · 宿主启动后毫秒 / 驻留内存 MiB / 系统热状态");
                foreach (var sample in samples.Take(8))
                {
                    if (sample == null) continue;
                    var step = sample.Step switch
                    {
                        "before-activation" => "准备启用Mod", "game-assembly-loaded" => "游戏程序集已加载",
                        "smapi-constructed" => "SMAPI 已构造", "mods-ready" => "模组准备完成", "game-constructed" => "游戏已构造",
                        "async-game-started" => "已请求游戏循环", "first-draw" => "首次绘制回调", _ => null
                    };
                    if (step == null) continue;
                    if (sample.AssemblyVersion != null) step += " " + Number(sample.AssemblyVersion);
                    var heat = sample.Thermal is "Nominal" or "Fair" or "Serious" or "Critical" ? sample.Thermal : "?";
                    Line($"{step}  {sample.HostMilliseconds} / {sample.ResidentMiB?.ToString(CultureInfo.InvariantCulture) ?? "?"} / {heat}");
                }
            }
            var mods = record.Mods;
            Line($"勾选 {record.SelectedIDs.Length} · 已加载 {mods.Count(m => m.State == "loaded")} · 已注册内容包 {mods.Count(m => m.State == "content-pack")} · 失败 {mods.Count(Failed)}");
            int skipped = mods.Count(m => m.State == "skipped");
            if (skipped > 0) Line($"启动前跳过 {skipped} 项，保留原勾选。");
            Line("内容包注册不代表内容已验证，单项报错不一定导致中断。");
            if (mods.Length > 0 || record.SelectedIDs.Length > 0)
                Line("模组状态 · ID / 版本（* 表示当时勾选）");
            var remaining = new HashSet<string>(record.SelectedIDs, StringComparer.OrdinalIgnoreCase);
            foreach (var mod in mods.OrderByDescending(m => Failed(m) ? 3 : m.State == "skipped" ? 2 : m.LastError.Length > 0 ? 1 : 0))
            {
                if (truncated) return;
                string state = mod.State switch
                {
                    "found" => "已发现", "assembly-loaded" => "程序集已加载", "initializing" => "初始化中",
                    "loaded" => "已加载", "content-pack" => "已注册", "failed" => "加载失败",
                    "skipped" => mod.Reason == "Trial" ? "排查跳过" : "不兼容跳过",
                    "entry-failed" => "初始化失败", "api-failed" => "接口失败", _ => "未确认"
                };
                Line($"{(remaining.Remove(mod.UniqueID) ? "*" : "-")} {state}  {Id(mod.UniqueID)} / {Number(mod.Version)}");
                if (mod is { State: "skipped", Reason: "TMXL" })
                    Line("  " + (mod.UniqueID.Equals("Platonymous.TMXLoader", StringComparison.OrdinalIgnoreCase)
                        ? ModLibrary.TmxlHint : ModLibrary.TmxlDependency));
                if (Failed(mod)) Line("  " + FailureClue(mod));
                if (mod.LastError.Length > 0 && mod.LastError != mod.Details)
                    Line("  错误记录  " + ErrorClue(mod.LastError));
            }
            foreach (var id in remaining)
            {
                if (truncated) break;
                Line("* 无加载记录  " + Id(id));
            }
        }
    }

    private static bool Failed(ModLoadResult m) => m.State is "failed" or "entry-failed" or "api-failed";
    private static string Utc(DateTime time) => time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
    private static string Number(string? s) => s is { Length: > 0 and <= 48 } &&
        Regex.IsMatch(s, @"\A[0-9][0-9A-Za-z.+_-]*\z") ? s : "?";
    private static string Id(string? s) => s is { Length: > 0 and <= 128 } &&
        Regex.IsMatch(s, @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]*\z") && s.Any(char.IsLetter) && !s.Contains("..")
        ? s : "[标识已隐藏]";

    private static string FailureClue(ModLoadResult mod)
    {
        if (mod.Reason == "Incompatible" && ModLibrary.BlockedTmxl(mod.UniqueID, mod.Version))
            return ModLibrary.TmxlHint;
        if (mod.Reason == "MissingDependencies")
        {
            // SMAPI puts the missing UniqueIDs inside parentheses. Do not copy the message.
            var details = mod.Details;
            int start = details.IndexOf('(');
            int end = start < 0 ? -1 : details.IndexOf(')', start);
            if (end > start + 1 && end - start <= 512)
                return "缺少依赖  " + string.Join(", ", details[(start + 1)..end].Split(',').Select(x => Id(x.Trim())));
            return "缺少依赖";
        }
        return mod.Reason switch
        {
            "Incompatible" => "版本不兼容", "InvalidManifest" => "清单无效", "Duplicate" => "重复模组",
            "Obsolete" => "已过时", "XnbMod" => "XNB 替换包", "Malicious" => "加载器拒绝",
            _ => ErrorClue(mod.Details)
        };
    }

    // Diagnostics can contain full paths, save names, credentials and messages
    // from third-party code. Emit known categories only, never redact by blacklist.
    private static string ErrorClue(string error)
    {
        string category = ErrorCategory(error);
        // Only recognized host / game method names, never arguments, source
        // locations, or arbitrary messages supplied by a content pack.
        string prefix = error.Length <= 8192 ? error : error[..8192];
        var frame = Regex.Match(prefix,
            @"(?:^|\n)[ \t]*at ((?:StardewValley|StardewModdingAPI|Microsoft\.Xna\.Framework|StarDuo)\.[A-Za-z0-9_.+]{1,160}) *\(");
        return frame.Success ? category + " · " + frame.Groups[1].Value : category;
    }

    private static string ErrorCategory(string error)
    {
        if (error.Contains("has no prepared managed entry point", StringComparison.OrdinalIgnoreCase))
            return (error.Contains("PlatformNotSupportedException", StringComparison.Ordinal) ? "PlatformNotSupportedException · " : "") +
                "缺少预编译方法入口" +
                (error.Contains("GenericModConfigMenu.Framework.ModConfig.get_", StringComparison.Ordinal)
                    ? " · GenericModConfigMenu.Framework.ModConfig" : "");
        if (error.Contains("SMAPI exited with code", StringComparison.Ordinal)) return "SMAPI 异常退出";
        string[] types = { "OutOfMemoryException", "PlatformNotSupportedException", "FileNotFoundException",
            "FileLoadException", "DirectoryNotFoundException", "MissingMethodException", "MissingFieldException",
            "TypeLoadException", "BadImageFormatException", "DllNotFoundException", "EntryPointNotFoundException",
            "UnauthorizedAccessException", "IOException", "InvalidDataException", "JsonException", "JsonReaderException",
            "ContentLoadException", "HarmonyException", "InvalidProgramException", "NullReferenceException",
            "ArgumentException", "InvalidOperationException", "NotSupportedException", "TimeoutException" };
        return types.FirstOrDefault(t => error.Contains(t, StringComparison.Ordinal)) ?? "未识别（原始消息已省略）";
    }
}
