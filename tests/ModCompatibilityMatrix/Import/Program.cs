using StarDuo.ModLibrary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

// Exercise the shipping importer without loading third-party code. Each input
// directory is one actual unpacked mod. Scratch output must be new/private.
if (args.Length != 2 || Directory.Exists(args[1]) || File.Exists(args[1]))
    throw new ArgumentException("Import <private-cases.json> <new-private-output>");
var cases = JsonSerializer.Deserialize<Case[]>(File.ReadAllText(args[0]))!;
if (cases.Length == 0 || cases.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cases.Length)
    throw new ArgumentException("A run requires distinct nonempty IDs");
string root = Path.GetFullPath(args[1]);
Directory.CreateDirectory(root);
using var output = new StreamWriter(Path.Combine(root, "import.jsonl")) { AutoFlush = true };
int passed = 0;
foreach (var (input, n) in cases.Select((entry, n) => (entry, n)))
{
    string run = Path.Combine(root,n.ToString("D4"));
    string? digest = null;
    ModPackage? entry = null;
    bool linked = false;
    string? error = null;
    try
    {
        string library = Path.Combine(run, "ModLibrary"), mods = Path.Combine(run, "Mods");
        string source = Path.GetFullPath(input.Folder);
        if (root.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("output inside input");
        Directory.CreateDirectory(run);
        string zip = Path.Combine(run, "case.zip");
        var expected = Fingerprint(source, zip);
        digest = Hash(zip);
        using var stream = File.OpenRead(zip);
        var store = new ModLibrary(library, mods);
        var skipped = new List<ModPackage>();
        entry = store.ImportMissing(stream, skipped).Single();
        Check(entry.UniqueID.Equals(input.Id, StringComparison.OrdinalIgnoreCase) && entry.Version == input.Version, "identity mismatch");
        Check(entry.EntryDll != null || entry.ContentPackFor != null, "no mod content");
        Check(skipped.Count == 0, "unexpected skip");
        string copy = Path.Combine(library,"Packages",entry.Key);
        var actual = Fingerprint(copy, null);
        Check(expected.Count == actual.Count && expected.All(kv => actual.GetValueOrDefault(kv.Key) == kv.Value), "bytes changed");
        stream.Position = 0;
        Check(store.ImportMissing(stream, skipped).Count == 0 && skipped.Single().Key == entry.Key, "duplicate handling");
        var reopened = new ModLibrary(library, mods);
        reopened.ApplyBeforeGameStart();
        var state = reopened.GetStates().Single();
        Check(state.Package.Key == entry.Key && state.Activated == state.Package.Enabled, "activation mismatch");
        linked = state.Activated;
        passed++;
    }
    catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or ArgumentException
        or JsonException or NotSupportedException or UnauthorizedAccessException or FormatException or KeyNotFoundException)
    {
        error = ex.GetType().Name + " " + ex.Message;
    }
    output.WriteLine(JsonSerializer.Serialize(new { n,input.Id,input.Version,digest,entry,linked,error }));
}
Console.WriteLine($"import {passed}/{cases.Length} (SMAPI not executed)");
return passed == cases.Length ? 0 : 1;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidDataException(reason);
}
static string Hash(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(file));
}
static IEnumerable<string> Files(string dir)
{
    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
        throw new InvalidDataException("link in input");
    foreach (string item in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
    {
        var attrs = File.GetAttributes(item);
        if ((attrs & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("link in input");
        if ((attrs & FileAttributes.Directory) == 0) yield return item;
        else foreach (string path in Files(item)) yield return path;
    }
}
static Dictionary<string,string> Fingerprint(string folder, string? output)
{
    var map = new Dictionary<string,string>(StringComparer.Ordinal);
    using var archive = output == null ? null : ZipFile.Open(output,ZipArchiveMode.Create);
    long bytes = 0;
    foreach (string path in Files(folder))
    {
        if (map.Count >= 30000 || (bytes += new FileInfo(path).Length) > 2L*1024*1024*1024)
            throw new InvalidDataException("input too large");
        string relative = Path.GetRelativePath(folder,path).Replace(Path.DirectorySeparatorChar,'/');
        map.Add(relative.Normalize(),Hash(path));
        if (archive == null) continue;
        var file = archive.CreateEntry("desktop/Mods/Case/"+relative,CompressionLevel.NoCompression);
        file.LastWriteTime = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
        using var src = File.OpenRead(path);
        using var dst = file.Open();
        src.CopyTo(dst);
    }
    return map;
}
record Case(string Id,string Version,string Folder);
