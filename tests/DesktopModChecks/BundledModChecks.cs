using System.Text.Json;
using StarDuo.ModLibrary;

internal static class BundledModChecks
{
    internal static void Run(string root, Action<bool, string> check,
        Func<(string Path, string Text)[], MemoryStream> package)
    {
        var bundle = Path.Combine(root, "app");
        var store = Path.Combine(root, "bundle-library");
        var folder = Directory.CreateDirectory(Path.Combine(bundle, "FrameworkMods")).FullName;
        ModLibrary Open() => new(store, Path.Combine(root, "scanned"));
        MemoryStream Pack(string id, string config = "pc", string version = "1.0") =>
            package([(id + "/manifest.json", JsonSerializer.Serialize(new {
                Name = id, UniqueID = id, Version = version, ContentPackFor = new { UniqueID = "Example.Loader" }
            })), (id + "/config.json", config)]);
        void Ship(string id, MemoryStream zip) => File.WriteAllBytes(Path.Combine(folder, id + ".zip"), zip.ToArray());
        var lib = Open();
        var original = lib.ImportZip(Pack("Test.P000","device","2.0")).Single();
        lib.SetEnabled(original.UniqueID, false);
        lib.ImportZip(Pack("Test.P001","custom","1.0"));
        for (int i = 0; i < 200; i++)
        {
            string id = $"Test.P{i:000}";
            Ship(id, Pack(id));
        }
        Ship("Test.P045", new MemoryStream([1,2,3]));
        Ship("Test.P099", package([("folder/manifest.json","{")]));
        Ship("Test.P155", Pack("Other.Id"));
        Ship("Test.P187", package([("folder/manifest.json","{\"UniqueID\":42}")]));
        lib.InstallBundledFrameworks(bundle);
        check(lib.InvalidBundleIds.SequenceEqual(new[] { "Test.P045", "Test.P099", "Test.P155", "Test.P187" })
            && lib.AddedFromBundle == 194, "failed archive IDs and new installs reported separately");
        var states = lib.GetStates();
        check(states.Count == 196 && states.Count(s => s.Package.Enabled) == 1, "batch skips four invalid packages and keeps unrelated choices");
        string Config(ModPackage item) => File.ReadAllText(Path.Combine(store, "Packages", item.Key, "config.json"));
        check(Config(original) == "device" && states.Single(s => s.Package.UniqueID == original.UniqueID).Package.Key == original.Key &&
            Config(states.Single(s => s.Package.UniqueID == "Test.P001").Package) == "custom" &&
            Config(states.Single(s => s.Package.UniqueID == "Test.P199").Package) == "pc", "installed packages and both config sources retained");
        var catalog = File.ReadAllBytes(Path.Combine(store,"catalog.json"));
        lib = Open();
        lib.InstallBundledFrameworks(bundle);
        check(catalog.SequenceEqual(File.ReadAllBytes(Path.Combine(store,"catalog.json"))), "idempotent even when retrying failed archives");
        foreach (string id in new[] {"Test.P045", "Test.P099", "Test.P155", "Test.P187"}) Ship(id, Pack(id));
        lib = Open();
        lib.InstallBundledFrameworks(bundle);
        check(lib.AddedFromBundle == 4 && lib.InvalidBundleIds.Length == 0 && lib.GetStates().Count == 200 && !Directory.EnumerateDirectories(store,".import-*").Any(), "corrected archives imported on next launch without staging leftovers");
        lib.Remove("Test.P045");
        lib.ApplyBeforeGameStart();
        lib = Open();
        lib.InstallBundledFrameworks(bundle);
        check(lib.GetStates().Count == 199 && lib.GetStates().All(s => s.Package.UniqueID != "Test.P045"),
            "explicit removal survives an app update");
    }
}
