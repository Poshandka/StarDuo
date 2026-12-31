using System.Security.Cryptography;
using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed partial class ModLibrary
{
    private string? supportRoot;

    // Changes are scoped to the exact upstream content.json. Leave translated, newer
    // and locally edited packs alone. Keep missing overlays conditional so dropping
    // an original file in later restores it without reimporting or editing JSON.
    private const string JapaneseContent = "8E9C032669C5C5B01ED503A46C9FA8FFF7366D05C828A86A5D9FE36AC4CCF52A";
    private static void GuardOptionalImages(string folder, ModPackage entry)
    {
        string content = Path.Combine(folder, "content.json");
        if (!File.Exists(content) || new FileInfo(content).Length > 262144) return;
        byte[] bytes = File.ReadAllBytes(content);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        string text = System.Text.Encoding.UTF8.GetString(bytes);
        string replacement;
        switch (entry.UniqueID, entry.Version, hash)
        {
            case ("nuupon.sss", "1.6.4-beta", "FC2BED173DCED4EB640CCAEBFF2BF05E11B1F1609F092907076BA9ED688FA1F6"):
                // Only Pastel provides Mid. Never borrow a different colour scheme.
                const string cursor = "assets/{{recolor}}/{{SeasonStage}}/cursors2.png";
                string pastel = Path.Combine(folder, "assets", "Pastel");
                string mid = Path.Combine(pastel, "Mid", "Cursors2.png");
                if (File.Exists(mid) && new FileInfo(mid).Length == 17036 &&
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(mid))) ==
                    "0A5F76607F3D19115B6912277BC53CC03C8C6D107236A7CEDA947038C6042E73")
                    foreach (string phase in new[] { "Early", "Late" })
                    {
                        string target = Path.Combine(pastel, phase);
                        if (Directory.Exists(target) && !LocalFile(folder, "assets/Pastel/" + phase + "/cursors2.png"))
                            File.Copy(mid, Path.Combine(target, "cursors2.png"));
                    }
                replacement = WithCondition(cursor);
                break;
            case ("yri.ProjectYellogRidgesideVillage", "1.0.0", "162DD48CA49C9C788E72D6D2887512CFF0F7244534E0ED5885288185FABA1F78"):
                const string map = "assets/LooseSprites/RSVMap.png";
                if (LocalFile(folder, map)) return;
                replacement = WithCondition(map);
                break;
            case ("leroymilo.USJB", "2.5.1", JapaneseContent):
                if (LocalFile(folder, "assets/Craftables/content.json")) return;
                replacement = text.Replace("\"Craftables\": \"true\",",
                    "\"HasFile: assets/Craftables/content.json\": \"true\", \"Craftables\": \"true\",", StringComparison.Ordinal);
                break;
            default: return;
        }
        if (replacement != text)
            File.WriteAllBytes(content, System.Text.Encoding.UTF8.GetBytes(replacement));

        string WithCondition(string asset)
        {
            string field = "\"FromFile\": \"" + asset + "\"";
            return text.Replace(field, "\"When\": { \"HasFile: " + asset + "\": \"true\" }, " + field, StringComparison.Ordinal);
        }
    }

    // Em's Farm Animals 1.4 loads BabyYorkshire for its own skins, but asks for
    // YorkshireBaby when editing Animals/BabyPig. Add only the missing alias in
    // our copy. Recheck before launch for packages imported by older releases.
    private void SupplyBabyPigTexture(string folder, ModPackage entry)
    {
        if (entry is not { UniqueID: "RivalRabbit.EmsFarmAnimalsCP", Version: "1.4",
            ContentPackFor: "Pathoschild.ContentPatcher", EntryDll: null }) return;

        const string alias = "YorkshireBaby.png";
        static T? Child<T>(DirectoryInfo parent, string name) where T : FileSystemInfo
        {
            var matches = parent.EnumerateFileSystemInfos()
                .Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 && (matches[0].Attributes & FileAttributes.ReparsePoint) == 0
                ? matches[0] as T : null;
        }
        try
        {
            var pack = new DirectoryInfo(folder);
            if (((File.GetAttributes(root) | File.GetAttributes(packages) | pack.Attributes) & FileAttributes.ReparsePoint) != 0
                || Child<DirectoryInfo>(pack, "assets") is not { } assets
                || Child<DirectoryInfo>(assets, "pig") is not { } pigs
                || pigs.EnumerateFileSystemInfos().Any(f => f.Name.Equals(alias, StringComparison.OrdinalIgnoreCase))
                || Child<FileInfo>(pack, "manifest.json") is not { Length: <= 65536 } manifest
                || Child<DirectoryInfo>(pack, "data") is not { } data
                || Child<FileInfo>(data, "pig.json") is not { Length: 2215 } patch
                || Child<FileInfo>(pigs, "BabyYorkshire.png") is not { Length: 3161 } source) return;

            // Files may have changed since the catalog was written.
            using var doc = ReadManifest(manifest.FullName);
            var m = doc.RootElement;
            if (String(m, "UniqueID") != entry.UniqueID || String(m, "Version") != entry.Version ||
                String(m, "EntryDll") != null || !Property(m, "ContentPackFor", out var parent) ||
                String(parent, "UniqueID") != entry.ContentPackFor ||
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(patch.FullName))) !=
                    "CC9C2E9AE2D2CF8F1C51C59F24D0255CFA3AA7EBDF195BC6C206721BD6E2AEC3") return;
            byte[] image = File.ReadAllBytes(source.FullName);
            if (Convert.ToHexString(SHA256.HashData(image)) !=
                "709BAEDAE6BCEC00D493A1EF3A63F53E60E7468CBD092BDE72D23DD2658D147E") return;

            string temporary = Path.Combine(pigs.FullName, ".pig-" + Guid.NewGuid().ToString("N"));
            var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (output) output.Write(image);
                File.Move(temporary, Path.Combine(pigs.FullName, alias), overwrite: false);
            }
            catch { File.Delete(temporary); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException)
        {
            Console.WriteLine("StarDuo: 未补入幼猪贴图，保留原文件。 " + e.GetType().Name);
        }
    }

    // Runs before activating the selected pack, never while SMAPI is using it.
    // Only add the exact missing group from the local, hash-checked private build.
    // A directory rename publishes the whole group or nothing.
    private void SupplyBuildingImages(string folder)
    {
        if (supportRoot == null) return;
        string source = Path.Combine(supportRoot, "Craftables");
        if (!Directory.Exists(source)) return;
        string assets = Path.Combine(folder, "assets");
        string target = Path.Combine(assets, "Craftables");
        string manifest = Path.Combine(folder, "content.json");
        try
        {
            if (!Directory.Exists(assets) || !File.Exists(manifest) ||
                new DirectoryInfo(folder).LinkTarget != null || new DirectoryInfo(assets).LinkTarget != null ||
                new FileInfo(manifest).LinkTarget != null || new FileInfo(manifest).Length > 262144 ||
                Directory.EnumerateFileSystemEntries(assets).Any(f => Path.GetFileName(f).Equals("Craftables", StringComparison.OrdinalIgnoreCase))) return;
            // Accept either the exact original or the same manifest with our HasFile condition.
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifest)));
            if (hash != JapaneseContent && hash != "F93FEA8544189C63CBD7D1C5C84175A60BC6F5B2218A057FF9D85B2CBD6F1F46") return;
            string incoming = Path.Combine(assets, ".support-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(incoming);
            try
            {
                foreach (string name in new[]{ "Craftables.png", "Statue_Black.png", "Statue_White.png", "content.json" })
                    File.Copy(Path.Combine(source, name), Path.Combine(incoming, name));
                Directory.Move(incoming, target);
            }
            finally { if (Directory.Exists(incoming)) Directory.Delete(incoming, true); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("StarDuo: 日式建筑的可选贴图未补入，保留现有贴图。 " + e.GetType().Name);
        }
    }

    // Called by the two background manager refresh paths, never by the draw
    // loop. Recheck files on each refresh, including a replacement in Files.
    private IEnumerable<ModState> InspectPackages(IReadOnlyList<ModState> states)
    {
        var enabled = states.Where(s => s.Package.Enabled && !s.Package.PendingDelete)
            .ToDictionary(s => s.Package.UniqueID, s => s.Package, StringComparer.OrdinalIgnoreCase);
        bool flooded = enabled.TryGetValue("jibb.minecarts", out var carts) && carts.Version == "4.6.0"
            && enabled.TryGetValue("Jessebot.Tsunami", out var water) && water.Version == "1.0.0"
            && !AdaptedCarts(PackagePath(carts.Key));
        var firstLoad = new Dictionary<string, ModPackage>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var checkedStates = new List<ModState>(states.Count);
        foreach (var state in states)
        {
            var p = state.Package;
            if (p.PendingDelete) { checkedStates.Add(state); continue; }
            var warnings = new List<string>();
            if (state.PackageWarning.Length != 0) warnings.Add(state.PackageWarning);
            bool Is(string id) => p.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase);
            if (flooded && (Is("jibb.minecarts") || Is("Jessebot.Tsunami")))
                warnings.Add("矿车与洪水地图可能冲突。小镇和社区中心站可能被淹，请停用其中一个或使用矿车适配副本。");
            if (Is("Digus.AdvancedCasksMod") && p.Version == "2.0.1")
            {
                if (!enabled.ContainsKey("DIGUS.CustomCaskMod") || !enabled.ContainsKey("Digus.AdvancedCasksForCustomCaskMod"))
                    warnings.Add("高级酒桶需要一起启用 Custom Cask Mod 和配套的 CCM 内容包。");
                else if (!enabled.ContainsKey("StarDuo.CaskStart") && enabled["DIGUS.CustomCaskMod"].Version == "1.6.3"
                     && enabled["Digus.AdvancedCasksForCustomCaskMod"].Version == "2.0.1")
                    warnings.Add("快速读档可能早于酒桶注册。如缺少配方，可使用 CaskStart。");
            }
            if (Is("alja.CCCB") && p.Version == "3.1.0" &&
                !enabled.Values.Any(x => string.Equals(x.ContentPackFor, p.UniqueID, StringComparison.OrdinalIgnoreCase)))
                warnings.Add("需要启用收集包内容，例如同版 Pure Vanilla。");
            try
            {
                string folder = PackagePath(p.Key);
                if (Is("Rafseazz.RSVCP") && MissingRidgesideMusic(folder) is > 0 and var count)
                    warnings.Add($"里奇赛德村缺少 {count} 个音乐文件。请在「导入/更新」选择作者主包补齐，勿用 1.5.6 旧音乐包。");
                if (p.Enabled && Is("PeacefulEnd.AlternativeTextures") &&
                    !enabled.Values.Any(x => string.Equals(x.ContentPackFor, p.UniqueID, StringComparison.OrdinalIgnoreCase)))
                    warnings.Add("未启用 Alternative Textures 贴图包。要更换外观，请添加并启用含目标物品的贴图包。");
                if (IsVisibleFish(p) && !LocalFile(folder, FishSheet))
                    warnings.Add("缺少水中鱼群的雕像贴图。请在「导入/更新」选择 Visible Fish 0.4.2 的完整原版 ZIP 补齐。");
                if (Is("ofts.jojaExp") && p.Version == "1.1.0")
                {
                    foreach (string name in new[] { "objects.png", "JPad.png", "menu.png" })
                        if (!LocalFile(folder, "assets/" + name))
                        {
                            warnings.Add("缺少商店贴图 assets/" + name + "，请使用作者完整发行包。");
                            break;
                        }
                }
                if (Is("yri.ProjectYellogRidgesideVillage") && p.Version == "1.0.0" &&
                    !LocalFile(folder, "assets/LooseSprites/RSVMap.png"))
                    warnings.Add("未附 RSVMap.png，里奇赛德地图沿用原图，其他贴图仍可使用。");
                else if (string.Equals(p.ContentPackFor, "Pathoschild.ContentPatcher", StringComparison.OrdinalIgnoreCase)
                    && MissingAsset(folder, p.Enabled ? TrackLoad : null) is { } missing)
                    warnings.Add("未找到内容包文件 " + missing + "，请检查原压缩包。");

                // A possible conflict, never grounds for automatic removal.
                // Keep only the first example per pack, even in large libraries.
                void TrackLoad(string target)
                {
                    if (firstLoad.TryAdd(target, p)) return;
                    var first = firstLoad[target];
                    if (Is(first.UniqueID)) return;
                    string Warning(ModPackage other) => "可能与 " + other.UniqueID + " 冲突。两个包都完整加载 " +
                        target + "，如画面或数据缺失，可只启用一个后重试。";
                    conflicts.TryAdd(p.UniqueID, Warning(first));
                    conflicts.TryAdd(first.UniqueID, Warning(p));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
            {
                // CP supports syntax/extensions not necessarily understood by
                // this lightweight pass. Its loader remains authoritative.
            }
            checkedStates.Add(warnings.Count == 0 ? state : state with { PackageWarning = string.Join("\n", warnings) });
        }
        foreach (var state in checkedStates)
        {
            if (!conflicts.TryGetValue(state.Package.UniqueID, out var warning)) yield return state;
            else yield return state with { PackageWarning = state.PackageWarning.Length == 0
                ? warning : state.PackageWarning + "\n" + warning };
        }
    }

    // Recognise just the verified local adaptation. An altered pack remains a
    // possible conflict, never a reason to silently disable a player's Mod.
    private static bool AdaptedCarts(string root)
    {
        bool Matches(string name, string hash)
        {
            string path = Path.Combine(root, "code", name + ".json");
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return false;
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            return Matches("destinations", "7fd0d89d2d5cf1e9d3fbf52ff0a87d627dfc684cdaa4a2a665954a8f5cc3f00a")
                && Matches("mapedits", "3b43bf60366d7ec553903a8c9eb1856f0d3faac8c3bc1a8beca896850976a875")
                && Matches("lighting", "68e77812e49205a7c0617577d5ce70976ed7f1e1deb565c9ce49a27e1259fbe1");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // Some RSV source archives ship the CP data without the music. Only
    // check literal local references from its known, unconditional manifest.
    // Never remove content patches, substitute sounds or change enabled mods.
    private static int MissingRidgesideMusic(string folder) =>
        RidgesideMusicNames(folder).Count(name => !LocalFile(folder, "Assets/Music/" + name));

    private static IEnumerable<string> RidgesideMusicNames(string folder)
    {
        var directory = Path.Combine(folder, "Data");
        var path = Path.Combine(directory, "Music.json");
        if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024 ||
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Array.Empty<string>();
        using var doc = ReadManifest(path);
        if (!Property(doc.RootElement, "Changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        const string prefix = "{{AbsoluteFilePath: Assets/Music/";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes.EnumerateArray())
        {
            if (String(change, "Target") != "Data/AudioChanges" || String(change, "Action") != "EditData" ||
                Property(change, "When", out _) || Property(change, "Enabled", out _) ||
                !Property(change, "Entries", out var entries) || entries.ValueKind != JsonValueKind.Object) continue;
            foreach (var entry in entries.EnumerateObject())
            {
                if (!Property(entry.Value, "FilePaths", out var media) || media.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in media.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: <= 210 } value ||
                        !value.StartsWith(prefix, StringComparison.Ordinal) ||
                        !value.EndsWith(".ogg}}", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = value[prefix.Length..^2];
                    if (name.IndexOfAny(new[] { '/', '\\', ':', '{', '}', '*', '?' }) >= 0 || name.Any(char.IsControl)) continue;
                    files.Add(name);
                    if (files.Count > 128) return Array.Empty<string>();
                }
            }
        }
        return files;
    }

    private static string? MissingAsset(string folder, Action<string>? trackLoad)
    {
        string path = Path.Combine(folder, "content.json");
        if (!LocalFile(folder, "content.json")) return "content.json";
        if (!File.Exists(path) || new FileInfo(path).Length > 512 * 1024) return null;
        using var doc = ReadManifest(path);
        if (!Property(doc.RootElement, "Changes", out var changes) || changes.ValueKind != JsonValueKind.Array) return null;
        int count = 0;
        foreach (var patch in changes.EnumerateArray())
        {
            if (++count > 128) break;
            if (Property(patch, "When", out _) || Property(patch, "Enabled", out _) ||
                String(patch, "Action") is not ("EditImage" or "EditMap" or "Load" or "Include") ||
                String(patch, "FromFile") is not { Length: > 0 and <= 240 } file) continue;
            file = file.Replace('\\', '/');
            if (file.IndexOfAny(new[] { '{','}',':','*','?',',','\0' }) >= 0 || file.Any(char.IsControl) ||
                file.Split('/').Any(part => part is "" or ".." or ".") || !Path.HasExtension(file)) continue;
            if (!LocalFile(folder, file)) return file;
            // Only static, unconditional, whole-asset Load requests. In
            // particular, multiple EditImage overlays can coexist.
            if (trackLoad is not null && String(patch, "Action") == "Load" &&
                !Property(patch, "Priority", out _) && !Property(patch, "TargetLocale", out _) &&
                String(patch, "Target") is { Length: > 0 and <= 200 } target &&
                target.IndexOfAny(new[] { '{', '}', '*', '?', ',' }) < 0 && !target.Any(char.IsControl))
            {
                string name = target.Trim().Replace((char)92, '/');
                if (name.Length > 0) trackLoad(name);
            }
        }
        return null;
    }

    private static bool LocalFile(string folder, string relative)
    {
        // Leave ambiguous paths and links to SMAPI. Its lookup can also
        // resolve case differences on case-sensitive volumes.
        if (File.Exists(Path.Combine(folder, relative))) return true;
        string path = folder;
        foreach (string name in relative.Split('/'))
        {
            if (!Directory.Exists(path)) return false;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
            string? next = Directory.EnumerateFileSystemEntries(path)
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
            if (next == null) return false;
            path = next;
        }
        return File.Exists(path);
    }

    // A recovery action uses the same dependency closure as the normal UI.
    // Require another confirmation if anything in that closure has changed.
    public ModPackage[] PreviewDisable(string id)
    {
        lock (transaction)
        {
            var next = BuildSelection(false, new[] { id });
            return entries.Where((p, i) => p.Enabled && !next[i].Enabled).ToArray();
        }
    }

    public void DisableConfirmed(string id, IReadOnlyList<ModPackage> preview)
    {
        lock (transaction)
        {
            var affected = PreviewDisable(id);
            if (affected.Length == 0 || !affected.SequenceEqual(preview))
                throw new InvalidOperationException("勾选已变化，请重新确认要停用的 Mod。");
            SetEnabled(id, false);
        }
    }
}
