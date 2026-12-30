using StarDuo.ModLibrary;

internal static class BundledSaveChecks
{
    public static void Run(string root, Action<bool, string> check)
    {
        string profile = Path.Combine(root, "SaveImport"), saves = Path.Combine(profile, "Saves");
        string bundle = Path.Combine(root, "App"), farms = Path.Combine(bundle, BundledSaves.Folder);
        string Farm(string slot)
        {
            string dir = Directory.CreateDirectory(Path.Combine(farms, slot)).FullName;
            File.WriteAllText(Path.Combine(dir, slot),
                "<SaveGame><player><name>小月</name><UniqueMultiplayerID>7</UniqueMultiplayerID></player></SaveGame>");
            File.WriteAllText(Path.Combine(dir, "SaveGameInfo"),
                "<Farmer><name>小月</name><UniqueMultiplayerID>7</UniqueMultiplayerID></Farmer>");
            return dir;
        }
        int Install() => BundledSaves.Install(bundle, saves, profile);
        check(Install() == 0 && !Directory.Exists(profile), "no save payload has no side effects");
        string slot = "小月_123", source = Farm(slot), destination = Path.Combine(saves, slot);
        var supplement = "spacecore-serialization.json";
        File.WriteAllText(Path.Combine(source, supplement), "{}");
        File.WriteAllText(Path.Combine(source, "unrelated.txt"), "ignored");
        Farm("Existing_456");
        string existing = Directory.CreateDirectory(Path.Combine(saves, "Existing_456")).FullName;
        File.WriteAllText(Path.Combine(existing, "SaveGameInfo"), "newer");
        var invalid = Farm("Wrong_789");
        File.WriteAllText(Path.Combine(invalid, "SaveGameInfo"), "<Farmer><name>Other</name></Farmer>");
        File.Delete(Path.Combine(Farm("Missing_10"), "SaveGameInfo"));
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(farms, "Link_11"), source);
        check(Install() == 1 && Directory.GetDirectories(saves).Length == 2 &&
            File.ReadAllText(Path.Combine(existing, "SaveGameInfo")) == "newer",
            "seed only complete, matching farms, preserving existing and ignoring links");
        check(Directory.GetFiles(destination).Length == 3 &&
            File.ReadAllText(Path.Combine(destination, slot)) == File.ReadAllText(Path.Combine(source, slot)) &&
            File.ReadAllText(Path.Combine(destination, supplement)) == "{}", "carry SpaceCore without unrelated files");
        File.WriteAllText(Path.Combine(destination, slot), "progress");
        check(Install() == 0 && File.ReadAllText(Path.Combine(destination, slot)) == "progress", "never roll back progress");
        Directory.Delete(destination, true);
        Directory.Delete(existing, true);
        Farm("Wrong_789");
        check(Install() == 1 && !Directory.Exists(destination) && !Directory.Exists(existing) &&
            Directory.Exists(Path.Combine(saves, "Wrong_789")), "retry repaired farms without restoring deletions");
    }
}
