using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

static void Refuse(Action change, string message)
{
    try { change(); }
    catch (InvalidOperationException) { Check(true, message); return; }
    throw new Exception(message);
}

var work = Directory.CreateTempSubdirectory("mod-recovery-");
try
{
    BundledSaveChecks.Run(work.FullName, Check);
    CheckpointChecks.Run(work.FullName, Check);
    StartupSkipChecks.Run(work.FullName, Check);
    StartupTrailChecks.Run(Check);
    StartupMemoryChecks.Run(work.FullName, Check);
    LaunchInterruptionChecks.Run(work.FullName, Check);
    StartupReportChecks.Run(work.FullName, Check);
    FeedbackChecks.Run(work.FullName, Check);
    FarmReportChecks.Run(work.FullName, Check);
    ExpansionPackages.CheckWarnings(work.FullName, Check);
    ExpansionRepairChecks.Run(work.FullName, Check);
    var library = Path.Combine(work.FullName, "Library");
    ModLibrary Open() => new(library, Path.Combine(work.FullName, "Mods"));
    var catalog = Open();
    using var stream = new MemoryStream();
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
    {
        void Add(string id, string? parent = null, params ModDependency[] dependencies)
        {
            if (parent is null) zip.CreateEntry(id + "/fake.dll");
            using var file = zip.CreateEntry(id + "/manifest.json").Open();
            JsonSerializer.Serialize(file, new
            {
                UniqueID = id, Name = id, Version = "1.0.0",
                EntryDll = parent is null ? "fake.dll" : null,
                ContentPackFor = parent is null ? null : new { UniqueID = parent },
                Dependencies = dependencies
            });
        }
        Add("Base");
        Add("Dependent", null, new ModDependency("base"));
        Add("Pack", "Dependent");
        Add("Optional", null, new ModDependency("Base", false));
        Add("Unrelated");
    }
    stream.Position = 0;
    var packages = catalog.ImportZip(stream);
    string Enabled() => string.Join(",", catalog.GetStates().Where(s => s.Package.Enabled)
        .Select(s => s.Package.UniqueID).Order(StringComparer.Ordinal));
    var original = Enabled();
    var failure = new ModLoadResult("BASE", "entry-failed", "EntryFailed", "test", "1.0.0");
    var launch = new ModLaunchRecord(1, "1", DateTime.UtcNow, false, false, false, "loading-mods",
        "Base", "interrupted", packages.Select(p => p.UniqueID).ToArray(), [failure]);
    ModPackage? Candidate(ModLaunchRecord record) => ModLibrary.RecoveryCandidate(record, catalog.GetStates());
    Check(Candidate(launch)?.UniqueID == "Base", "SMAPI entry failure with case-insensitive ID");
    Check(Candidate(launch with { Mods = [failure with { State = "api-failed" }] }) is not null, "API failure");
    Check(Candidate(launch with { Mods = [failure with { State = "failed", Reason = "Incompatible" }] }) is not null, "incompatible");
    foreach (string state in new[] { "observed", "initializing", "loaded", "content-pack" })
        Check(Candidate(launch with { Mods = [failure with { State = state, LastError = "error" }] }) is null, state);
    foreach (string reason in new[] { "MissingDependencies", "Duplicate" })
        Check(Candidate(launch with { Mods = [failure with { State = "failed", Reason = reason }] }) is null, reason);
    Check(Candidate(launch with { Mods = [failure, failure with { UniqueID = "Pack" }] }) is null, "ambiguous failures");
    Check(Candidate(launch with { Mods = [failure with { Version = "2.0.0" }] }) is null, "different version");
    Check(Candidate(launch with { SafeMode = true }) is null, "safe launch");
    Check(Candidate(launch with { SelectedIDs = [] }) is null, "not selected");
    var preview = catalog.PreviewDisable("Base");
    Check(Enabled() == original && preview.Length == 3, "preview does not change selection");
    catalog.SetEnabled("Pack", false);
    Refuse(() => catalog.DisableForRecovery("Base", preview), "reject stale preview");
    catalog.SetEnabled("Pack", true);
    catalog.DisableForRecovery("Base", catalog.PreviewDisable("Base"));
    Check(Enabled() == "Optional,Unrelated" && Candidate(launch) is null, "only transitive required dependents and packs disabled");
    catalog = Open();
    var undo = catalog.PreviewRecoveryUndo();
    Check(undo.Length == 3, "receipt survives restart");
    catalog.SetEnabled("Unrelated", false);
    Refuse(() => catalog.UndoRecovery(undo), "changed selection blocks stale undo");
    Check(Enabled() == "Optional", "stale undo preserves manual change");
    catalog.SetEnabled("Unrelated", true);
    catalog.UndoRecovery(catalog.PreviewRecoveryUndo());
    Check(Enabled() == original && Open().PreviewRecoveryUndo().Length == 0, "restore exact selection once");
    Check(packages.All(p => Directory.Exists(Path.Combine(library, "Packages", p.Key))), "all packages retained");
    File.WriteAllText(Path.Combine(library, "recovery-undo.json"), "{");
    Check(Open().PreviewRecoveryUndo().Length == 0, "damaged receipt does not block recovery");
}
finally { work.Delete(true); }
