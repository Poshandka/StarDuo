using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;
using Library = StarDuo.ModLibrary.ModLibrary;

var dir = Directory.CreateTempSubdirectory("sd147-");
var path = dir.FullName;
string mods = Path.Combine(path,"Mods"), lib = Path.Combine(path,"ModLibrary"), game = Path.Combine(path,"Game","Mods");
Library Open(bool visible = true) => new(lib, game, filesFolder:visible ? mods : null);
string Folder(string key) => Directory.GetDirectories(mods).Single(f => File.Exists(Path.Combine(f,".starduo-package")) && File.ReadAllText(Path.Combine(f,".starduo-package")) == key);
void Check(bool pass, string name)
{
    if (!pass) throw new InvalidDataException(name);
    Console.WriteLine("PASS " + name);
}
MemoryStream Bundle(int start, int count = 1, string version = "1.0.0")
{
    var result = new MemoryStream();
    using (var zip = new ZipArchive(result, ZipArchiveMode.Create,true))
    {
        for(int i = start; i < start + count; i++)
        {
            string name = i switch { 0 or 1 => "同名", 2 => "../危险/目录", 3 => "已导入", _ => "包 " + i };
            var manifest = new { Name=name, Author="QA", UniqueID="QA.M" + i, Version=version,
                ContentPackFor=new {UniqueID="QA.Framework"} };
            using(var writer = new StreamWriter(zip.CreateEntry(i+"/manifest.json").Open()))
                writer.Write(JsonSerializer.Serialize(manifest));
            using(var writer = new StreamWriter(zip.CreateEntry(i+"/config.json").Open())) writer.Write("{}");
        }
    }
    result.Position=0;
    return result;
}
try
{
    var old = Open(false);
    var entries = old.ImportZip(Bundle(0,36));
    string key = entries[0].Key;
    old.SetEnabled("QA.M1",false);
    old.ApplyBeforeGameStart();
    Directory.CreateDirectory(Path.Combine(mods,"同名"));
    File.WriteAllText(Path.Combine(mods,"同名","local.txt"),"keep");
    var main=Open();
    Check(main.GetStates().Count==36 && entries.All(p=>main.IsInstalledFolder(Folder(p.Key))), "36 legacy packages in Files");
    Check(Directory.GetDirectories(Path.Combine(lib,"Packages")).Length==0 && Directory.GetDirectories(mods).Length==37,"single copy");
    Check(File.ReadAllText(Path.Combine(mods,"同名","local.txt"))=="keep" && !main.IsInstalledFolder(Path.Combine(mods,"同名")), "name conflict preserves local file");
    Check(!Directory.Exists(Path.Combine(path,"危险")) && !Directory.Exists(Path.Combine(mods,"已导入")),"no traversal or reserved name");
    main.ApplyBeforeGameStart();
    string Link(string k) => Path.Combine(game,"StarDuo",k);
    Check(!Directory.Exists(Link(entries[1].Key)) && File.Exists(Path.Combine(Link(key),"manifest.json")), "inactive visible, enabled relinked");
    string edit = "{\"test\":1}";
    File.WriteAllText(Path.Combine(Folder(key),"config.json"),edit);
    Check(File.ReadAllText(Path.Combine(Link(key),"config.json"))==edit,"config is live");
    Directory.Move(Folder(key), Path.Combine(mods,"重命名"));
    main=Open();
    main.ApplyBeforeGameStart();
    Check(File.ReadAllText(Path.Combine(Link(key),"config.json"))==edit,"reopen after rename");
    var all = main.ImportZip(Bundle(36,164));
    Check(all.Count==164 && Open().GetStates().Count==200 && Directory.GetDirectories(mods).Count(main.IsInstalledFolder)==200, "200 packages remain distinct");
    var updates = new List<ModImportDuplicate>();
    var newer = main.ImportOrUpdate(Bundle(0,1,"2.0.0"),new List<ModImportDuplicate>(),updates).Single();
    Check(updates.Count==1 && Directory.Exists(Link(key)) && File.ReadAllText(Path.Combine(Folder(newer.Key),"config.json"))==edit,"upgrade preserves config and active session");
    main=Open();
    main.ApplyBeforeGameStart();
    Check(!Directory.Exists(Link(key)) && Directory.Exists(Link(newer.Key)) && !Directory.Exists(Path.Combine(mods,"重命名")), "switch only after restart");
    main.Remove("QA.M0");
    main.UndoRemove("QA.M0");
    Check(Directory.Exists(Folder(newer.Key)), "undo intact");
    main.Remove("QA.M0");
    main.ApplyBeforeGameStart();
    Check(File.ReadAllText(Path.Combine(lib,"Removed",newer.Key,"config.json"))==edit, "removal recoverable");
    string amb=Folder(entries[2].Key);
    string dup=Directory.CreateDirectory(Path.Combine(mods,"副本")).FullName;
    foreach (string f in Directory.EnumerateFiles(amb)) File.Copy(f,Path.Combine(dup,Path.GetFileName(f)));
    Directory.Move(Folder(entries[3].Key), Path.Combine(path,"moved-out"));
    var reopened=Open();
    var skips=reopened.ApplyBeforeGameStart(null);
    Check(skips.Count(x=>x.Reason=="Files")==2 && Directory.Exists(amb) && Directory.Exists(dup) && !Directory.Exists(Link(entries[3].Key)), "duplicate and missing fail closed, other mods still run");
    var linkDir=Path.Combine(path,"unowned");
    Directory.CreateDirectory(linkDir);
    var symlink=Folder(entries[4].Key);
    Directory.Move(symlink,Path.Combine(path,"outside"));
    Directory.CreateSymbolicLink(symlink,linkDir);
    Check(Open().ApplyBeforeGameStart(null).Count(x=>x.Reason=="Files")==3 && !Directory.EnumerateFiles(linkDir).Any(),"no symlink adoption");
    SaveUpgrade.Check(path, Check);
}
finally { dir.Delete(true); }
