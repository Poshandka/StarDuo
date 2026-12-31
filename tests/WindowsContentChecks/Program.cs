// Synthetic bytes only. Run with dotnet run --project tests/WindowsContentChecks.
using System.Text;

var game = Directory.CreateTempSubdirectory("starduo-content-").FullName;
string Folder(string p) => Path.Combine(game, "Content", p);
void Put(string p, string s) => File.WriteAllText(Folder(p), s, new UTF8Encoding(false));
void Expect(bool full, params string[] fragments)
{
    try { SteamContent.Check(game, full, _ => { }); }
    catch (SteamContentError error)
    {
        if (fragments.Length > 0 && fragments.All(error.Details.Contains) && !error.Details.Contains(game)) return;
        throw;
    }
    if (fragments.Length > 0) throw new Exception("Expected " + string.Join(", ", fragments));
}

try
{
    Expect(false, "Content/", "缺失");
    Directory.CreateDirectory(Folder("Maps"));
    Directory.CreateDirectory(Folder(".ignored"));
    Put(".ignored/dot", "skip");
    Put("Maps/.hidden", "skip");
    Put("Maps/Farm.xnb", "test");
    Put("Maps/Beach.xnb", "tile");
    Put("Two Words.xnb", "data");
    Expect(false);
    Expect(true);
    Put("Two Words.xnb", "DATA");
    Expect(false); // Same size: the packager's own hash failure requests the full check.
    Expect(true, "大小或内容不符", "Two Words.xnb");
    File.Move(Folder("Maps/Farm.xnb"), Folder("Maps/备份 & 1.xnb"));
    File.Move(Folder("Maps/Beach.xnb"), Folder("Maps/tmp"));
    File.Move(Folder("Maps/tmp"), Folder("Maps/beach.xnb"));
    Expect(false, "Maps/Farm.xnb", "Maps/备份 & 1.xnb", "多余", "缺失", "Maps/beach.xnb  →  Maps/Beach.xnb", "Two Words.xnb");
    if (!File.Exists(Folder("Maps/备份 & 1.xnb")) || File.ReadAllText(Folder("Two Words.xnb")) != "DATA")
        throw new Exception("Inspector changed an input");
    File.Move(Folder("Maps/备份 & 1.xnb"), Folder("Maps/Farm.xnb"));
    File.Move(Folder("Maps/beach.xnb"), Folder("Maps/tmp"));
    File.Move(Folder("Maps/tmp"), Folder("Maps/Beach.xnb"));
    Put("Two Words.xnb", "different size");
    Expect(false, "大小或内容不符", "Two Words.xnb");
    // A changed size can go to the staged decoder, but structural errors cannot.
    if (SteamContent.Check(game, false, _ => { }, game) != 0) throw new Exception("Fast pass approved a replacement");
    Directory.CreateDirectory(Folder("Portraits"));
    Put("Portraits/Dobson.xnb", "pending decoder");
    Expect(false, "多余", "Portraits/Dobson.xnb");
    if (SteamContent.Check(game, false, _ => { }, game) != 0)
        throw new Exception("The fast check must defer the new portrait to the staged decoder");
    Put("Maps/extra.xnb.bak", "backup");
    try
    {
        SteamContent.Check(game, false, _ => { }, game);
        throw new Exception("Fast check accepted a backup");
    }
    catch (SteamContentError error) when (error.Details.Contains("Maps/extra.xnb.bak")
        && !error.Details.Contains("Dobson")) { }
    File.Delete(Folder("Maps/extra.xnb.bak"));
    File.Delete(Folder("Portraits/Dobson.xnb"));
    Put("Two Words.xnb", "data");
    using (File.Open(Folder("Maps/Farm.xnb"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Expect(true, "无法读取", "Maps/Farm.xnb");
    if (!OperatingSystem.IsWindows())
    {
        Directory.CreateSymbolicLink(Folder("loop"), game);
        Expect(false, "不支持的链接", "loop/");
        Directory.Delete(Folder("loop"));
    }
    Expect(true);
    Console.WriteLine("Content diagnostics and recovery passed.");
}
finally { Directory.Delete(game, true); }

if (args is ["--assistant", var assistant]) RescanChecks.Run(assistant);
else if (args.Length != 0) throw new ArgumentException("Expected --assistant <local builder>");
