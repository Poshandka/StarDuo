namespace StarDuo.ModLibrary;

public sealed record StartupTrial(ModPackage Root, ModPackage[] Affected);

public sealed partial class ModLibrary
{
    internal const string TmxlHint = "SMAPI 4.5.2 禁用此版 TMXL（Harmony 补丁失效）。请更新至高于 1.24.3-alpha.20240226 的兼容版，或停用依赖它的旧地图包。";
    internal const string TmxlDependency = "依赖的旧版 TMXL 已被 SMAPI 禁用。请先更新 TMXL 或改用作者提供的新版地图包。";

    // Pinned SMAPI 4.5.2 metadata.json, TMXL Map Toolkit, AssumeBroken.
    // Only preflight known versions. Leave unfamiliar prerelease tags to SMAPI.
    internal static bool BlockedTmxl(string id, string version)
    {
        if (!id.Equals("Platonymous.TMXLoader", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = version.Trim().Split('+', 2)[0].Split('-', 2);
        if (ModCatalogEntry.Release(parts[0]) is not { } number) return false;
        int release = number.CompareTo(new Version(1, 24, 3, 0));
        if (release != 0) return release < 0;
        if (parts.Length != 2) return false;
        var tag = parts[1].Split('.', '-');
        return tag[0].Equals("alpha", StringComparison.OrdinalIgnoreCase) &&
            (tag.Length == 1 || uint.TryParse(tag[1], out uint date) &&
                (date < 20240226 || date == 20240226 && tag.Length == 2));
    }

    // Exclude packages only from the active links. Never save the filtered set
    // to the catalog, so installing a supported update restores the whole chain.
    private Dictionary<string, ModLoadResult>? StartupSkips(ModPackage? trial = null)
    {
        var blocked = entries.Find(p => p.Enabled && !p.PendingDelete && BlockedTmxl(p.UniqueID, p.Version));
        if (blocked is null && trial is null && unavailable.Count == 0) return null;
        var skipped = new Dictionary<string, ModLoadResult>(StringComparer.OrdinalIgnoreCase);
        var dependents = entries.Where(p => p.Enabled && !p.PendingDelete)
            .SelectMany(p => ModDiagnosticView.RequiredIDs(p).Select(id => (id, p)))
            .ToLookup(edge => edge.id, edge => edge.p, StringComparer.OrdinalIgnoreCase);

        void Skip(ModPackage root, string reason, string direct, string indirect)
        {
            var pending = new Queue<ModPackage>();
            pending.Enqueue(root);
            while (pending.TryDequeue(out var p))
            {
                if (!skipped.TryAdd(p.UniqueID, new(p.UniqueID, "skipped", reason,
                        p == root ? direct : indirect, p.Version))) continue;
                foreach (var dep in dependents[p.UniqueID]) pending.Enqueue(dep);
            }
        }
        if (blocked is not null) Skip(blocked, "TMXL", TmxlHint, TmxlDependency);
        if (unavailable.Count != 0)
            foreach (var p in entries.Where(p => p.Enabled && !p.PendingDelete && unavailable.Contains(p.Key)))
                Skip(p, "Files", "Mods 文件夹缺失或有重复副本，请检查原件或重新导入。", "依赖的 Mod 文件暂不可用。");
        if (trial is not null)
        {
            var current = entries.Find(p => p == trial && p.Enabled && !p.PendingDelete);
            if (current is null || skipped.ContainsKey(current.UniqueID))
                throw new InvalidOperationException("模组已变化，请重新确认排查范围。");
            Skip(current, "Trial", "仅本次跳过上次中断时正在初始化的 Mod，未判定故障原因。",
                "仅本次跳过依赖排查对象的 Mod。");
        }
        return skipped;
    }

    // An incomplete Entry is a point to investigate, not a failed Mod.
    // Require an explicit confirmation and an unchanged installed selection.
    public StartupTrial? PreviewStartupTrial(ModLaunchRecord? record)
    {
        if (record is not { SafeMode: false, Healthy: false, ModsReady: false, Phase: "loading-mods",
                Error.Length: 0, CurrentMod.Length: > 0 } || record.Mods.Any(m => m.Reason == "Trial")) return null;
        bool Matches(string id) => id.Equals(record.CurrentMod, StringComparison.OrdinalIgnoreCase);
        if (record.SelectedIDs.Count(Matches) != 1 || record.Mods.Count(m => Matches(m.UniqueID)) != 1) return null;
        var last = record.Mods.First(m => Matches(m.UniqueID));
        if (last.State != "initializing" || last.Version.Length == 0) return null;
        lock (transaction)
        {
            var root = entries.Find(p => Matches(p.UniqueID) && p.Enabled && !p.PendingDelete &&
                p.ReplacedKeys is null && p.Version == last.Version);
            if (root is null || StartupSkips()?.ContainsKey(root.UniqueID) == true) return null;
            var skips = StartupSkips(root)!;
            return new(root, TrialPackages(skips));
        }
    }

    private ModPackage[] TrialPackages(Dictionary<string, ModLoadResult> skipped) =>
        entries.Where(p => skipped.GetValueOrDefault(p.UniqueID)?.Reason == "Trial").ToArray();
}
