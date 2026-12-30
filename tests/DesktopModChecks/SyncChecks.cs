using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using StarDuo.ModLibrary;
using static StarDuo.ModLibrary.ModSyncScope;

internal static class SyncChecks
{
    public static void Run(string root, Action<bool,string> check, Func<(string Path, string Text)[], MemoryStream> zip)
    {
        string Folder(string name) => Path.Combine(root, "Sync", name);
        string cloud = Folder("Cloud");
        ModLibrary Open(string name) => new(Path.Combine(Folder(name), "ModLibrary"), Path.Combine(Folder(name), "Game", "Mods"),
            filesFolder: Path.Combine(Folder(name), "Mods"));
        var a = Open("A");
        var b = Open("B");
        string Manifest(string id, string version) => JsonSerializer.Serialize(new
        {
            UniqueID = id, Name = id, Version = version, ContentPackFor = new { UniqueID = "Demo.Framework" }
        });
        void Install(ModLibrary lib, string id, string version, string value, string setting)
        {
            using var stream = zip([("manifest.json", Manifest(id, version)), ("assets/file.txt", value), ("config.json", setting)]);
            lib.ImportZip(stream);
        }
        void Rejected(Action action, string message)
        {
            try { action(); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or OperationCanceledException)
            { check(true, message); return; }
            throw new Exception("Expected refusal: " + message);
        }
        ModPackage Get(ModLibrary lib, string id) => lib.GetStates().Single(p => p.Package.UniqueID == id).Package;
        string PathFor(string name, ModLibrary lib, string id, string file)
        {
            string key = Get(lib, id).Key;
            string folder = Directory.EnumerateDirectories(Path.Combine(Folder(name), "Mods"))
                .Single(p => File.ReadAllText(Path.Combine(p, ".starduo-package")) == key);
            return Path.Combine(folder, file);
        }
        string Read(string name, ModLibrary lib, string id, string path) => File.ReadAllText(PathFor(name, lib, id, path));
        const string x = "Demo.一";
        const string id = "Demo.Alpha", other = "Demo.Beta", extra = "Demo.Local", config = "config.json", body = "assets/file.txt";
        const string one = "{\"key\":1}", two = "{\"key\":2}";
        Install(a, id, "2", x, two);
        Install(a, other, "1", "B", one);
        Install(b, id, "1", "A", one);
        Install(b, extra, "1", "local", one);
        b.SetEnabled(id, false);
        File.WriteAllText(PathFor("A", a, id, ".private"), "local");
        File.WriteAllText(PathFor("A", a, id, "debug.log"), "local");
        Rejected(() => a.SendSnapshot(cloud, 0), "sync off by default");
        Rejected(() => a.SendSnapshot(Path.Combine(Folder("A"), "Mods"), Both), "reject sync into own inbox");
        Rejected(() => a.SendSnapshot(cloud, Both, new CancellationToken(true)), "cancel before export");
        string mods = a.SendSnapshot(cloud, Mods);
        using (var z = ZipFile.OpenRead(mods))
        {
            check(z.Entries.Count == 5 && z.Entries.All(e => e.Name != config && !e.Name.StartsWith('.') && e.Name != "debug.log"),
                "Mod-only omits settings, receipts, logs and hidden data");
            using var json = JsonDocument.Parse(z.GetEntry("StarDuo.json")!.Open());
            check(json.RootElement.GetProperty("Mods")[0].GetProperty("Enabled").ValueKind == JsonValueKind.Null,
                "Mod-only does not transmit selection");
        }
        string settings = a.SendSnapshot(cloud, Settings);
        using (var z = ZipFile.OpenRead(settings))
            check(z.Entries.Count == 3 && z.Entries.All(e => e.Name == config || e.Name == "StarDuo.json"),
                "settings-only does not send program files");
        Rejected(() => b.CompareSnapshot(mods, Both), "reject mismatched scope");
        var skip = b.CompareSnapshot(settings, Settings);
        check(skip.Skipped.Length == 2 && skip.Changes.Length == 0, "settings skip other versions and missing mods");
        var pending = b.CompareSnapshot(mods, Mods);
        check(pending.Replacements == 1 && pending.Changes.Length == 2 && Get(b, id).Version == "1",
            "comparison is read-only and distinguishes replacements");
        File.WriteAllText(PathFor("B", b, id, config), two);
        Rejected(() => b.ReceiveSnapshot(pending), "local edit after comparison stops publication");
        File.WriteAllText(PathFor("B", b, id, config), one);
        Rejected(() => b.ReceiveSnapshot(pending, new CancellationToken(true)), "cancel leaves original catalog");
        b.ReceiveSnapshot(b.CompareSnapshot(mods, Mods));
        check(Get(b, id).Version == "2" && Read("B", b, id, body) == x && Read("B", b, id, config) == one &&
            !Get(b, id).Enabled && !Get(b, other).Enabled && Read("B", b, extra, body) == "local",
            "Mod-only retains existing settings, local-only items and leaves additions disabled");
        string original = Directory.GetFiles(Path.Combine(Folder("B"), "Mod同步备份"), "*.sdsync").Single();
        b.ReceiveSnapshot(b.CompareSnapshot(settings, Settings));
        b = Open("B");
        check(Read("B", b, id, config) == two && Get(b, id).Enabled && Get(b, other).Enabled &&
            Read("B", b, id, body) == x, "configuration and activation persist after reopening");
        string full = a.SendSnapshot(cloud, Both);
        check(b.CompareSnapshot(full, Both).Unchanged == 2, "repeat compare needs no installation");
        b.ReceiveSnapshot(b.CompareSnapshot(original, Both));
        check(Read("B", b, id, config) == one && Read("B", b, id, body) == "A" && !Get(b, id).Enabled,
            "restore pre-sync generation and flags");
        b.ReceiveSnapshot(b.CompareSnapshot(full, Both));
        b.ApplyBeforeGameStart();
        check(Get(b, id).Version == "2" && Read("B", b, id, body) == x && Read("B", b, id, config) == two,
            "combined snapshot survives SMAPI activation");
        File.WriteAllText(PathFor("B", b, id, body), "edited");
        File.WriteAllText(PathFor("B", b, id, config), one);
        b.SetEnabled(other, false);
        var back = b.SendSnapshot(cloud, Both);
        a.ReceiveSnapshot(a.CompareSnapshot(back, Settings));
        check(Read("A", a, id, body) == x && Read("A", a, id, config) == one && !Get(a, other).Enabled && a.GetStates().Count == 2,
            "settings-only from combined snapshot cannot install code or missing packages");
        a.ReceiveSnapshot(a.CompareSnapshot(back, Mods));
        check(Read("A", a, id, body) == "edited" && !Get(a, other).Enabled && !Get(a, extra).Enabled,
            "reverse direction also updates a same-version file");
        a.Remove(extra);
        check(a.CompareSnapshot(back, Both).Skipped.Length == 1, "pending deletion is never reversed");
        var link = PathFor("B", b, id, "linked");
        File.CreateSymbolicLink(link, PathFor("B", b, id, body));
        Rejected(() => b.SendSnapshot(cloud, Both), "reject links during publication");
        File.Delete(link);
        string broken = b.SendSnapshot(cloud, Both);
        var plan = a.CompareSnapshot(broken, Both);
        File.AppendAllText(broken, "damaged");
        Rejected(() => a.ReceiveSnapshot(plan), "changed source after approval must fail");
        string Crafted(params (string Path, string Text)[] files)
        {
            using var bytes = zip(files);
            string path = Path.Combine(cloud, "StarDuo-" + Convert.ToHexString(SHA256.HashData(bytes.ToArray())) + ".sdsync");
            File.WriteAllBytes(path, bytes.ToArray());
            return path;
        }
        string index = JsonSerializer.Serialize(new { Format=1, Scope=3, Mods=new[] {
            new {Id=id,Version="2",Enabled=true},new {Id=other,Version="1",Enabled=true} } });
        Rejected(() => b.CompareSnapshot(Crafted(("StarDuo.json",index),("../bad","file")), Both), "reject archive traversal");
        Rejected(() => b.CompareSnapshot(Crafted(("StarDuo.json",index),("0/link","link")), Both), "reject archive links");
        Rejected(() => b.CompareSnapshot(Crafted(("StarDuo.json",index),("0/Config.json",one),("0/config.json",two)), Settings),
            "reject duplicate config names");
        string bad = Crafted(("StarDuo.json",index),("0/config.json",two),("1/config.json","{"));
        string before = Get(b, id).Key;
        Rejected(() => b.ReceiveSnapshot(b.CompareSnapshot(bad, Settings)), "reject invalid configuration in second package");
        check(Get(b, id).Key == before && Read("B", b, id, config) == one && !Get(b, other).Enabled,
            "partial failure cannot publish even the first package");
        string wrong = Crafted(("StarDuo.json",index),("0/manifest.json",Manifest("Different", "2")),("1/manifest.json",Manifest(other, "1")));
        Rejected(() => b.ReceiveSnapshot(b.CompareSnapshot(wrong, Mods)), "manifest must match advertised mod identity");
        check(!Directory.EnumerateFiles(cloud, "*.partial").Any(), "unfinished snapshots are not exposed");
    }
}
