using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class ExpansionPackages
{
    internal static void CheckWarnings(string root, Action<bool, string> check)
    {
        const string at = "PeacefulEnd.AlternativeTextures", cp = "Pathoschild.ContentPatcher";
        const string pack = "Fixture.TexturePack", rsv = "Rafseazz.RSVCP";
        var library = Path.Combine(root, "expansions");
        var mods = new ModLibrary(library, Path.Combine(root, "active"));
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            void Add(string id, string? parent)
            {
                if (parent == null) zip.CreateEntry(id + "/stub.dll");
                using var file = zip.CreateEntry(id + "/manifest.json").Open();
                JsonSerializer.Serialize(file, new
                {
                    UniqueID = id, Name = id, Version = "1.0.0",
                    EntryDll = parent == null ? "stub.dll" : null,
                    ContentPackFor = parent == null ? null : new { UniqueID = parent }
                });
            }
            Add(at, null);
            Add(cp, null);
            Add(pack, at);
            Add(rsv, cp);
            using (var file = zip.CreateEntry(rsv + "/content.json").Open())
                JsonSerializer.Serialize(file, new { Changes = Array.Empty<object>() });
            using var manifest = zip.CreateEntry(rsv + "/Data/Music.json").Open();
            string[] inputs = ["One.ogg", "One.ogg", "Two.ogg", "../skip.ogg", "{{token}}.ogg"];
            JsonSerializer.Serialize(manifest, new { Changes = new[] { new
            {
                Action = "EditData", Target = "Data/AudioChanges",
                Entries = new { Example = new { FilePaths = inputs.Select(name => "{{AbsoluteFilePath: Assets/Music/" + name + "}}") } }
            } } });
        }
        bytes.Position = 0;
        var packages = mods.ImportZip(bytes);
        string Warning(string id) => mods.GetManagementStates().Single(s => s.Package.UniqueID == id).PackageWarning;
        check(Warning(at) == "", "AT detects an enabled skin pack");
        mods.SetEnabled(pack, false);
        check(Warning(at).Contains("贴图包"), "AT warns when there are no active packs");
        mods.SetEnabled(pack, true);
        check(Warning(at) == "", "AT clears the advisory after reactivation");
        check(Warning(rsv).Contains("缺少 2 个"), "RSV counts unique local references only");
        string music = Path.Combine(library, "Packages", packages.Single(p => p.UniqueID == rsv).Key, "Assets", "Music");
        Directory.CreateDirectory(music);
        // Empty markers test file discovery only. No audio is decoded.
        File.WriteAllBytes(Path.Combine(music, "One.ogg"), []);
        check(Warning(rsv).Contains("缺少 1 个"), "RSV rechecks partial replacement");
        File.WriteAllBytes(Path.Combine(music, "Two.ogg"), []);
        check(Warning(rsv) == "" && mods.GetStates().All(s => s.Package.Enabled),
            "RSV clears resolved warning and keeps existing choices");
    }
}
