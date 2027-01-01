// Exercise the same directory migration used by both entry points, only in scratch space.
internal static class SaveUpgrade
{
    internal static void Check(string sandbox, Action<bool,string> check)
    {
        static string Legacy(string root) => Path.Combine(root, "Data", "StardewValley", "Saves");
        static string Docs(string root) => Path.Combine(root, "Documents");
        static string Folder(string root) => Path.Combine(Docs(root), "Saves");
        static string Settings(string root) => SharedSaveFolder.ForSettings(Docs(root), Legacy(root));
        static string Prepare(string root) => SharedSaveFolder.Prepare(Docs(root), Legacy(root));
        static void Write(string root, string slot, string marker)
        {
            string farm = Directory.CreateDirectory(Path.Combine(root, slot)).FullName;
            foreach (string name in new[] { slot, slot + "_old", "SaveGameInfo", "mod-data.json" })
                File.WriteAllText(Path.Combine(farm, name), marker + name);
        }
        static bool Intact(string root, string slot, string marker) =>
            new[] { slot, slot + "_old", "SaveGameInfo", "mod-data.json" }.All(name =>
                File.ReadAllText(Path.Combine(root, slot, name)) == marker + name);

        const string slot = "联动_245";
        string first = Path.Combine(sandbox, "old-container");
        check(Settings(first) == Folder(first) && !Directory.Exists(first), "settings never create a new save tree");
        Write(Legacy(first), slot, "established");
        Write(Folder(first), slot, "imported");
        Write(Folder(first), "Other_123", "extra");
        check(Settings(first) == Legacy(first) && Intact(Legacy(first), slot, "established")
              && Intact(Folder(first), slot, "imported") && !Directory.Exists(Path.Combine(Docs(first), "存档冲突")),
              "settings keep both pre-migration copies untouched");
        check(Prepare(first) == Folder(first) && Intact(Folder(first), slot, "established")
              && Intact(Legacy(first), "Other_123", "extra"), "merge saves without overwriting a farm");
        string conflict = Directory.GetDirectories(Path.Combine(Docs(first), "存档冲突")).Single();
        check(Intact(conflict, slot, "imported"), "duplicate saves retain metadata, backup and Mod data");

        string moved = Path.Combine(sandbox, "moved-container");
        Directory.Move(first, moved);
        check(Settings(moved) == Folder(moved), "settings follow the published relative save link after relocation");
        Prepare(moved);
        Prepare(moved);
        check(Intact(Legacy(moved), slot, "established") && Intact(Folder(moved), "Other_123", "extra")
              && Directory.GetDirectories(Path.Combine(Docs(moved), "存档冲突")).Length == 1,
              "relative save link survives relocation and repeated launch");

        string interrupted = Path.Combine(sandbox, "after-rename");
        Write(Folder(interrupted), slot, "ready");
        string parent = Directory.CreateDirectory(Path.GetDirectoryName(Legacy(interrupted))!).FullName;
        Directory.CreateSymbolicLink(Path.Combine(parent, ".stardew-saves-link"),
            Path.GetRelativePath(parent, Folder(interrupted)));
        Prepare(interrupted);
        check(Intact(Legacy(interrupted), slot, "ready"), "resume after save directory rename");

        string foreign = Path.Combine(sandbox, "unrelated");
        string unsafeRoot = Path.Combine(sandbox, "unexpected-link");
        Write(foreign, slot, "foreign");
        Write(Legacy(unsafeRoot), slot, "original");
        Directory.CreateDirectory(Docs(unsafeRoot));
        Directory.CreateSymbolicLink(Folder(unsafeRoot), foreign);
        bool rejected = false;
        try { Settings(unsafeRoot); }
        catch (IOException) { rejected = true; }
        check(rejected, "settings cannot redirect through a foreign link");
        rejected = false;
        try { Prepare(unsafeRoot); }
        catch (IOException) { rejected = true; }
        check(rejected && Intact(foreign, slot, "foreign") && Intact(Legacy(unsafeRoot), slot, "original"),
              "unexpected public save link cannot redirect migration");
    }
}
