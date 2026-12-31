using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class ExpansionRepairChecks
{
    private static void CheckComponentTranslations(string work, Action<bool, string> check)
    {
        foreach (var (id, version, dll) in new[] {
            ("FlashShifter.SVECode", "1.15.11", true), ("Rafseazz.RSVCC", "2.5.17", false) })
        {
            const string entry = "StardewValleyExpanded.dll";
            string root = Path.Combine(work, id);
            var lib = new ModLibrary(root, root + "-active");
            var skipped = new List<ModImportDuplicate>();
            var changed = new List<ModImportDuplicate>();

            MemoryStream Pack(bool donor, string original = "base", string? locale = null,
                bool wrongComponent = false, string? donorVersion = null)
            {
                var bytes = new MemoryStream();
                using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                {
                    void Add(string name, object value)
                    {
                        using var file = zip.CreateEntry("Fixture/" + name).Open();
                        JsonSerializer.Serialize(file, value);
                    }
                    string assembly = wrongComponent ? "Other.dll" : entry;
                    string owner = wrongComponent ? "Example.Other" : "PeacefulEnd.CustomCompanions";
                    Add("manifest.json", new { UniqueID = id, Name = id, Version = donorVersion ?? version,
                        EntryDll = dll ? assembly : null, ContentPackFor = dll ? null : new { UniqueID = owner } });
                    Add(dll ? assembly : "content.json", new { donor });
                    Add("config.json", new { donor });
                    Add("i18n/default.json", new { intro = original });
                    if (locale != null) Add("i18n/" + locale + ".json", new { intro = "你好" });
                }
                bytes.Position = 0;
                return bytes;
            }

            string FileOf(ModPackage p, string name) => Path.Combine(root, "Packages", p.Key, name);
            var first = lib.ImportZip(Pack(false)).Single();
            lib.SetEnabled(id, false);
            check(lib.ImportMissingWithDetails(Pack(true, locale: "zh"), skipped).Count == 0
                && lib.ImportOrUpdate(Pack(true, "changed", "zh"), skipped, changed).Count == 0
                && changed.Count == 0, id + " ignores scans and incompatible source text");
            check(lib.ImportOrUpdate(Pack(true, locale: "zh", donorVersion: "1.0.0"), skipped, changed).Count == 0
                && changed.Count == 0, id + " rejects an older donor even with identical defaults");
            var other = new ModLibrary(root + "-other", root + "-other-active");
            other.ImportZip(Pack(false, wrongComponent: true));
            check(other.ImportOrUpdate(Pack(true, locale: "zh", wrongComponent: true), skipped, changed).Count == 0
                && changed.Count == 0, id + " requires the known entry or owner even if both manifests agree");
            var result = lib.ImportOrUpdate(Pack(true, locale: "zh"), skipped, changed);
            check(result.Count == 1 && changed.Single().UpdateLabel.Contains("补入简体中文"), id + " accepts manual matching translation");
            var current = result.Single();
            check(!current.Enabled && current.Version == version && File.Exists(FileOf(current, "i18n/zh.json"))
                && new[] { "config.json", "i18n/default.json", dll ? entry : "content.json" }.All(name =>
                    File.ReadAllBytes(FileOf(current, name)).SequenceEqual(File.ReadAllBytes(FileOf(first, name)))),
                id + " preserves installed files and selection");
            File.Move(FileOf(current, "i18n/zh.json"), FileOf(current, "i18n/zh-CN.json"));
            check(lib.ImportOrUpdate(Pack(true, locale: "zh"), skipped, changed).Count == 0 && changed.Count == 1,
                id + " preserves regional translation");
        }
    }

    private static void FishSheetRepair(string work, Action<bool, string> check)
    {
        const string id = "shekurika.WaterFish", sheet = "assets/.VFStatue.png", map = "assets/statue.tmx";
        string? source = Environment.GetEnvironmentVariable("STARDUO_TEST_FISH_PACKAGE");
        string root = Path.Combine(work, "fish-repair");
        var store = new ModLibrary(root, root + "-active");
        var skipped = new List<ModImportDuplicate>();
        var changed = new List<ModImportDuplicate>();
        string PathOf(ModPackage p, string file) => Path.Combine(root, "Packages", p.Key, file);
        byte[] Asset(string relative) => source == null ? new byte[] { 1 } : File.ReadAllBytes(Path.Combine(source, relative));
        MemoryStream Pack(bool donor, bool corrupt = false)
        {
            var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Put(string name, byte[] value)
                {
                    using var file = zip.CreateEntry("Fixture/" + name).Open();
                    file.Write(value);
                }
                Put("manifest.json", JsonSerializer.SerializeToUtf8Bytes(new { UniqueID = id, Version = "0.4.2",
                    Name = "Visible Fish", EntryDll = "showFishInWater.dll" }));
                Put("showFishInWater.dll", new byte[] { donor ? (byte)2 : (byte)1 });
                Put("config.json", JsonSerializer.SerializeToUtf8Bytes(new { donor }));
                Put(map, Asset(map));
                if (donor)
                {
                    var data = Asset(sheet);
                    if (corrupt) data[0] ^= 1;
                    Put(sheet, data);
                }
            }
            bytes.Position = 0;
            return bytes;
        }
        bool Warning() => store.GetManagementStates().Single().PackageWarning.Contains("雕像贴图");
        var old = store.ImportZip(Pack(false)).Single();
        store.SetEnabled(id, false);
        check(Warning() && store.ImportMissingWithDetails(Pack(true), skipped).Count == 0 &&
            store.ImportOrUpdate(Pack(true, true), skipped, changed).Count == 0 && changed.Count == 0,
            "missing fish sheet needs a verified manual supplement");
        if (source == null) return;
        var current = store.ImportOrUpdate(Pack(true), skipped, changed).Single();
        check(!current.Enabled && !Warning() && changed.Single().UpdateLabel.Contains("补入雕像贴图")
            && !File.Exists(PathOf(old, sheet)) && File.ReadAllBytes(PathOf(current, sheet)).SequenceEqual(Asset(sheet))
            && new[] { "config.json", map, "showFishInWater.dll" }.All(file =>
                File.ReadAllBytes(PathOf(current, file)).SequenceEqual(File.ReadAllBytes(PathOf(old, file)))),
            "only add the matching sheet and preserve the selected version, settings and code");
        File.WriteAllBytes(PathOf(current, sheet), new byte[] { 42 });
        check(store.ImportOrUpdate(Pack(true), skipped, changed).Count == 0 && File.ReadAllBytes(PathOf(current, sheet))[0] == 42,
            "keep the local fish sheet");
        File.Delete(PathOf(current, sheet));
        File.AppendAllText(PathOf(current, map), " ");
        check(store.ImportOrUpdate(Pack(true), skipped, changed).Count == 0 && changed.Count == 1,
            "do not patch an altered map");
    }

    internal static void Run(string work, Action<bool, string> check)
    {
        CheckComponentTranslations(work, check);
        FishSheetRepair(work, check);
        // Windows packs can include uppercase filenames which Fashion Sense
        // opens directly instead of using SMAPI's case-resolving content API.
        foreach (bool known in new[] { true, false })
        {
            using var incoming = new MemoryStream();
            using (var zip = new ZipArchive(incoming, ZipArchiveMode.Create, true))
            {
                using (var output = zip.CreateEntry("Mod/manifest.json").Open())
                    JsonSerializer.Serialize(output, new { UniqueID="Jedone.halloweenhatpack",
                        Version=known ? "1.0.0" : "1.0.1", Name="Fixture",
                        ContentPackFor=new { UniqueID="PeacefulEnd.FashionSense" } });
                zip.CreateEntry("Mod/Hats/Example/Hat.json").Open().Dispose();
                using var png = zip.CreateEntry("Mod/Hats/Example/Hat.png").Open();
                png.WriteByte(42);
            }
            incoming.Position = 0;
            string packRoot = Path.Combine(work, "hat-case-" + known);
            var imported = new ModLibrary(packRoot, packRoot + "-mods").ImportZip(incoming).Single();
            var files = Directory.GetFiles(Path.Combine(packRoot,"Packages",imported.Key,"Hats","Example"));
            string expected = known ? "hat" : "Hat";
            check(files.Length == 2 && files.Any(f => Path.GetFileName(f) == expected + ".json")
                && File.ReadAllBytes(files.Single(f => Path.GetFileName(f) == expected + ".png")).SequenceEqual(new byte[]{42}),
                known ? "known Fashion Sense pack has lowercase image and metadata" : "unknown Fashion Sense revision unchanged");
        }
        {
            // No real mod assemblies or artwork. Verify restore from local resources
            // when the optional framework isn't in the initial library.
            const string framework = "leroymilo.FurnitureFramework";
            const string owner = "Example.Furniture";
            string bundle = Path.Combine(work, "offline");
            var optional = Directory.CreateDirectory(Path.Combine(bundle, "OptionalModSupport"));
            var library = new ModLibrary(Path.Combine(work, "lazy"), Path.Combine(work, "lazy-active"));
            static MemoryStream MakeFixture(string id, string version)
            {
                var archive = new MemoryStream();
                using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
                {
                    using var stream = zip.CreateEntry("manifest.json").Open();
                    JsonSerializer.Serialize(stream, new { Name = "Example", UniqueID = id, Version = version,
                        ContentPackFor = new { UniqueID = id == owner ? framework : "Example.Other" } });
                }
                archive.Position = 0;
                return archive;
            }
            File.WriteAllBytes(Path.Combine(optional.FullName, "FurnitureFramework.3.3.0.zip"),
                MakeFixture(framework, "3.3.0").ToArray());
            library.ImportZip(MakeFixture(owner, "1.0.0"));
            library.SetEnabled(owner, false);
            library.InstallBundledFrameworks(bundle);
            check(library.GetStates().Count == 1, "No automatic installation for an unchecked pack");
            library.SetEnabled(owner, true);
            check(library.GetStates().Single(p => p.Package.UniqueID == framework).Package.Enabled,
                "Enabling a pack restores its local framework without a network request");
            library.SetEnabled(framework, false);
            library.SetEnabled(owner, true);
            library.InstallBundledFrameworks(bundle);
            check(library.GetStates().Count == 2 && library.GetStates().All(p => p.Package.Enabled),
                "Repeated enable is idempotent");
            var other = new ModLibrary(Path.Combine(work, "prior"), Path.Combine(work, "prior-active"));
            other.ImportZip(MakeFixture(framework, "4.0.0"));
            other.InstallBundledFrameworks(bundle);
            other.ImportZip(MakeFixture(owner, "1.0.0"));
            check(other.GetStates().Single(p => p.Package.UniqueID == framework).Package.Version == "4.0.0",
                "Existing optional framework wins");
        }
        string root = Path.Combine(work, "repair");
        var lib = new ModLibrary(root, Path.Combine(work, "repair-active"));
        const string id = "Rafseazz.RSVCP";
        string Resolve(ModPackage p, string path) => Path.Combine(root, "Packages", p.Key, path);

        // Non-playable identification bytes. No samples or audio assets.
        var header = new byte[58];
        "OggS"u8.CopyTo(header);
        header[5] = 2; header[26] = 1; header[27] = 30; header[28] = 1;
        "vorbis"u8.CopyTo(header.AsSpan(29));
        MemoryStream Archive(string version, bool incoming, string language = "中文", string baseText = "original")
        {
            var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Add(string name, object value)
                {
                    using var s = zip.CreateEntry("CP/" + name).Open();
                    if (value is byte[] raw) s.Write(raw);
                    else JsonSerializer.Serialize(s, value);
                }
                Add("manifest.json", new { UniqueID=id, Version=version, Name=incoming ? "changed" : "original",
                    ContentPackFor=new { UniqueID="Pathoschild.ContentPatcher" } });
                Add("config.json", new { Keep=!incoming });
                Add("i18n/default.json", new { a=baseText });
                Add("content.json", new { Author=incoming ? "different" : "local" });
                Add("Data/Music.json", new { Changes = new[] { new { Action = "EditData", Target = "Data/AudioChanges",
                    Entries = new { Test = new { FilePaths = new[] { "Keep", "New", "Invalid" }
                        .Select(s => "{{AbsoluteFilePath: Assets/Music/" + s + ".ogg}}") } } } } });
                Add("Assets/Music/Keep.ogg", incoming ? header : new byte[] { 72 });
                if (incoming)
                {
                    Add("i18n/zh.json", new { a=language });
                    Add("Assets/Music/New.ogg",header);
                    Add("Assets/Music/Invalid.ogg",new byte[58]);
                    Add("Assets/Music/Extra.ogg",header);
                    Add("SideLoad.dll",new byte[2]);
                }
            }
            bytes.Position = 0;
            return bytes;
        }
        var initial=lib.ImportZip(Archive("2.5.18",false)).Single();
        lib.SetEnabled(id,false);
        var skipped=new List<ModImportDuplicate>(); var changed=new List<ModImportDuplicate>();
        check(lib.ImportMissingWithDetails(Archive("2.5.17",true),skipped).Count==0,
            "Unattended scans never supplement packages");
        check(lib.ImportOrUpdate(Archive("2.5.16",true),skipped,changed).Count==0,
            "Unknown earlier versions are skipped");
        var next=lib.ImportOrUpdate(Archive("2.5.17",true),skipped,changed).Single();
        check(!next.Enabled && next.Version=="2.5.18" && next.Key!=initial.Key && next.Name=="original"
            && changed.Single().UpdateLabel.Contains("补入 1 个") && !File.Exists(Resolve(initial,"Assets/Music/New.ogg")),
            "Explicit matching 2.5.17 supplement keeps active package and selection intact");
        check(File.ReadAllBytes(Resolve(next,"Assets/Music/New.ogg")).SequenceEqual(header)
            && File.ReadAllBytes(Resolve(next,"Assets/Music/Keep.ogg")).SequenceEqual(new byte[]{72})
            && new[]{"i18n/zh.json", "Assets/Music/Invalid.ogg", "Assets/Music/Extra.ogg","SideLoad.dll"}
                .All(f=>!File.Exists(Resolve(next,f)))
            && new[]{"config.json","manifest.json","content.json"}.All(f=>File.ReadAllBytes(Resolve(initial,f)).SequenceEqual(File.ReadAllBytes(Resolve(next,f)))),
            "Only missing, referenced Vorbis candidates cross versions");
        check(lib.ImportOrUpdate(Archive("2.5.18",true,baseText:"different"),skipped,changed).Count==0,
            "Mismatched default text cannot supply a translation");
        var translated=lib.ImportOrUpdate(Archive("2.5.18",true),skipped,changed).Single();
        check(changed.Last().UpdateLabel.Contains("简体中文") && !translated.Enabled
            && JsonDocument.Parse(File.ReadAllText(Resolve(translated,"i18n/zh.json"))).RootElement.GetProperty("a").GetString()=="中文"
            && File.Exists(Resolve(translated,"Assets/Music/New.ogg")), "Same version adds only the missing locale");
        check(lib.ImportOrUpdate(Archive("2.5.18",true,"other"),skipped,changed).Count==0 && changed.Count==2,
            "An installed locale is never overwritten and repeats are idempotent");
    }
}
