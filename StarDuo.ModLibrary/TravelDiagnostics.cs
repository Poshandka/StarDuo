using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModDiagnostics
{
    // A small independent record survives a hard exit. Never change pending.json
    // or invoke startup recovery for an interrupted warp.
    private sealed record TravelStep(DateTime Started, DateTime Utc, int Build, int Selected,
        string Kind, string From, string To, long? Resident, long? Available, long? Heap);
    private const int TravelLimit = 16;
    private readonly object travelGate = new();
    private TravelStep[]? travel;
    private string TravelFile => Path.Combine(root, "travel.json");
    private bool travelWriteFailed;

    // Do not store custom location identifiers, which can contain save IDs,
    // farm names and other player input. Apply the same filter on export.
    private static string MapCode(string? name) => name switch
    {
        "Town" or "Saloon" or "Mountain" or "Tent" or "Farm" or "FarmHouse" or "Forest" or "Woods" or
        "Beach" or "BusStop" or "Mine" or "Desert" or "SeedShop" or "ScienceHouse" or "Hospital" or
        "CommunityCenter" or "Blacksmith" or "FishShop" or "Greenhouse" or "Railroad" or "Sewer" => name,
        null or "" => "", _ => "other"
    };

    private static string MapLabel(string code) => MapCode(code) switch
    {
        "Town" => "小镇", "Saloon" => "星之酒馆", "Mountain" => "山区", "Tent" => "莱纳斯的帐篷",
        "Farm" => "农场", "FarmHouse" => "农舍", "Forest" => "森林", "Woods" => "秘密森林",
        "other" => "其他地图", "" => "未知地图", var known => known
    };

    private TravelStep[] ReadTravel()
    {
        var file = new FileInfo(TravelFile);
        if (!file.Exists) return Array.Empty<TravelStep>();
        if (file.LinkTarget != null || file.Length > 16384) throw new InvalidDataException();
        var list = JsonSerializer.Deserialize<TravelStep[]>(File.ReadAllBytes(file.FullName));
        if (list == null || list.Length > TravelLimit || list.Any(x => x == null)) throw new InvalidDataException();
        return list;
    }

    public void RecordTravel(string kind, string? from, string? to, long? resident, long? available, long? heap)
    {
        if (Current is not { Healthy: true } run || kind is not ("request" or "draw" or "warning" or "gc")) return;
        lock (travelGate)
        {
            int.TryParse(run.EnvironmentInfo?.Build, out int build);
            var now = DateTime.UtcNow;
            if (travel == null)
            {
                try { travel = ReadTravel(); }
                catch (Exception) { travel = Array.Empty<TravelStep>(); }
            }
            if (kind == "warning" && travel.LastOrDefault() is { Kind: "warning" } last &&
                last.Started == run.StartedUtc && (now - last.Utc).TotalSeconds is >= 0 and < 1) return;
            var item = new TravelStep(run.StartedUtc, now, build, run.SelectedIDs.Length, kind, MapCode(from),
                MapCode(to), resident, available, heap);
            travel = travel.Append(item).TakeLast(TravelLimit).ToArray();
            try
            {
                AtomicWrite(TravelFile, JsonSerializer.SerializeToUtf8Bytes(travel));
                travelWriteFailed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            { travelWriteFailed = true; }
        }
    }

    private void DescribeTravel(Action<string> line)
    {
        TravelStep[] steps;
        try
        {
            lock (travelGate)
            {
                steps = travel ?? ReadTravel();
                if (travelWriteFailed) line("最近的切图记录未能保存到本机。");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or NotSupportedException)
        { line("切图记录无法读取，其他报告仍可查看。"); return; }
        if (steps.Length == 0) return;
        line("");
        line("【最近切图与内存】按时间排列，记录中断不能单独确认退出原因。");
        DateTime? start = null;
        foreach (var step in steps)
        {
            if (start != step.Started)
            {
                start = step.Started;
                line($"启动于 {Utc(step.Started)} · 构建 {(step.Build > 0 ? step.Build.ToString() : "?")} · 已选 {step.Selected} 项");
            }
            string where = MapLabel(step.From);
            if (!string.IsNullOrEmpty(step.To)) where += " → " + MapLabel(step.To);
            string kind = step.Kind switch {
                "request" => "请求切图", "draw" => "地图已绘制", "warning" => "系统内存警告",
                "gc" => "已请求回收", _ => "未知节点"
            };
            line($"  {Utc(step.Utc)}  {kind} · {where}" +
                (step.Resident > 0 ? $" · 驻留 {step.Resident} MiB" : "") +
                (step.Available > 0 ? $" · 可用 {step.Available} MiB" : "") +
                (step.Heap > 0 ? $" · 托管堆 {step.Heap} MiB" : ""));
        }
        line("");
    }
}
