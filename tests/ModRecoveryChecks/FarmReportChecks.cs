using StarDuo.ModLibrary;

internal static class FarmReportChecks
{
    internal static void Run(string root, Action<bool,string> check)
    {
        string dir = Path.Combine(root, "Farm");
        ModDiagnostics Open() => new(dir);
        var log = Open();
        log.Begin(new[] { "test.one" }, false, new("2.3.8", "302", "18", "managed", "game", true));
        log.Notify("", "ready", "", "");
        log.MarkHealthy();
        string Report() => Open().ExportStartupReport("2.3.8", "302", "18", "iPhone");
        check(!log.RecordCreation("maps") && !log.RecordCreation("save"), "ordinary save never creates a farm record");
        check(log.RecordCreation("confirm") && !log.RecordCreation("world"), "title confirmation alone is insufficient");
        check(log.RecordCreation("maps", 1832, 512) && log.RecordCreation("day")
            && log.RecordCreation("warning") && !log.RecordCreation("warning"), "capture creation stages and coalesce memory warnings");
        var report = Report();
        check(report.Contains("尚未记录进入农场") && report.Contains("第一天") && report.Contains("1832 MiB")
            && report.Contains("系统内存警告") && !Open().PreviousIncomplete, "survives process loss without startup recovery");
        check(!log.RecordCreation("refresh") && log.RecordCreation("save")
            && log.RecordCreation("refresh") && !log.RecordCreation("refresh"), "refresh is after first save and recorded once");
        log.FinishRefresh(new(10200, 3621, 1345, 100, 470, 112));
        check(Report().Contains("首次保存后开始刷新"), "durable post-save checkpoint before any handler completes");
        check(log.RecordCreation("world") && !log.CreatingFarm
            && !log.RecordCreation("save") && Report().Contains("已绘制农场画面"), "first farm and save close one record");
        check(Report().Contains("Content Patcher 3621 ms") && Report().Contains("Gradual Seasons 1345 ms")
            && Report().Contains("显式同步 112 次"), "aggregate only during first-day callbacks");
        check(log.RecordCreation("intro") && log.RecordCreation("title") && !Report().Contains("1832 MiB"), "next creation replaces prior attempt");
        string file = Path.Combine(dir,"farm-creation.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("intro", "/private/secret"));
        check(!Report().Contains("secret"), "only approved phase labels exported");
        File.WriteAllText(file, "{");
        check(Report().Contains("创建角色记录无法读取"), "corrupt farm data cannot break the rest of the report");
    }
}
