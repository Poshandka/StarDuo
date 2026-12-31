using System.Text.Json;
using StarDuo.ModLibrary;

internal static class StartupReportChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        const string secret = "/Users/secret/Farm_123/save.xml?token=private@mail.test";
        string Export(ModDiagnostics d) => d.ExportStartupReport("2.3.7", "294", "18.5", "iPhone");
        var trace = new ModDiagnostics(Path.Combine(root, "Activity"));
        trace.Begin(new[] { "Test.Callback" }, false);
        var first = new LaunchWork("entry", "Test.Callback", 200);
        trace.NoteStartupWork(first, null, 1100);
        trace.NoteStartupWork(first, 330, 900);
        trace.Notify("", "ready", "", "");
        var second = new LaunchWork("launched", secret, 1010);
        trace.NoteStartupWork(second, null, 800);
        trace.NoteStartupWork(first, 999, 640);
        trace.SetLaunchSuspended(true);
        trace.SetLaunchSuspended(false);
        var interrupted = Export(new ModDiagnostics(Path.Combine(root, "Activity")));
        check(interrupted.Contains("首帧前回调") && interrupted.Contains("330 ms") &&
            interrupted.Contains("800 MiB") && !interrupted.Contains("secret"), "bounded callback checkpoint and privacy");
        string runId = trace.Current!.RunID;
        ulong[] frames = [0, ulong.MaxValue, (3ul << 32) + 123, (1ul << 32) + 456];
        trace.NoteStall(runId, second, 29999, frames);
        trace.NoteStall(runId, first, 30000, frames);
        trace.NoteStall("old-run", second, 30000, frames);
        trace.SetLaunchSuspended(true);
        trace.NoteStall(runId, second, 30000, frames);
        check(trace.Current.Stall == null, "ignore short, stale and background work");
        trace.SetLaunchSuspended(false);
        trace.NoteStall(runId, second, 31000, frames);
        var pendingSlow = new ModDiagnostics(Path.Combine(root, "Activity"));
        string stallText = Export(pendingSlow);
        check(pendingSlow.PreviousIncomplete && pendingSlow.Previous?.Stall is { Frames.Length: 2, Recovered: false }
            && stallText.Contains("已等待 31 秒") && stallText.Contains("kernel+7b ← PcCoreHost+1c8")
            && !stallText.Contains("secret") && !stallText.Contains(runId), "same pending report, numeric frames only");
        trace.NoteStall(runId, second, 60000, Enumerable.Repeat(2ul << 32, 60).ToArray());
        trace.NoteStartupWork(second, 61100, 960);
        trace.NoteStall(runId, second, 90000, frames);
        check(trace.Current.Stall is { Frames.Length: 16, Recovered: true, Work.DurationMs: 60000 }
            && Export(trace).Contains("之后已推进"), "bounded snapshot retained after recovery");
        trace.MarkHealthy();
        trace.NoteStartupWork(first, null, 0);
        check(trace.Current is { ActiveWork: null, SlowestWork.DurationMs: 61100, MinimumHeadroomMiB: 800 },
            "freeze completed startup metrics after first healthy frame");

        var folder = Path.Combine(root, "Report");
        var pending = Path.Combine(folder, "pending.json");
        ModDiagnostics Read() => new(folder);
        var run = Read();
        check(Export(run).Contains("暂无可用") && !File.Exists(pending), "empty report makes no marker");
        run.Begin(new[] { "Test.Mod", "Demo.Pack", "Test.Last", secret, "Missing.Unseen" }, false,
            new LaunchEnvironment("2.3.6", "292", "18.4", "portable-interpreter", "bcl", true) { Hardware = "iPhone14,8", InvalidBundles = ["Demo.Invalid", secret] });
        run.NoteLaunchSample(new("before-activation", 159, 152, "Fair"));
        run.NoteLaunchSample(new("before-activation", 200, 800, "Serious"));
        run.NoteLaunchSample(new("smapi-constructed", 205, 291, "Fair") { AssemblyVersion = "4.5.2.0" });
        run.NoteStartupMemoryWarning();
        run.Notify("Test.Mod", "found", "1.2.3", "");
        run.Notify("Test.Mod", "entry-failed", secret,
            $"PlatformNotSupportedException: Method has no prepared managed entry point: {secret}");
        run.LogError("Test.Mod", "Critical", "FileNotFoundException: " + secret);
        run.Notify("Demo.Pack", "failed", "MissingDependencies", "it requires mods which aren't installed (Lib.Required).");
        run.Notify(secret, "found", secret, "");
        run.Notify("Test.Last", "initializing", "", "");
        run.RequestRecovery();
        folder = RestartSnapshot.Capture(folder);
        pending = Path.Combine(folder, "pending.json");
        var retry = Read();
        var before = File.ReadAllBytes(pending);
        var report = Export(retry);
        check(report.Contains("随包模组导入失败 2 项") && report.Contains("Demo.Invalid") &&
            !report.Contains("token="), "diagnose individual bundled archives without exposing personal paths");
        check(report.Contains("上次启动未完成") && report.Contains("最后正在初始化  Test.Last") &&
            report.Contains("原因未确认") && report.Contains("收到系统内存警告") &&
            report.Contains("159 / 152 / Fair") && !report.Contains("Serious") &&
            report.Contains("2.3.6 (292)") && report.Contains("2.3.7 (294)"), "capture interrupted launch, not export environment");
        check(report.Contains("iPhone14,8") && report.Contains("4.5.2.0"), "show product and assembly versions");
        check(report.Contains("Test.Mod / 1.2.3") && report.Contains("缺少预编译方法入口") &&
            report.Contains("FileNotFoundException") && report.Contains("Lib.Required") &&
            report.Contains("无加载记录  Missing.Unseen"), "keep loader facts and missing dependency ID");
        check(!report.Contains("secret") && !report.Contains("@") && !report.Contains(run.Current!.RunID) &&
            !run.ExportStartupReport(secret, secret, secret, secret, secret).Contains("secret"),
            "no paths, tokens, raw diagnostic text, run IDs or invalid metadata");
        check(Read().RecoveryRequested && before.SequenceEqual(File.ReadAllBytes(pending)), "preview does not consume recovery or change pending");
        retry.Begin(new[] { "Test.Mod" }, true);
        retry.Notify("", "ready", "", "");
        retry.MarkHealthy();
        var reopened = Read();
        string after = Export(reopened);
        check(!reopened.PreviousIncomplete && !reopened.RecoveryRequested &&
            after.Contains("历史中断或失败") && after.Contains("恢复启动") && after.Contains("已进入游戏画面") &&
            after.Contains("Test.Last") && !after.Contains("secret"), "after restart, show original interruption separately from successful recovery");

        reopened.Begin(Array.Empty<string>(), false);
        reopened.Fail(new InvalidOperationException(secret + "\n   at StardewValley.Game1.LoadContent () in " + secret));
        string explicitError = Export(Read());
        check(explicitError.Contains("StardewValley.Game1.LoadContent") && !explicitError.Contains("secret") &&
            explicitError.Split("InvalidOperationException").Length == 2, "one copy of an explicit failure and no raw message");
        var legacy = new ModLaunchRecord(1, "legacy", DateTime.UtcNow, false, false, true,
            "waiting-for-title", "", "", Enumerable.Range(0, 166).Select(i => $"Test.Mod{i}").ToArray(),
            Array.Empty<ModLoadResult>());
        File.WriteAllText(pending, JsonSerializer.Serialize(legacy));
        string old = Export(Read());
        check(old.Contains("当时版本未记录") && old.Contains("等待游戏画面") && old.Contains("Test.Mod165") &&
            !old.Contains("InvalidOperationException"), "new pending marker beats an unrelated older failure");
        File.WriteAllText(pending, JsonSerializer.Serialize(legacy with
            { SelectedIDs = Enumerable.Range(0, 5000).Select(i => $"Test.Mod{i}").ToArray() }));
        string bounded = Export(Read());
        check(bounded.Length <= 65536 && bounded.Contains("后续条目已省略"), "bounded report");
        File.WriteAllText(pending, "{" + secret);
        string corrupt = Export(Read());
        check(corrupt.Contains("缺少可读的中断记录") && !corrupt.Contains("secret"), "corrupt marker degrades safely");
    }
}
