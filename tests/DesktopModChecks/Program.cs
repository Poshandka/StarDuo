using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}
static void Refuse(Action test, string expected)
{
    try { test(); }
    catch (InvalidDataException e) when (e.Message.Contains(expected)) { Check(true, expected);return; }
    throw new Exception("Should refuse " + expected);
}
static MemoryStream Package(params (string Path, string Text)[] files)
{
    var result = new MemoryStream();
    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true))
        foreach (var (file, text) in files)
        {
            var entry = archive.CreateEntry(file);
            if (text == "link") entry.ExternalAttributes = unchecked((int)0xa1ff0000);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
    result.Position = 0;
    return result;
}
static string Mod(string id, string version = "1.0.0") => JsonSerializer.Serialize(new
{
    UniqueID = id, Name = id, Version = version, ContentPackFor = new { UniqueID = "Sample.Framework" }
});

var work = Directory.CreateTempSubdirectory("mod-sources-");
try
{
    BundledModChecks.Run(work.FullName, Check, Package);
    Compatibility.Run(work.FullName, Check);
    BabyPigChecks.Run(work.FullName, Check);
    UpdateChecks.Run(work.FullName, Check, Package);
    string library = Path.Combine(work.FullName, "Library");
    ModLibrary OpenLibrary() => new(library, Path.Combine(work.FullName, "Mods"), new ImportLimits(50,4096,512));
    var mods = OpenLibrary();
    var combined = Package(
        ("StardewValley/cinderbox-internal/manifest.json", "android"),
        ("StardewValley/smapi-internal/manifest.json", "loader"),
        ("StardewValley/desktop/GameFiles/Content/large", new string('a',2048)),
        ("StardewValley/desktop/Saves/Farmer/manifest.json", "private"),
        ("StardewValley/mobile/Mods/Mobile/manifest.json", Mod("Wrong.Platform")),
        ("StardewValley/desktop/Mods/.Disabled/manifest.json", Mod("Inactive.Mod")),
        ("StardewValley/desktop/Mods/One/manifest.json", Mod("Test.One")),
        ("StardewValley/desktop/Mods/One/config.json", "{}"),
        ("StardewValley/desktop/Mods/Group/Two/manifest.json", Mod("Test.Two")));
    var imported = mods.ImportZip(combined);
    Check(imported.Select(p => p.UniqueID).Order().SequenceEqual(["Test.One","Test.Two"]), "desktop only");
    string config = Path.Combine(library, "Packages", imported.Single(p => p.UniqueID == "Test.One").Key, "config.json");
    Check(File.ReadAllText(config) == "{}", "preserve mod settings");
    mods.SetEnabled("Test.One", false);
    const string edited = """{"zoom":125}""";
    File.WriteAllText(config, edited);
    mods = OpenLibrary();
    var skipped = new List<ModPackage>();
    combined.Position=0;
    Check(mods.ImportMissing(combined, skipped).Count == 0 && skipped.Count == 2 &&
        !skipped.Single(p => p.UniqueID=="Test.One").Enabled, "repeat import keeps versions and choices");
    Check(File.ReadAllText(config) == edited, "reopening and reimporting preserves local config");

    var duplicates = new List<ModImportDuplicate>();
    string before = File.ReadAllText(Path.Combine(library, "catalog.json"));
    var versions = Package(("One/manifest.json",Mod("test.one","2.2-alpha")),("Two/manifest.json",Mod("Test.Two")));
    Check(mods.ImportMissingWithDetails(versions, duplicates).Count == 0 && duplicates.Count == 2,"duplicate summary count");
    var changed = duplicates.Single(x=> !x.SameVersion);
    Check(changed.Installed.UniqueID == "Test.One" && !changed.Installed.Enabled && changed.ToString().Contains("1.0.0") &&
        changed.ToString().Contains("2.2-alpha") && duplicates.Single(x=>x.SameVersion).ToString().Contains("同版本"),"same/different versions");
    versions.Position=0;
    Refuse(()=>mods.ImportZip(versions),"已安装");
    var collision = Package(("A/manifest.json",Mod("Other.Id")),("B/manifest.json",Mod("OTHER.id","2.1.0")));
    Refuse(()=>mods.ImportMissingWithDetails(collision, duplicates),"2.1.0");
    Check(before == File.ReadAllText(Path.Combine(library,"catalog.json")) && duplicates.Count == 2, "no catalog mutation");

    Check(mods.ImportZip(Package((@"DESKTOP\mods\Pack\manifest.json",Mod("Test.Three")),
        ("mobile/Mods/Bad/manifest.json","bad"))).Single().UniqueID=="Test.Three", "case and separator normalization");
    Check(mods.ImportZip(Package(("Mods/A/manifest.json",Mod("Test.Four")),("Saves/x/manifest.json","bad")))
        .Single().UniqueID=="Test.Four", "desktop folder contents");
    Check(mods.ImportZip(Package(("Pack/manifest.json", Mod("Test.Single")),
        ("Pack/assets/desktop/Mods/icon.png","x"))).Single().UniqueID=="Test.Single", "normal mod with asset subtree");
    Refuse(()=>mods.ImportZip(Package(("mobile/Mods/A/manifest.json",Mod("Test.Bad")))), "desktop/Mods");
    Refuse(()=>mods.ImportZip(Package(("AndroidManifest.xml","manifest"),("classes.dex","dex"))), "Android");
    Refuse(()=>mods.ImportZip(Package(("desktop/Mods/valid/manifest.json", Mod("Test.Bad")), ("mobile/../payload","x"))),"不安全");
    Refuse(()=>mods.ImportZip(Package(("desktop/Mods/A/manifest.json", Mod("Test.Bad")), ("desktop/Mods/A/a","link"))),"特殊文件");
    Refuse(()=>mods.ImportZip(Package(("desktop/Mods/big",new string('x', 800)))),"大小上限");
    Refuse(()=>mods.ImportZip(Package(("desktop/Mods/a","x"),("desktop/Mods/A","y"))),"重复");
    Refuse(()=>mods.ImportZip(Package(("root/desktop/Mods/a","x"),("second/desktop/Mods/a","x"))),"多个");
    Check(mods.GetStates().Count==5 && !Directory.EnumerateDirectories(library,".import-*").Any(), "no partial import");
    var profile = work.CreateSubdirectory("StardewValley");
    profile.CreateSubdirectory("mobile/Mods");
    Refuse(()=>DesktopModSource.FolderPrefix(profile.FullName), "desktop/Mods");
    profile.CreateSubdirectory("DESKTOP/Mods");
    Check(DesktopModSource.FolderPrefix(profile.FullName) == "DESKTOP/Mods" &&
        DesktopModSource.FolderPrefix(Path.Combine(profile.FullName, "DESKTOP"))=="Mods", "folder picker preserves exact spelling");
    if (!OperatingSystem.IsWindows())
    {
        var bad = work.CreateSubdirectory("Linked");
        Directory.CreateSymbolicLink(Path.Combine(bad.FullName, "desktop"), profile.FullName);
        Refuse(()=>DesktopModSource.FolderPrefix(bad.FullName), "原始目录");
    }
}
finally { work.Delete(true); }
