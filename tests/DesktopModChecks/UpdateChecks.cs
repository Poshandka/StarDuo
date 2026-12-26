using System.Text.Json;
using StarDuo.ModLibrary;

internal static class UpdateChecks
{
    public static void Run(string root, Action<bool, string> check,
        Func<(string Path, string Text)[], MemoryStream> archive)
    {
        string library = Path.Combine(root, "Updates"), mods = Path.Combine(root, "ActiveMods");
        string packages = Path.Combine(library, "Packages"), catalog = Path.Combine(library, "catalog.json");
        string Config(ModPackage p) => Path.Combine(packages, p.Key, "config.json");
        ModLibrary Open() => new(library, mods);
        var store = Open();
        string Manifest(string id, string version, string? parent = "Sample.Framework") =>
            JsonSerializer.Serialize(new
            {
                UniqueID = id, Name = id, Version = version,
                EntryDll = parent is null ? "sample.dll" : null,
                ContentPackFor = parent is null ? null : new { UniqueID = parent }
            });

        var installed = store.ImportZip(archive([
            ("Framework/manifest.json", Manifest("Sample.Framework", "1.9", null)),
            ("Framework/sample.dll", "old"), ("Framework/unused.dll", "stale"),
            ("Framework/config.json", """{"local":1}"""),
            ("Outfits/manifest.json", Manifest("Sample.Outfits", "2.0.0")),
            ("Outfits/Config.json", """{"local":2}"""),
            ("Other/manifest.json", Manifest("Sample.Other", "2.5.6")),
            ("Delete/manifest.json", Manifest("Sample.Delete", "1.0"))
        ]));
        var framework = installed.Single(p => p.UniqueID == "Sample.Framework");
        var outfits = installed.Single(p => p.UniqueID == "Sample.Outfits");
        check((framework with { NexusId = "9969" }).NexusFilesUrl ==
              "https://www.nexusmods.com/stardewvalley/mods/9969?tab=files" &&
              new[] { null, "", "0", "-1", "1?tab=other", "12/../../" }.All(value =>
                  (framework with { NexusId = value }).NexusFilesUrl is null),
              "update link accepts numeric Nexus identifiers only");
        var diagnostics = new ModDiagnostics(Path.Combine(root, "UpdateDiagnostics"));
        diagnostics.Begin([framework.UniqueID], false);
        diagnostics.Notify(framework.UniqueID, "found", "1.9.0", framework.Name);
        diagnostics.Notify(framework.UniqueID, "loaded", "", "");
        diagnostics.Notify("", "ready", "", "");
        diagnostics.MarkHealthy();
        ModCatalogEntry Notice(ModPackage mod) => ModCatalogEntry.Build(
            [new ModState(mod, true, false)], diagnostics.Current).Single();
        var ready = diagnostics.Current!;
        foreach (var (from, to) in new[] { ("1.8", "1.11"), ("1.9.0", "1.9"), ("1.9.0", "1.8"), ("1.9.0", "1.10-beta") })
            diagnostics.Notify(framework.UniqueID, "update-available", from, to);
        check(ReferenceEquals(ready, diagnostics.Current), "ignore stale, equal, lower and ambiguous update reports");
        diagnostics.Notify(framework.UniqueID, "update-available", "1.9.0", "1.10.0");
        var notice = Notice(framework);
        check(notice.Matches(ModListFilter.Updates, ["Sample"]) && !notice.Matches(ModListFilter.Updates, ["unrelated"]) &&
              notice.VersionLabel == "1.9 → 1.10.0" && notice.Runtime.Code == "loaded" && !notice.NeedsAttention &&
              diagnostics.Current!.Phase == ready.Phase && diagnostics.Current.Healthy,
              "update hint coexists with successful loading and respects filters");
        check(Notice(framework with { Version = "1.10.0" }).AvailableVersion is null &&
              Notice(framework with { PendingDelete = true }).AvailableVersion is null,
              "an old update hint never attaches to another release or a pending removal");
        diagnostics.LogError(framework.UniqueID, "Error", "sample error");
        diagnostics.SetLaunchSuspended(true);
        var persisted = new ModDiagnostics(Path.Combine(root, "UpdateDiagnostics")).Previous!.Mods.Single();
        check(persisted.State == "loaded" && persisted.LastError == "sample error" && persisted.AvailableVersion == "1.10.0",
              "an update hint survives restart without hiding failures");
        store.SetEnabled("Sample.Outfits", false);
        if (!OperatingSystem.IsWindows()) store.ApplyBeforeGameStart();
        store.Remove("Sample.Delete");

        var skipped = new List<ModImportDuplicate>();
        var updated = new List<ModImportDuplicate>();
        IReadOnlyList<ModPackage> Import(params (string Path, string Text)[] files)
        {
            skipped.Clear();
            updated.Clear();
            using var zip = archive(files);
            return store.ImportOrUpdate(zip, skipped, updated);
        }

        var changed = Import(
            ("desktop/Mods/A/manifest.json", Manifest("sample.framework", "1.10.0", null)),
            ("desktop/Mods/A/sample.dll", "new"),
            ("desktop/Mods/A/config.json", """{"local":0}"""),
            ("desktop/Mods/B/manifest.json", Manifest("Sample.Outfits", "2.1")),
            ("desktop/Mods/C/manifest.json", Manifest("Sample.Other", "1.0")),
            ("desktop/Mods/D/manifest.json", Manifest("Sample.Delete", "2.0")),
            ("desktop/Mods/E/manifest.json", Manifest("Sample.New", "1.0")));
        check(changed.Count == 3 && updated.Count == 2 && skipped.Count == 2 &&
              skipped.Any(x => x.SkipLabel.Contains("待删除")) && skipped.Any(x => x.SkipLabel.Contains("较旧")) &&
              updated.Any(x => x.UpdateLabel.Contains("1.9 → 1.10.0")), "explicit import distinguishes installs, upgrades, downgrades and pending deletes");
        store = Open();
        var states = store.GetStates();
        var next = states.Single(s => s.Package.UniqueID == "sample.framework");
        var inactive = states.Single(s => s.Package.UniqueID == "Sample.Outfits").Package;
        check(states.Count == 5 && next.Package.Enabled && !inactive.Enabled && next.RequiresRestart &&
              File.ReadAllText(Config(next.Package)) == """{"local":1}""" && File.ReadAllText(Config(inactive)) == """{"local":2}""" &&
              !File.Exists(Path.Combine(packages, next.Package.Key, "unused.dll")), "selection and local config survive without overlaying stale DLLs");
        var record = new ModLaunchRecord(1, "last", DateTime.UtcNow, false, true, true, "", "", "",
            [framework.UniqueID], [new(framework.UniqueID, "loaded", "", "", framework.Version)]);
        check(ModDiagnosticView.Describe(next.Package, record).Code == "update-pending", "an old launch is not evidence that a replacement loaded");

        string original = File.ReadAllText(catalog);
        // Cancel only after extraction has opened a file, and include both a
        // replacement and a new package in the same archive. Neither may leak.
        using (var cancel = new CancellationTokenSource())
        using (var zip = archive([
            ("Existing/manifest.json", Manifest("Sample.Framework", "1.11.0", null)),
            ("Existing/sample.dll", new string('x', 180000)),
            ("Extra/manifest.json", Manifest("Sample.More", "1.0.0"))
        ]))
        using (var interrupted = new InterruptRead(zip.ToArray(), () =>
        {
            if (Directory.EnumerateDirectories(library, ".import-*")
                .Any(folder => File.Exists(Path.Combine(folder, "Existing", "sample.dll")))) cancel.Cancel();
        }))
        {
            int packageCount = Directory.GetDirectories(packages).Length;
            var ignored = new List<ModImportDuplicate>();
            var changes = new List<ModImportDuplicate>();
            try
            {
                store.ImportOrUpdate(interrupted, ignored, changes, cancel.Token);
                throw new Exception("Expected a cancellation during extraction");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token)
            {
                check(cancel.IsCancellationRequested && ignored.Count == 0 && changes.Count == 0 &&
                      original == File.ReadAllText(catalog) && packageCount == Directory.GetDirectories(packages).Length &&
                      !Directory.EnumerateDirectories(library, ".import-*").Any() &&
                      File.ReadAllText(Config(next.Package)) == """{"local":1}""", "cancel mid-extraction preserves catalog, packages and config");
            }
            using var untouched = new MemoryStream();
            try
            {
                store.ImportMissingWithDetails(untouched, ignored, cancel.Token);
                throw new Exception("Expected pre-cancelled import to stop");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token)
            {
                check(untouched.Position == 0 && ignored.Count == 0, "cancel before opening the next archive");
            }
        }

        foreach (var candidate in new[] { "1.10.0", "1.10", "1.10.0.0", "1.9.9", "1.11-beta", "unofficial" })
        {
            check(Import(("manifest.json", Manifest("Sample.Framework", candidate, null)), ("sample.dll", "skip")).Count == 0
                && skipped.Count == 1 && updated.Count == 0, "keep original for " + candidate);
        }
        check(original == File.ReadAllText(catalog), "skip-only import leaves the catalog unchanged");

        void RejectUpdate(Action change, string message)
        {
            int before = Directory.GetDirectories(packages).Length;
            try { change(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                check(updated.Count == 0 && skipped.Count == 0 && original == File.ReadAllText(catalog)
                    && before == Directory.GetDirectories(packages).Length && !Directory.EnumerateDirectories(library, ".import-*").Any()
                    && File.ReadAllText(Config(next.Package)) == """{"local":1}""", message);
                return;
            }
            throw new Exception("Expected failed import " + message);
        }

        RejectUpdate(() => Import(("manifest.json", Manifest("Sample.Framework", "1.11"))), "content pack cannot replace a code mod");
        RejectUpdate(() => Import(("manifest.json", Manifest("Sample.Framework", "1.11", null))), "missing upgraded DLL cannot displace old files");
        Directory.CreateDirectory(catalog + ".writing");
        try
        {
            RejectUpdate(() => Import(("A/manifest.json", Manifest("Sample.Framework", "1.11", null)), ("A/sample.dll", "bad"),
                ("B/manifest.json", Manifest("Sample.New", "2.0")), ("C/manifest.json", Manifest("Sample.Another", "1.0"))),
                "failure to commit rolls back the entire mixed archive");
        }
        finally { Directory.Delete(catalog + ".writing"); }

        if (!OperatingSystem.IsWindows())
        {
            string path = Config(next.Package);
            File.Move(path, path + ".bak");
            File.CreateSymbolicLink(path, path + ".bak");
            RejectUpdate(() => Import(("manifest.json", Manifest("Sample.Framework", "1.11", null)), ("sample.dll", "new")),
                "links in existing player data are never copied");
            File.Delete(path);
            File.Move(path + ".bak", path);
        }

        var fashion = store.ImportZip(archive([
            ("manifest.json", Manifest("PeacefulEnd.FashionSense", "7.5.0", null)), ("sample.dll", "old"),
            ("Data/Outfits.json", "player"), ("Data/preset_outfits.json", "old presets")
        ])).Single();
        var refreshed = Import(("manifest.json", Manifest(fashion.UniqueID, "7.6.0", null)), ("sample.dll", "new"),
            ("data/preset_outfits.json", "new presets")).Single();
        string data = Path.Combine(packages, refreshed.Key, "data");
        check(File.ReadAllText(Path.Combine(data, "Outfits.json")) == "player" &&
              File.ReadAllText(Path.Combine(data, "preset_outfits.json")) == "new presets",
              "Fashion Sense keeps player outfits and replaces packaged presets");

        if (OperatingSystem.IsWindows()) return; // Creating publication links may require Windows developer mode.
        string publication = Path.Combine(mods, "StarDuo");
        var current = Import(("manifest.json", Manifest("Sample.Framework", "1.12", null)), ("sample.dll", "final")).Single();
        check(File.ReadAllText(Path.Combine(publication, framework.Key, "sample.dll")) == "old" &&
            !Directory.Exists(Path.Combine(publication, current.Key)), "repeated updates never move active link targets");
        store = Open();
        store.ApplyBeforeGameStart();
        check(File.ReadAllText(Path.Combine(publication, current.Key, "sample.dll")) == "final"
            && !Directory.Exists(Path.Combine(publication, framework.Key))
            && File.ReadAllText(Path.Combine(library, "Removed", framework.Key, "unused.dll")) == "stale"
            && Directory.Exists(Path.Combine(library, "Removed", next.Package.Key))
            && Directory.Exists(Path.Combine(library, "Removed", outfits.Key))
            && Open().GetStates().All(x => !x.RequiresRestart && x.Package.ReplacedKeys is null),
            "publish new files, archive superseded packages once and clear restart state");
        store.ApplyBeforeGameStart();
    }

    private sealed class InterruptRead(byte[] data, Action interrupt) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            interrupt();
            return base.Read(buffer, offset, count);
        }
        public override int Read(Span<byte> buffer)
        {
            interrupt();
            return base.Read(buffer);
        }
    }
}
