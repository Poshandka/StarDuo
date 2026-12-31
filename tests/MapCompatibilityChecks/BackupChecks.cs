using System.Security.Cryptography;
using System.Text.Json;

internal static class BackupChecks
{
    internal static void Run()
    {
        string root = Directory.CreateTempSubdirectory("StarDuo-BackupChecks-").FullName;
        try { Test(root); }
        finally { Directory.Delete(root, true); }
    }

    private static void Test(string root)
    {
        const string slot = "Sample_321";
        const string farmer = "<name>Test</name><UniqueMultiplayerID>86</UniqueMultiplayerID>";
        const string main = $"<SaveGame><player>{farmer}</player><uniqueIDForThisGame>321</uniqueIDForThisGame></SaveGame>";
        const string info = $"<Farmer>{farmer}</Farmer>";
        string saves = Path.Combine(root, "Saves");
        string source = Directory.CreateDirectory(Path.Combine(saves, slot)).FullName;
        string backups = Path.Combine(root, "MapRepairBackups");
        string empty = Path.Combine("Mods", "Empty");
        string sidecar = Path.Combine("Mods", "Sidecar.bin");
        Directory.CreateDirectory(Path.Combine(source, empty));
        File.WriteAllText(Path.Combine(source, slot), main);
        File.WriteAllText(Path.Combine(source, "SaveGameInfo"), info);
        File.WriteAllText(Path.Combine(source, slot + "_old"), "earlier");
        File.WriteAllBytes(Path.Combine(source, sidecar), [0, 0xff, 4]);

        int count = 0;
        void Expect(bool ok)
        {
            if (!ok) throw new Exception($"Backup check {count + 1} failed.");
            count++;
        }

        var backup = new MapRepairBackup(saves, slot, 321);
        void Reject(MapRepairBackup request)
        {
            int before = Directory.Exists(backups) ? Directory.GetFileSystemEntries(backups).Length : 0;
            try { request.Create(); throw new Exception("Unsafe backup succeeded."); }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException) { }
            Expect(!Directory.Exists(backups) || Directory.GetFileSystemEntries(backups).Length == before);
        }

        string first = backup.Create();
        string copy = Path.Combine(first, "Saves", slot);
        Expect(Path.GetDirectoryName(first) == backups);
        Expect(File.ReadAllText(Path.Combine(copy, slot)) == main);
        Expect(File.ReadAllText(Path.Combine(copy, "SaveGameInfo")) == info);
        Expect(File.ReadAllText(Path.Combine(copy, slot + "_old")) == "earlier");
        Expect(File.ReadAllBytes(Path.Combine(copy, sidecar)).SequenceEqual(new byte[] { 0, 0xff, 4 }));
        Expect(Directory.Exists(Path.Combine(copy, empty)));
        File.WriteAllText(Path.Combine(source, slot + "_old"), "later");
        string next = backup.Create();
        Expect(first != next && File.ReadAllText(Path.Combine(copy, slot + "_old")) == "earlier");
        Expect(File.ReadAllText(Path.Combine(next, "Saves", slot, slot + "_old")) == "later");

        Reject(backup with { Slot = "../" + slot });
        Reject(backup with { Slot = "Other_321" });
        File.Delete(Path.Combine(source, "SaveGameInfo"));
        Reject(backup);
        File.WriteAllText(Path.Combine(source, "SaveGameInfo"), info.Replace("86", "87"));
        Reject(backup);
        File.WriteAllText(Path.Combine(source, "SaveGameInfo"), info);
        File.WriteAllText(Path.Combine(source, slot), main.Replace("321", "322"));
        Reject(backup);
        File.WriteAllText(Path.Combine(source, slot), "<SaveGame>");
        Reject(backup);
        File.WriteAllText(Path.Combine(source, slot), main);

        if (!OperatingSystem.IsWindows())
        {
            string legacy = Directory.CreateDirectory(Path.Combine(root, "Data", "StardewValley")).FullName;
            string link = Path.Combine(legacy, "Saves");
            Directory.CreateSymbolicLink(link, Path.GetRelativePath(legacy, saves));
            Expect(Path.GetDirectoryName((backup with { Saves = link, Documents = root }).Create()) == backups);
            Reject(backup with { Saves = link });
            Directory.Delete(link);
            Directory.CreateSymbolicLink(link, root);
            Reject(backup with { Saves = link, Documents = root });
            Directory.Delete(link);
            string nested = Path.Combine(source, empty, "linked");
            Directory.CreateSymbolicLink(nested, saves);
            Reject(backup);
            Directory.Delete(nested);
            File.CreateSymbolicLink(nested, Path.Combine(source, slot));
            Reject(backup);
            File.Delete(nested);
            File.CreateSymbolicLink(nested, Path.Combine(root, "missing"));
            Reject(backup);
            File.Delete(nested);
            string fake = Directory.CreateDirectory(Path.Combine(root, "Fake")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(fake, "MapRepairBackups"), backups);
            Reject(backup with { Documents = fake });
        }

        string checkpoint = Directory.CreateDirectory(Path.Combine(root, "Checkpoints", "Complete", "earlier")).FullName;
        string saved = Directory.CreateDirectory(Path.Combine(checkpoint, "Saves", slot)).FullName;
        File.WriteAllText(Path.Combine(saved, slot), main);
        File.WriteAllText(Path.Combine(saved, "SaveGameInfo"), info);
        File.WriteAllText(Path.Combine(checkpoint, "location.xml"), "<Farm/>");
        File.WriteAllText(Path.Combine(checkpoint, "map.tbin"), "tiles");
        var manifest = Directory.EnumerateFiles(checkpoint, "*", SearchOption.AllDirectories).Select(path => new
        {
            Path = Path.GetRelativePath(checkpoint, path), Bytes = new FileInfo(path).Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()
        }).ToArray();
        File.WriteAllText(Path.Combine(checkpoint, "resume.json"),
            JsonSerializer.Serialize(new { Format = 1, FarmId = 321, SaveKey = slot, Files = manifest }));
        var resume = backup with { Checkpoint = checkpoint };
        string both = resume.Create();
        Expect(File.Exists(Path.Combine(both, "Saves", slot, slot)));
        Expect(File.ReadAllText(Path.Combine(both, "Checkpoint", "map.tbin")) == "tiles");
        Expect(File.Exists(Path.Combine(both, "Checkpoint", "resume.json")));
        Directory.Move(source, source + "-away");
        Expect(File.Exists(Path.Combine(resume.Create(), "Checkpoint", "Saves", slot, slot)));
        Directory.Move(source + "-away", source);
        File.WriteAllText(Path.Combine(checkpoint, "map.tbin"), "other");
        Reject(resume);
        File.Delete(Path.Combine(checkpoint, "map.tbin"));
        Reject(resume);
        Expect(File.ReadAllText(Path.Combine(source, slot)) == main);
        Expect(File.ReadAllText(Path.Combine(source, "SaveGameInfo")) == info);
        Expect(!Directory.EnumerateDirectories(backups, ".pending-*").Any());
        Console.WriteLine($"PASS {count} backup checks.");
    }
}
