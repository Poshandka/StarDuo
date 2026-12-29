using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class StartupSkipChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        const string loader = "platonymous.TMXLoader", furniture = "leroymilo.FurnitureFramework";
        string store = Path.Combine(root, "StartupLibrary"), active = Path.Combine(root, "StartupMods");
        ModLibrary Open() => new(store, active);
        ModDiagnostics Logs() => new(Path.Combine(root, "StartupLogs"));
        var library = Open();
        using var input = new MemoryStream();
        using (var archive = new ZipArchive(input, ZipArchiveMode.Create, true))
        {
            void Add(string id, string version = "1.0.0", string? provider = null, params ModDependency[] dependencies)
            {
                if (provider is null) archive.CreateEntry(id + "/example.dll");
                using var manifest = archive.CreateEntry(id + "/manifest.json").Open();
                JsonSerializer.Serialize(manifest, new {
                    Name = id, UniqueID = id, Version = version, Dependencies = dependencies,
                    EntryDll = provider is null ? "example.dll" : null,
                    ContentPackFor = provider is null ? null : new { UniqueID = provider }
                });
            }
            Add(loader, "1.24.1");
            Add("Map", provider: "Platonymous.TMXLoader");
            Add("MapChild", "1.0.0", null, new ModDependency("map"));
            Add(furniture, "3.3.0");
            Add("FurnPack", provider: furniture);
            Add("FurnChild", "1.0.0", null, new ModDependency("furnpack"));
            Add("Unaffected", "1.0.0", null, new ModDependency(furniture, false), new ModDependency(loader, false));
        }
        input.Position = 0;
        var packages = library.ImportZip(input);
        string[] ids = packages.Select(p => p.UniqueID).ToArray();
        var config = Path.Combine(store, "Packages", packages.Single(p => p.UniqueID == loader).Key, "config.json");
        File.WriteAllText(config, "{}");
        var initial = library.GetManagementStates();
        check(initial.Count(s => s.PackageWarning.Contains("TMXL")) == 3, "TMXL warning covers only the mandatory closure");
        var run = Logs();
        run.Begin(ids, false);
        var skipped = library.ApplyBeforeGameStart(null);
        run.RecordStartupSkips(skipped);
        check(skipped.Length == 3 && skipped.All(m => m.State == "skipped" && m.Reason == "TMXL") &&
            library.GetStates().All(s => s.Package.Enabled && !s.RequiresRestart &&
                s.Activated == Directory.Exists(Path.Combine(active, "StarDuo", s.Package.Key))) &&
            library.GetStates().Count(s => s.Activated) == 4, "known SMAPI block leaves optional mods, links and restart state correct");
        run.Notify(furniture, "found", "3.3.0", "");
        run.Notify(furniture, "initializing", "", "");
        var previous = Logs().Previous!;
        var legacy = previous with { Mods = [new(loader, "failed", "Incompatible", "", "1.24.1"), previous.Mods.Last()] };
        check(ModLibrary.RecoveryCandidate(legacy, library.GetStates()) is null &&
            library.PreviewStartupTrial(legacy)?.Root.UniqueID == furniture,
            "older rejected TMXL does not prompt permanent deactivation or suppress a separate trial");
        var trial = library.PreviewStartupTrial(previous)!;
        check(trial.Root.UniqueID == furniture && trial.Affected.Length == 3 &&
            ModLibrary.RecoveryCandidate(previous, library.GetStates()) is null,
            "interrupted entry offers an opt-in trial and never counts as proven failure");
        check(library.PreviewStartupTrial(previous with { Healthy = true }) is null &&
              library.PreviewStartupTrial(previous with { SafeMode = true }) is null &&
              library.PreviewStartupTrial(previous with { SelectedIDs = [] }) is null &&
              library.PreviewStartupTrial(previous with { Mods = [previous.Mods.Last() with { Version = "3.2.0" }] }) is null,
            "reject stale, healthy, unselected and safe-mode trials");
        var report = Logs().ExportStartupReport("2.3.9", "317", "18.5", "iPad");
        check(report.Contains("启动前跳过 3 项") && report.Contains("失败 0") && report.Contains("Harmony") &&
            !report.Contains(config), "skipped packages are separate from failures in the private report");
        var retry = Logs();
        retry.Begin(ids, false);
        var excluded = library.ApplyBeforeGameStart(trial);
        retry.RecordStartupSkips(excluded);
        var optional = library.GetStates().Single(s => s.Activated);
        check(optional.Package.UniqueID == "Unaffected" && excluded.Count(m => m.Reason == "Trial") == 3 &&
            ModDiagnosticView.Describe(trial.Root, retry.Current).Code == "trial" && File.ReadAllText(config) == "{}",
            "one trial excludes only required dependents, keeps config, and preserves the distinction in diagnostics");
        retry.Notify("Unaffected", "found", "1.0.0", "");
        retry.Notify("Unaffected", "initializing", "", "");
        check(library.PreviewStartupTrial(Logs().Previous) is null, "do not cascade trials after another interruption");
        library = Open();
        library.ApplyBeforeGameStart();
        check(library.GetStates().Count(s => s.Activated) == 4 && library.GetStates().All(s => s.Package.Enabled),
            "a normal relaunch restores the full trial group without changing checkboxes");
        var renewed = library.PreviewStartupTrial(previous)!;
        library.SetEnabled("FurnChild", false);
        bool rejected = false;
        try { library.ApplyBeforeGameStart(renewed); }
        catch (InvalidOperationException) { rejected = true; }
        check(rejected && library.GetStates().Count(s => s.Activated) == 4, "reject changed preview before link swap");
        foreach (var (version, blocked) in new[] { ("1.24.3-alpha.20240225", true), ("1.24.3-alpha.20240226+1", true), ("1.24.3-alpha.20240227", false), ("1.24.3", false) })
        {
            string catalog = Path.Combine(store, "catalog.json");
            var entries = library.GetStates().Select(s => s.Package.UniqueID == loader ? s.Package with { Version = version } : s.Package);
            File.WriteAllText(catalog, JsonSerializer.Serialize(entries));
            library = Open();
            check((library.ApplyBeforeGameStart(null).Length == 3) == blocked &&
                library.GetStates().Single(s => s.Package.UniqueID == "MapChild").Activated != blocked,
                "old TMXL activation cannot leak across version changes " + version);
        }
    }
}
