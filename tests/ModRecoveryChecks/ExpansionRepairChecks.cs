using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class ExpansionRepairChecks
{
    internal static void Run(string work, Action<bool, string> check)
    {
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
