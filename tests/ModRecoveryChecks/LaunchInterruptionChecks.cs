using StarDuo.ModLibrary;

internal static class LaunchInterruptionChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        var folder = Path.Combine(root, "Interrupted");
        ModDiagnostics Open() => new(folder);
        var run = Open();
        var ids = Enumerable.Range(0, 166).Select(i => $"Test.Package{i}").ToArray();
        run.Begin(ids, false);
        string Last() => ModDiagnostics.InterruptedSummary(Open().Previous);
        check(Last().Contains("正在准备游戏") && !Last().Contains("内存警告"), "preparation without a memory warning");
        run.Notify(ids[0], "initializing", "", "");
        check(Last().Contains("正在初始化模组") && Open().Previous!.CurrentMod == ids[0], "entry boundary remains durable");
        for (int i = 0; i < ids.Length; i++)
            run.Notify(ids[i], i < 72 ? "loaded" : i < 165 ? "content-pack" : "failed",
                i == 165 ? "MissingDependencies" : "", "");
        run.Notify("", "ready", "", "");
        string message = Last();
        check(message.Contains("等待游戏画面") && message.Contains("勾选 166 项") && message.Contains("已加载 72 个模组") &&
            message.Contains("已注册 93 个内容包") && message.Contains("1 项加载或初始化报错") &&
            !message.Contains("Test.Package"), "registration counts are not claims of success or blame");
        run.NoteStartupMemoryWarning();
        run.NoteStartupMemoryWarning();
        run.SetLaunchSuspended(true);
        check(!Open().PreviousIncomplete, "suspension suppresses the marker after memory pressure");
        run.SetLaunchSuspended(false);
        folder = RestartSnapshot.Capture(folder);
        var retry = Open();
        check(retry.PreviousIncomplete && Last().Contains("内存警告") && Last().Contains("原因未确认"),
            "memory pressure is a signal, not a termination reason");
        retry.RequestRecovery();
        check(Open().RecoveryRequested, "persist one safe launch");
        retry.Begin(ids, true);
        check(!Open().RecoveryRequested && retry.FailureSummary().Contains("等待游戏画面") &&
            retry.FailureSummary().Contains("内存警告") && Last().Contains("未加载用户模组") &&
            !Last().Contains("内存警告") && !Last().Contains("勾选"), "keep failure and reset per-run details");
        retry.Notify("", "ready", "", "");
        retry.MarkHealthy();
        retry.NoteStartupMemoryWarning();
        check(!Open().PreviousIncomplete && Open().Previous is { Healthy: true, StartupMemoryWarning: false } &&
            Open().Previous!.SelectedIDs.SequenceEqual(ids), "recovery retains the selection and does not rearm a healthy launch");
        var failed = Open();
        failed.Begin(ids, false);
        failed.Fail(new InvalidOperationException("explicit failure"));
        check(Open().FailureSummary().Contains("explicit failure"), "preserve specific errors");

        failed.Notify(ids[0], "loaded", "", "");
        failed.Notify("", "ready", "", "");
        failed.MarkHealthy();
        check(Open().PreviousIncomplete && Open().Previous is { Phase: "failed", Healthy: false },
            "late SMAPI completion cannot clear a failed launch");
        failed.Fail(new Exception("secondary exit"));
        check(Open().Previous!.Error.Contains("explicit failure"), "keep the first fatal error across teardown");

        var legacy = Path.Combine(root, "Legacy");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "pending.json"),
            "{\"Format\":1,\"RunID\":\"old\",\"Phase\":\"waiting-for-title\",\"ModsReady\":true," +
            "\"CurrentMod\":\"\",\"Error\":\"\",\"SelectedIDs\":[],\"Mods\":[]}");
        var before = new ModDiagnostics(legacy);
        check(before.PreviousIncomplete && before.ReadError == null &&
            ModDiagnostics.InterruptedSummary(before.Previous).Contains("等待游戏画面"), "read a legacy launch checkpoint");
    }
}
