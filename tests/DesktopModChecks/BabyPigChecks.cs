using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class BabyPigChecks
{
    // Pass STARDUO_EMS_CP_DIR to exercise the exact local 1.4 release. Keep
    // third-party files out of the repository and use a disposable library.
    internal static void Run(string work, Action<bool, string> check)
    {
        const string id = "RivalRabbit.EmsFarmAnimalsCP", cp = "Pathoschild.ContentPatcher";
        const string patch = "data/pig.json", source = "assets/pig/BabyYorkshire.png";
        const string alias = "assets/pig/YorkshireBaby.png";
        var input = Environment.GetEnvironmentVariable("STARDUO_EMS_CP_DIR");
        byte[] json = string.IsNullOrEmpty(input) ? new byte[2215] : File.ReadAllBytes(Path.Combine(input, patch));
        byte[] image = string.IsNullOrEmpty(input) ? new byte[3161] : File.ReadAllBytes(Path.Combine(input, source));

        (ModLibrary Store, string Folder) Install(string name, string version = "1.4", string parent = cp,
            string owner = id, bool editJson = false, bool editImage = false, bool supplied = false)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Write(string path, byte[] data, bool edit = false)
                {
                    using var stream = zip.CreateEntry(path).Open();
                    stream.WriteByte(edit ? (byte)(data[0] ^ 1) : data[0]);
                    stream.Write(data.AsSpan(1));
                }
                Write("manifest.json", JsonSerializer.SerializeToUtf8Bytes(new
                {
                    UniqueID = owner, Name = "Fixture", Version = version, ContentPackFor = new { UniqueID = parent }
                }));
                Write(patch, json, editJson);
                Write(source, image, editImage);
                if (supplied) Write("assets/pig/yorkshireBABY.PNG", [42]);
            }
            bytes.Position = 0;
            string root = Path.Combine(work, "pig-" + name);
            var store = new ModLibrary(root, root + "-mods");
            var entry = store.ImportZip(bytes).Single();
            return (store, Path.Combine(root, "Packages", entry.Key));
        }

        foreach (var (store, folder) in new[] {
            Install("other", owner: "Other.Pack"), Install("loader", parent: "Other.Framework"),
            Install("version", version: "1.4.1"), Install("edited", editJson: true), Install("art", editImage: true)
        })
        {
            store.ApplyBeforeGameStart();
            check(!File.Exists(Path.Combine(folder, alias)), "ignore unknown baby pig pack, version or edited file");
        }
        var existing = Install("supplied", supplied: true);
        existing.Store.ApplyBeforeGameStart();
        string[] files = Directory.GetFiles(Path.Combine(existing.Folder, "assets/pig"));
        check(files.Length == 2 && File.ReadAllBytes(Path.Combine(existing.Folder, "assets/pig/yorkshireBABY.PNG"))
            .SequenceEqual(new byte[] { 42 }), "preserve existing differently cased baby pig image");
        if (string.IsNullOrEmpty(input))
        {
            Console.WriteLine("SKIP known Em's Farm Animals release (set STARDUO_EMS_CP_DIR)");
            return;
        }

        var known = Install("release");
        string target = Path.Combine(known.Folder, alias);
        string original = Path.Combine(known.Folder, source);
        string config = Path.Combine(known.Folder, patch);
        bool Intact() => File.ReadAllBytes(original).SequenceEqual(image) && File.ReadAllBytes(config).SequenceEqual(json);
        check(Intact() && File.ReadAllBytes(target).SequenceEqual(image), "new import adds exact baby pig fallback only");
        known.Store.ApplyBeforeGameStart();
        File.Delete(target); // Simulate an old installation with an existing activation receipt.
        string library = Path.Combine(work, "pig-release");
        var reopened = new ModLibrary(library, library + "-mods");
        reopened.ApplyBeforeGameStart();
        check(Intact() && File.ReadAllBytes(target).SequenceEqual(image), "repair old activated pack before fast path");
        File.WriteAllBytes(target, [77]);
        reopened.ApplyBeforeGameStart();
        check(File.ReadAllBytes(target).SequenceEqual(new byte[] { 77 }), "keep a replacement on subsequent launches");
        File.Delete(target);
        reopened.SetEnabled(id, false);
        reopened.ApplyBeforeGameStart();
        check(!File.Exists(target), "leave disabled installed pack untouched");
        reopened.SetEnabled(id, true);
        string manifest = Path.Combine(known.Folder, "manifest.json");
        byte[] before = File.ReadAllBytes(manifest);
        File.WriteAllText(manifest, "{");
        reopened.ApplyBeforeGameStart();
        check(!File.Exists(target) && reopened.GetStates().Single().Activated, "unreadable manifest cannot block activation");
        File.WriteAllBytes(manifest, before);

        if (!OperatingSystem.IsWindows())
        {
            string outside = Path.Combine(work, "missing-image.png");
            File.CreateSymbolicLink(target, outside);
            reopened.ApplyBeforeGameStart();
            check(new FileInfo(target).LinkTarget == outside && !File.Exists(outside), "leave dangling destination link alone");
            File.Delete(target);
            File.Move(original, outside);
            File.CreateSymbolicLink(original, outside);
            reopened.ApplyBeforeGameStart();
            check(!File.Exists(target), "ignore linked pig source");
            File.Delete(original);
            File.Move(outside, original);
            string pigs = Path.GetDirectoryName(original)!;
            string moved = Path.Combine(work, "moved-pigs");
            Directory.Move(pigs, moved);
            Directory.CreateSymbolicLink(pigs, moved);
            reopened.ApplyBeforeGameStart();
            check(!File.Exists(Path.Combine(moved, "YorkshireBaby.png")), "ignore linked pig directory");
            Directory.Delete(pigs);
            Directory.Move(moved, pigs);
        }
        File.Move(original, original + ".invalid");
        reopened.ApplyBeforeGameStart();
        check(!File.Exists(target), "missing source leaves fallback absent");
        File.Move(original + ".invalid", Path.Combine(known.Folder, "assets/pig/babyYORKSHIRE.PNG"));
        reopened.ApplyBeforeGameStart();
        check(File.ReadAllBytes(target).SequenceEqual(image), "retry on next activation with uniquely cased source");
    }
}
