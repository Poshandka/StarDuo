using System.Text;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class FeedbackChecks
{
    internal static void Run(string root, Action<bool,string> check)
    {
        string folder = Path.Combine(root, "Feedback");
        ModDiagnostics Open() => new(folder);
        string Report() => Open().ExportStartupReport("2.4.0", "322", "27", "iPhone");
        string path = Path.Combine(folder, "travel.json");
        var log = Open();
        log.Begin(new[] { "Test.Mod" }, false, new("2.4.0", "322", "27", "portable-interpreter", "bcl", true));
        log.RecordTravel("request", "Town", "Saloon", 1, 2, 3);
        check(!File.Exists(path), "travel diagnostics wait for a healthy launch");
        log.Notify("", "ready", "", "");
        log.MarkHealthy();
        string config = Path.Combine(folder,"config-save.json");
        var stamp = DateTime.UtcNow;
        void Stage(int i, string stage) => log.RecordConfigSave(stamp.AddSeconds(i), "Test.Mod",
            new[] { "Roof_spring", "secret/name" }, true, stage, 3, 14, 502, 310,
            1510L << 20, 1610L << 20, 320L << 20);
        Stage(0,"write");
        Stage(0,"refresh");
        string saved = Report();
        check(saved.Contains("刷新素材") && saved.Contains("Roof_spring") && saved.Contains("3/14")
            && saved.Contains("峰值 1610 MiB") && !saved.Contains("调用 Mod 保存") && !Open().PreviousIncomplete
            && !File.ReadAllText(config).Contains("secret"), "interrupted config survives relaunch without launch recovery");
        Stage(0,"io");
        Stage(1,"done");
        check(Report().Contains("配置写入失败") && Report().Contains("已完成"), "preserve failure on retry");
        for (int i = 2; i < 8; i++) Stage(i,"done");
        check(Report().Split("Roof_spring").Length == 5 && !Report().Contains("配置写入失败"), "bound config history");
        var savedConfig = File.ReadAllText(config);
        // A directory at the temporary file name fails even on a privileged
        // test runner. A diagnostics write failure must not abort a Mod save.
        Directory.CreateDirectory(config + ".writing");
        Stage(8,"callback");
        check(log.ExportStartupReport("2.4.0", "322", "27", "iPhone").Contains("保存或退出回调异常")
            && File.ReadAllText(config) == savedConfig && !Open().PreviousIncomplete, "keep prior diagnostics intact on write failure");
        Directory.Delete(config + ".writing");
        File.WriteAllText(config,savedConfig.Replace("Roof_spring", "secret/path"));
        check(!Report().Contains("secret"), "revalidate config identifiers on export");
        File.WriteAllText(config,"{");
        check(Report().Contains("设置保存记录无法读取"), "config corruption is isolated");
        File.WriteAllText(config, new string('x', 32769));
        check(Report().Contains("设置保存记录无法读取"), "reject oversized config diagnostics");
        Stage(9,"done");
        check(Report().Contains("Roof_spring") && !Report().Contains("设置保存记录无法读取"), "next save restores readable diagnostics");
        log.RecordTravel("request", "Town", "Saloon", 1558, 330, 849);
        string interrupted = Report();
        check(interrupted.Contains("小镇 → 星之酒馆") && interrupted.Contains("可用 330 MiB")
            && !Open().PreviousIncomplete && !interrupted.Contains("地图已绘制"), "pending warp survives restart without startup recovery");
        log.RecordTravel("warning", "Town", "Saloon", 1558, 330, 849);
        log.RecordTravel("gc", "Town", "Saloon", 1529, 350, 738);
        log.RecordTravel("draw", "Saloon", null, 1533, 0, 743);
        log.RecordTravel("request", "Mountain", "Tent", 1542, null, 757);
        log.RecordTravel("draw", "Tent", null, 1546, 0, 762);
        log.RecordTravel("request", "Tent", "secret_Name_0001", 1, 0, 3);
        log.RecordTravel("secret", "secret", null, 1, 0, 3);
        string report = Report();
        check(report.Contains("系统内存警告") && report.Contains("已请求回收") && report.Contains("山区 → 莱纳斯的帐篷")
            && report.Contains("托管堆 738 MiB") && !report.Contains("可用 0 MiB") && !report.Contains("secret")
            && !File.ReadAllText(path).Contains("secret") && !report.Contains(log.Current!.RunID), "map details and warning are private and bounded");
        var next = Open();
        next.Begin(Array.Empty<string>(), false);
        next.Notify("", "ready", "", "");
        next.MarkHealthy();
        next.RecordTravel("draw", "FarmHouse", null, 100, 0, 22);
        check(Report().Contains("星之酒馆") && Report().Contains("农舍"), "next launch preserves earlier warp");
        for (int i = 0; i < 26; ++i) next.RecordTravel("draw", "Forest", null, 100, 0, 22);
        check(Report().Split("地图已绘制").Length == 17 && !Report().Contains("星之酒馆")
            && new FileInfo(path).Length < 16384, "last sixteen events across launches");
        File.WriteAllText(path, File.ReadAllText(path).Replace("Forest", "secret"));
        check(!Report().Contains("secret"), "revalidate identifiers read from disk");
        File.WriteAllText(path, "{");
        check(Report().Contains("切图记录无法读取") && Report().Contains("已进入游戏画面"), "corrupt optional travel file");
        File.WriteAllText(path, new string('x', 17000));
        check(Report().Contains("切图记录无法读取"), "reject large travel file without reading contents");

        var system = new ModDiagnostics(Path.Combine(root, "Auto"));
        var start = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(1);
        string Automatic() => new ModDiagnostics(Path.Combine(root, "Auto")).ExportStartupReport("2.4.0", "322", "27", "iPhone");
        check(!Automatic().Contains("MetricKit"), "missing OS report is not a zero or confirmed exit");
        system.NoteSystemCrash(start, end, 1, 11, 1);
        system.NoteSystemExits(start, end, 1, 0, 2, 0, 3);
        var auto = Automatic();
        check(auto.Contains("MetricKit") && auto.Contains("信号 11") && auto.Contains("内存超限 · 前台 1 次")
            && auto.Contains("后台内存压力 2 次") && auto.Contains("2026-12-30 00:00:00 UTC") &&
            auto.Contains("汇总次数无法确定"), "automatic OS crash and memory statistics with separate time windows");
        system.NoteSystemExits(start, end, 1, 0, 2, 0, 3);
        system.NoteSystemExits(start.AddDays(-1), start, 99, 99, 99, 99, 99);
        system.NoteSystemCrash(start.AddDays(-1), start, 1, 42, 45);
        system.NoteSystemCrash(end, start, 1, 42, 45);
        system.NoteSystemExits(start, end.AddDays(1), 0, -1, 0, 0, 0);
        string latest = Automatic();
        check(latest.Contains("信号 11") && latest.Contains("前台 1 次") && !latest.Contains("99 次") &&
            !latest.Contains("信号 42") && latest.Split("内存超限").Length == 2, "ignore stale and invalid payloads, no double counting");
        system.NoteSystemCrash(end, end.AddHours(1), 2, 45, 11);
        check(Automatic().Contains("崩溃诊断 2 条") && !Automatic().Contains("信号 ") && Automatic().Contains("后台内存压力 2 次"),
            "a multi-crash interval has no single attributed signal");
        File.WriteAllText(Path.Combine(root, "Auto", "system-exits.json"), "{secret");
        check(Automatic().Contains("系统诊断摘要暂不可用") && !Automatic().Contains("secret"), "optional system diagnostics fail independently");
        system.NoteSystemExits(start, end, 1, 0, 0, 0, 0);
        check(Automatic().Contains("内存超限 · 前台 1 次"), "later data restores a corrupt system summary");

        string Include(string data, string? text = null)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(data));
            return AppleDiagnostic.Include(text ?? report, stream);
        }
        bool Reject(string data)
        {
            try { Include(data); return false; }
            catch (Exception e) when (e is InvalidDataException or JsonException) { return true; }
        }
        const string header = """{"timestamp":"2026-12-31 12:30:00.00 +0800","incident_id":"secret","bug_type":"298"}""";
        const string jetsam = """
            {"processes":[{"name":"secret","reason":"vm-pageshortage"},{"name":"PcCoreHost","rpages":98304,"reason":"per-process-limit","uuid":"secret"}],
            "memoryStatus":{"pageSize":16384},"largestProcess":"secret"}
            """;
        var full = Include("\uFEFF" + header + "\r\n" + jetsam);
        check(full.Contains("2026-12-31 04:30:00 UTC") && full.Contains("超过进程内存上限") && full.Contains("1536 MiB") &&
            full.Contains("星之酒馆") && !full.Contains("secret") && !full.Contains("系统可用内存页不足"), "one report with only the selected app's JetsamEvent facts");
        check(Include(jetsam.Replace("\"reason\":\"per-process-limit\"", "\"pid\":1")).Contains("未标明本应用被终止"),
            "another process was killed, not StarDuo");
        const string crash = """
            {"procName":"PcCoreHost","procPath":"/private/secret","faultingThread":7,"threads":[{"name":"secret"}],
             "exception":{"type":"EXC_BAD_ACCESS","signal":"SIGSEGV","message":"secret"},
             "termination":{"namespace":"SIGNAL","code":11,"indicator":"secret"}}
            """;
        string selected = Include(crash);
        check(selected.Contains("EXC_BAD_ACCESS") && selected.Contains("SIGSEGV") && selected.Contains("终止码 11") &&
            selected.Contains("线程 7") && !selected.Contains("secret"), "single-object crash log uses a field allowlist");
        check(!Include(crash.Replace("EXC_BAD_ACCESS", "secret").Replace("SIGNAL", "secret")).Contains("secret"),
            "unknown exception and termination labels suppressed");
        check(Reject(jetsam.Replace("PcCoreHost","OtherApp")) && Reject(header + "\n" + crash.Replace("PcCoreHost", "OtherApp"))
            && Reject("") && Reject("not json") && Reject("{}") && Reject(jetsam + "\n{}\n{}") &&
            Reject(new string(' ', AppleDiagnostic.MaxBytes + 1)), "reject other apps, incomplete, extra and oversized diagnostic input");
        string bounded = Include(jetsam, string.Concat(Enumerable.Repeat("sample\n", 10000)));
        check(bounded.Length <= 65536 && bounded.Contains("后续条目已省略") && bounded.Contains("JetsamEvent") &&
            !report.Contains("JetsamEvent"), "optional summary fits existing limit and leaves original preview intact");
    }
}
