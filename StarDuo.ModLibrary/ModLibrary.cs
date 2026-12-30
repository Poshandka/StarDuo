using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using StarDuo.Compatibility;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StarDuo.ModLibrary;

public sealed record ModDependency(string UniqueID, bool IsRequired = true, string? MinimumVersion = null);
public sealed record ModPackage(string Key, string UniqueID, string Name, string Version,
    string? EntryDll, string? ContentPackFor, ModDependency[] Dependencies,
    bool Enabled = true, bool PendingDelete = false)
{
    // Older catalogs omit this field. An empty value means the manifest was
    // read successfully and does not advertise a Nexus page.
    public string? NexusId { get; init; }
    public string? ContentPackMinimumVersion { get; init; }
    // Old activation links may still be in use. Retire their targets only
    // after a successful publish, even across repeated imports and relaunches.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ReplacedKeys { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? NexusFilesUrl => uint.TryParse(NexusId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
        ? $"https://www.nexusmods.com/stardewvalley/mods/{id.ToString(CultureInfo.InvariantCulture)}?tab=files" : null;
    public string TitleWithNexusId(string name) => NexusId is { Length: > 0 } id ? name + " #" + id : name;
}
// Keep comparison data separate from the installed catalog, including pending deletions.
public sealed record ModImportDuplicate(ModPackage Installed, string IncomingVersion)
{
    public bool SameVersion => string.Equals(Installed.Version, IncomingVersion, StringComparison.Ordinal);

    internal string? Supplement { get; init; }
    public string UpdateLabel => Supplement is not null ? $"{Label(Installed.Name)} · {Supplement}（保留 {Label(Installed.Version)}）" : $"{Label(Installed.Name)} {Label(Installed.Version)} → {Label(IncomingVersion)}";
    public string SkipLabel => $"{Label(Installed.Name)} · {SkipReason ?? "有新版本，未替换"}（已有 {Label(Installed.Version)}，导入 {Label(IncomingVersion)}）";

    // Only replace a plain release with a demonstrably newer release. Leave
    // all prerelease and unofficial orderings to SMAPI, as for dependencies.
    internal string? SkipReason
    {
        get
        {
            if (Installed.PendingDelete) return "待删除";
            if (SameVersion) return "同版本";
            if (ModCatalogEntry.Release(Installed.Version) is not { } current ||
                ModCatalogEntry.Release(IncomingVersion) is not { } incoming) return "无法比较版本";
            return incoming == current ? "同版本" : incoming < current ? "版本较旧" : null;
        }
    }

    internal static string Label(string version)
    {
        string text = version.Length > 48 ? version[..48] + "…" : version;
        return text.Replace('\r', ' ').Replace('\n', ' ');
    }

    public override string ToString() => SameVersion
        ? $"{Installed.UniqueID}　同版本 {Label(Installed.Version)}"
        : $"{Installed.UniqueID}　已安装 {Label(Installed.Version)}，导入包 {Label(IncomingVersion)}";
}

public sealed record ImportLimits(int Entries = 30000, long TotalBytes = 2L * 1024 * 1024 * 1024, long FileBytes = 128L * 1024 * 1024);
public sealed record ModState(ModPackage Package, bool Activated, bool RequiresRestart)
{
    public ShaderPerspective? Perspective { get; init; }
    public string PackageWarning { get; init; } = "";
}

/// <summary>
/// Stores original mod packages outside SMAPI's scan root. A launch-time directory
/// transaction exposes only enabled packages through relative sandbox-local links.
/// No imported code is executed by this library, and activation is not a load-success claim.
/// </summary>
public sealed partial class ModLibrary
{
    private const string DynamicShaderId = "Nook.DynamicShader";
    public const string RadianceId = "phuicmt.SDVRadiance";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_.-]{1,200}$", RegexOptions.CultureInvariant);
    private readonly string root, packages, activeRoot, catalog;
    private readonly ImportLimits limits;
    private readonly object transaction = new();
    private readonly ConcurrentDictionary<string, string> legacyNexusIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> frameworkArchives = new(StringComparer.OrdinalIgnoreCase);
    private List<ModPackage> entries;

    public ModLibrary(string libraryRoot, string smapiModsRoot, ImportLimits? limits = null, string? filesFolder = null)
    {
        root = Path.GetFullPath(libraryRoot);
        packages = Path.Combine(root, "Packages");
        activeRoot = Path.Combine(Path.GetFullPath(smapiModsRoot), "StarDuo");
        catalog = Path.Combine(root, "catalog.json");
        this.limits = limits ?? new();
        Directory.CreateDirectory(packages);
        Directory.CreateDirectory(Path.GetDirectoryName(activeRoot)!);
        entries = File.Exists(catalog)
            ? JsonSerializer.Deserialize<List<ModPackage>>(File.ReadAllText(catalog), Json) ?? throw new InvalidDataException("模组清单为空。")
            : new();
        ValidateCatalog();
        filesRoot = filesFolder is null ? null : Path.GetFullPath(filesFolder);
        OpenFiles();
    }

    public IReadOnlyList<ModState> GetStates()
    {
        lock (transaction)
        {
            var activated = ReadActivated();
            var skipped = StartupSkips();
            return entries.Select(entry =>
            {
                bool active = activated.Contains(entry.Key);
                var skip = skipped?.GetValueOrDefault(entry.UniqueID);
                return new ModState(entry, active, entry.PendingDelete || (entry.Enabled && skip is null) != active ||
                    entry.ReplacedKeys?.Any(activated.Contains) == true) { PackageWarning = skip?.Details ?? "" };
            }).ToArray();
        }
    }

    public IReadOnlyList<ModState> GetManagementStates() => InspectPackages(GetStates()).Select(state =>
    {
        var package = state.Package;
        if (!package.PendingDelete && IsDynamicShader(package))
            state = state with { Perspective = ReadPerspective(package) };
        if (package.NexusId is not null) return state;
        if (!legacyNexusIds.TryGetValue(package.Key, out var id))
        {
            // Backfill only when the manager is opened, off the game thread.
            try
            {
                using var doc = ReadManifest(FindManifest(PackagePath(package.Key)));
                if (!string.Equals(String(doc.RootElement, "UniqueID"), package.UniqueID, StringComparison.OrdinalIgnoreCase)) return state;
                legacyNexusIds[package.Key] = id = NexusIdFrom(doc.RootElement);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return state;
            }
        }
        return state with { Package = package with { NexusId = id } };
    }).ToArray();

    // Store IDs only. No device paths or raw exception text in exported reports.
    private readonly HashSet<string> invalidBundles = new(StringComparer.OrdinalIgnoreCase);
    public string[] InvalidBundleIds
    {
        get { lock (transaction) return invalidBundles.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(); }
    }
    public int AddedFromBundle { get; private set; }

    public void InstallBundledFrameworks(string bundle)
    {
        string folder = Path.Combine(bundle, "FrameworkMods");
        lock (transaction)
        {
            invalidBundles.Clear();
            frameworkArchives.Clear();
            AddedFromBundle = 0;
            var installed = entries.Select(p => p.UniqueID).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Register lazily. An optional framework never replaces an installed package
            // and is materialized only when an enabled mod actually requires it.
            supportRoot = Path.Combine(bundle, "OptionalModSupport");
            string furniture = Path.Combine(supportRoot, "FurnitureFramework.3.3.0.zip");
            if (File.Exists(furniture))
                frameworkArchives["leroymilo.FurnitureFramework"] = furniture;
            if (!Directory.Exists(folder)) { ReconcileEnabled(); return; }
            foreach (var archive in Directory.EnumerateFiles(folder, "*.zip"))
            {
                string id = Path.GetFileNameWithoutExtension(archive);
                if (!IdPattern.IsMatch(id))
                {
                    invalidBundles.Add("InvalidBundleId");
                    continue;
                }
                frameworkArchives[id] = archive;
                string marker = Path.Combine(root, ".framework-" + id);
                if (File.Exists(marker)) continue;
                if (!installed.Contains(id))
                {
                    if (TryImportFramework(id, archive) is null) continue;
                    installed.Add(id);
                    AddedFromBundle++;
                }
                // The catalog is durable before the receipt. A retry after an
                // interrupted import must not replace the user's copy.
                File.WriteAllText(marker, "1");
            }
            ReconcileEnabled();
        }
    }

    private ModPackage? TryImportFramework(string id, string path)
    {
        using var archive = File.OpenRead(path);
        try { return ImportZip(archive, false, expectedFramework: id).Single(); }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            // Bad input is local to this archive. Storage and catalog I/O errors
            // must still stop the operation. Never write a receipt on failure.
            frameworkArchives.Remove(id);
            invalidBundles.Add(id);
            return null;
        }
    }

    private void ReconcileEnabled()
    {
        var next = WithDependencies(entries);
        if (!entries.SequenceEqual(next)) Save(next);
    }

    private List<ModPackage> WithDependencies(List<ModPackage> packages, IReadOnlyList<ModPackage>? imported = null) =>
        BuildSelection(true, packages.Where(entry => entry.Enabled && !entry.PendingDelete)
            .Select(entry => entry.UniqueID).ToArray(), packages, imported);

    public void InstallBundledCosmetics(string bundle)
    {
        foreach(var (id,enabled) in new[]{("DaisyNiko.EarthyRecolour",true),("Nyapu.Portraits",false)}){
            string marker=Path.Combine(root,".seeded-"+id);
            string archive=Path.Combine(bundle,"CosmeticMods",id+".zip");
            if(File.Exists(marker)||!File.Exists(archive))continue;
            if(!entries.Any(e=>string.Equals(e.UniqueID,id,StringComparison.OrdinalIgnoreCase))){
                using var input=File.OpenRead(archive);
                ImportZip(input,enabled);
            }
            File.WriteAllText(marker,"1");
        }
    }

    public IReadOnlyList<ModPackage> ImportZip(Stream stream)=>ImportZip(stream,true);
    public IReadOnlyList<ModPackage> ImportMissing(Stream stream, ICollection<ModPackage> alreadyInstalled) =>
        ImportZip(stream, true, alreadyInstalled);

    public IReadOnlyList<ModPackage> ImportMissingWithDetails(Stream stream, ICollection<ModImportDuplicate> duplicates) =>
        ImportMissingWithDetails(stream, duplicates, CancellationToken.None);

    public IReadOnlyList<ModPackage> ImportMissingWithDetails(Stream stream, ICollection<ModImportDuplicate> duplicates,
        CancellationToken cancellation) =>
        ImportZip(stream, true, duplicates: duplicates, cancellation: cancellation);

    /// <summary>Explicit picker only. Unattended scans keep their skip-only duplicate policy.</summary>
    public IReadOnlyList<ModPackage> ImportOrUpdate(Stream stream, ICollection<ModImportDuplicate> skipped,
        ICollection<ModImportDuplicate> updated) => ImportOrUpdate(stream, skipped, updated, CancellationToken.None);

    public IReadOnlyList<ModPackage> ImportOrUpdate(Stream stream, ICollection<ModImportDuplicate> skipped,
        ICollection<ModImportDuplicate> updated, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(updated);
        if (skipped.IsReadOnly || updated.IsReadOnly) throw new ArgumentException("导入结果列表不可写。");
        var ignored = new List<ModImportDuplicate>();
        var changes = new List<ModImportDuplicate>();
        var result = ImportZip(stream, true, duplicates: ignored, updates: changes, cancellation: cancellation);
        // Don't announce updates that failed validation or catalog commit.
        foreach (var item in ignored) skipped.Add(item);
        foreach (var item in changes) updated.Add(item);
        return result;
    }

    private IReadOnlyList<ModPackage> ImportZip(Stream stream, bool enabled, ICollection<ModPackage>? alreadyInstalled = null,
        string? expectedFramework = null, ICollection<ModImportDuplicate>? duplicates = null,
        List<ModImportDuplicate>? updates = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string staging = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var moved = new List<string>();
        try
        {
            var manifests = new List<string>();
            var directories = new HashSet<string>(StringComparer.Ordinal);
            var buffer = new byte[65536];
            ZipArchive archive;
            try { archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException("无法打开 ZIP 压缩包，请检查文件是否完整。", error);
            }
            using (archive)
            {
                var paths = ValidateArchive(archive, cancellation);
                foreach (var (entry, relative) in paths)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var destination = Path.Combine(staging, relative);
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        Directory.CreateDirectory(destination);
                        continue;
                    }
                    var parent = Path.GetDirectoryName(destination)!;
                    if (directories.Add(parent)) Directory.CreateDirectory(parent);
                    using var input = entry.Open();
                    using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
                    if (Path.GetFileName(destination).Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                        manifests.Add(destination);
                    long written = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        written += count;
                        if (written > entry.Length || written > limits.FileBytes)
                            throw new InvalidDataException("压缩包中的文件超过了声明的大小。");
                        output.Write(buffer, 0, count);
                    }
                    if (written != entry.Length) throw new InvalidDataException("压缩包中的文件不完整。");
                }
            }
            var roots = new List<string>();
            var imported = new List<ModPackage>();
            foreach (var manifest in manifests.OrderBy(path => path.Length))
            {
                cancellation.ThrowIfCancellationRequested();
                string modRoot = Path.GetDirectoryName(manifest)!;
                if (roots.Any(parent => IsWithin(modRoot, parent))) continue;
                ModPackage entry;
                try { entry = ParseManifest(manifest) with { Enabled=enabled }; }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidDataException("清单字段类型不正确，请检查名称、版本和依赖项。", ex);
                }
                NormalizePackPaths(modRoot, entry);
                SupplyBabyPigTexture(modRoot, entry);
                roots.Add(modRoot);
                imported.Add(entry);
            }
            if (expectedFramework is not null && (imported.Count != 1 ||
                !string.Equals(imported[0].UniqueID, expectedFramework, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("内置前置与清单不匹配：" + expectedFramework);
            if (imported.Count == 0) throw new InvalidDataException("没有找到 SMAPI 的 manifest.json。请选择完整的模组包。");
            lock (transaction)
            {
                var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in imported)
                    if (!ids.TryAdd(entry.UniqueID, entry.Version))
                        throw new InvalidDataException($"同一压缩包中有两个模组使用了相同的标识：{entry.UniqueID}（{ModImportDuplicate.Label(ids[entry.UniqueID])}、{ModImportDuplicate.Label(entry.Version)}）。请只保留一份后重新导入。");
                var existing = entries.ToDictionary(entry => entry.UniqueID, StringComparer.OrdinalIgnoreCase);
                for (int index = imported.Count - 1; index >= 0; index--)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!existing.TryGetValue(imported[index].UniqueID, out var installed)) continue;
                    if (alreadyInstalled is null && duplicates is null)
                        throw new InvalidDataException("这个模组已安装：" + new ModImportDuplicate(installed, imported[index].Version));
                    var duplicate = new ModImportDuplicate(installed, imported[index].Version);
                    if (updates is not null && duplicate.SkipReason is null)
                    {
                        var incoming = imported[index];
                        if (!string.Equals(incoming.ContentPackFor, installed.ContentPackFor, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(installed.UniqueID + " 的模组类型或内容包所属框架已改变，请核对来源。");
                        PreserveConfig(installed, roots[index]);
                        imported[index] = incoming with
                        {
                            Enabled = installed.Enabled,
                            ReplacedKeys = (installed.ReplacedKeys ?? Array.Empty<string>()).Append(installed.Key).ToArray()
                        };
                        updates.Add(duplicate);
                        continue;
                    }
                    if (updates is not null && !installed.PendingDelete &&
                        StageSupplement(installed, imported[index], roots[index], staging) is { } repair)
                    {
                        roots[index] = repair.Folder;
                        imported[index] = installed with
                        {
                            Key = imported[index].Key,
                            ReplacedKeys = (installed.ReplacedKeys ?? Array.Empty<string>()).Append(installed.Key).ToArray()
                        };
                        updates.Add(duplicate with { Supplement = repair.Summary });
                        continue;
                    }
                    alreadyInstalled?.Add(installed);
                    duplicates?.Add(duplicate);
                    roots.RemoveAt(index);
                    imported.RemoveAt(index);
                }
                // From the first move through catalog publication, finish the whole archive
                // even if the user stops the batch. Never publish a partial update.
                cancellation.ThrowIfCancellationRequested();
                if (imported.Count == 0) return imported;
                if (OperatingSystem.IsIOS())
                {
                    bool activeShader = entries.Any(entry => entry.Enabled && !entry.PendingDelete && IsLightingMod(entry));
                    string preferred = imported.Any(entry => entry.Enabled && StringComparer.OrdinalIgnoreCase.Equals(entry.UniqueID, RadianceId))
                        ? RadianceId : DynamicShaderId;
                    for (int index = 0; index < imported.Count; index++)
                    {
                        var package = imported[index];
                        if (package.ReplacedKeys is null && IsLightingMod(package) && (activeShader || !StringComparer.OrdinalIgnoreCase.Equals(package.UniqueID, preferred)))
                            imported[index] = package with { Enabled = false };
                    }
                }
                for (int index = 0; index < imported.Count; index++)
                {
                    var destination = Path.Combine(packages, imported[index].Key);
                    Directory.Move(roots[index], destination);
                    moved.Add(destination);
                }
                // Keep the original catalog position. Only genuinely new mods
                // may opt in their optional companion packs during import.
                var replacements = imported.Where(p => p.ReplacedKeys is not null)
                    .ToDictionary(p => p.UniqueID, StringComparer.OrdinalIgnoreCase);
                var additions = imported.Where(p => p.ReplacedKeys is null).ToArray();
                var next = entries.Select(p => replacements.GetValueOrDefault(p.UniqueID, p)).Concat(additions).ToList();
                Save(expectedFramework is null ? WithDependencies(next, additions) : next);
                moved.Clear(); // A failed Files publication must never roll back committed packages.
                foreach (var package in imported) PublishFolder(package);
            }
            return imported;
        }
        catch
        {
            foreach (var path in moved) Directory.Delete(path, recursive: true);
            throw;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    // Only operate on a newly extracted staging directory. Never touch the
    // user's archive, an existing installation, or a differently edited pack.
    private static void NormalizePackPaths(string root, ModPackage entry)
    {
        if (entry.EntryDll != null) return;
        if (entry.ContentPackFor == "Pathoschild.ContentPatcher" &&
            (entry.UniqueID is "nuupon.sss" or "yri.ProjectYellogRidgesideVillage" or "leroymilo.USJB"))
        {
            GuardOptionalImages(root, entry);
            return;
        }
        if (entry.Version != "1.0.0") return;
        if (entry.UniqueID == "Jedone.halloweenhatpack" && entry.ContentPackFor == "PeacefulEnd.FashionSense")
        {
            string hats = Path.Combine(root, "Hats");
            if (!Directory.Exists(hats)) return;
            foreach (string folder in Directory.EnumerateDirectories(hats))
            {
                foreach (string name in new[] { "hat.json", "hat.png" })
                {
                    var matches = Directory.EnumerateFiles(folder)
                        .Where(f => name.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (matches.Length != 1 || Path.GetFileName(matches[0]) == name) continue;
                    // A case-only move may be a no-op on the importing Mac.
                    var temp = Path.Combine(folder, ".rename-" + Guid.NewGuid().ToString("N"));
                    File.Move(matches[0], temp);
                    File.Move(temp, Path.Combine(folder, name));
                }
            }
        }
        if (entry.UniqueID != "yri.ProjectYellogSVE" || entry.ContentPackFor != "Pathoschild.ContentPatcher") return;
        string content = Path.Combine(root, "content.json");
        if (!File.Exists(content) || new FileInfo(content).Length > 262144) return;
        var bytes = File.ReadAllBytes(content);
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) !=
            "2404832A766CE530CBB547CD23F5CB9620F38D1D285024372A8CB382402898B6") return;
        string text = Encoding.UTF8.GetString(bytes);
        foreach (string season in new[] { "spring", "summer", "fall", "winter" })
        {
            string sprite = season + "_SVE_Tilesheet2";
            if (!File.Exists(Path.Combine(root, "assets", "Tilesheets", sprite + ".png"))) return;
            // Both the Target and FromFile refer to a non-existent plural.
            text = text.Replace(season + "_SVE_Tilesheets2", sprite, StringComparison.Ordinal);
        }
        File.WriteAllBytes(content, Encoding.UTF8.GetBytes(text));
    }

    private void PreserveConfig(ModPackage installed, string incoming)
    {
        // Whitelist only known player data. Never overlay stale binaries,
        // bundled presets, or arbitrary old Data directories onto a new mod.
        string source = PackagePath(installed.Key);
        Copy("config.json");
        if (installed.UniqueID.Equals("PeacefulEnd.FashionSense", StringComparison.OrdinalIgnoreCase))
            Copy("Data", "Outfits.json");

        void Copy(params string[] parts)
        {
            string? from = Resolve(source, parts, create: false);
            if (from is null) return;
            if (new FileInfo(from).Length > limits.FileBytes) throw new InvalidDataException("配置文件超过了导入大小上限。");
            File.Copy(from, Resolve(incoming, parts, create: true)!, overwrite: true);
        }

        string? Resolve(string folder, string[] parts, bool create)
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("无法从链接目录迁移配置。");
            for (int i = 0; i < parts.Length; i++)
            {
                bool directory = i < parts.Length - 1;
                var matches = Directory.EnumerateFileSystemEntries(folder)
                    .Where(f => Path.GetFileName(f).Equals(parts[i], StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 0)
                {
                    if (!create) return null;
                    folder = Path.Combine(folder, parts[i]);
                    if (directory) Directory.CreateDirectory(folder);
                    continue;
                }
                folder = matches[0];
                var kind = File.GetAttributes(folder) & (FileAttributes.ReparsePoint | FileAttributes.Directory);
                if (matches.Length > 1 || kind != (directory ? FileAttributes.Directory : 0))
                    throw new InvalidDataException(installed.UniqueID + " 的配置路径重复或不安全：" + parts[i]);
            }
            return folder;
        }
    }

    /// <summary>Updates the next-launch selection. Required installed dependencies follow it.</summary>
    public void SetEnabled(string uniqueID, bool enabled) => SetSelection(enabled, new[] { uniqueID });

    /// <summary>Applies one next-launch selection transaction. A null scope includes all installed packages.</summary>
    public int SetSelection(bool enabled, IReadOnlyCollection<string>? scope = null)
    {
        lock (transaction)
        {
            var next = BuildSelection(enabled, scope);
            // Restoring a bundled framework may append it to the proposal.
            int changed = next.Where((entry, index) => index >= entries.Count ||
                entry.Enabled != entries[index].Enabled || entry.PendingDelete != entries[index].PendingDelete).Count();
            if (changed != 0) Save(next);
            return changed;
        }
    }

    private List<ModPackage> BuildSelection(bool enabled, IReadOnlyCollection<string>? scope, List<ModPackage>? original = null,
        IReadOnlyList<ModPackage>? imported = null)
    {
        // Explicit enable and newly imported owners may opt in a known pair.
        // A launch-time reconciliation must preserve the user's existing choices.
        bool explicitSelection = original is null;
        original ??= entries;
        var next = original.ToList();
        var installed = next.Select((entry, index) => (entry, index)).Where(pair => !pair.entry.PendingDelete)
            .ToDictionary(pair => pair.entry.UniqueID, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var targets = scope is null ? installed.Values.ToArray() : scope.Select(id =>
            installed.TryGetValue(id, out int index) ? index
                : throw new InvalidOperationException("所选模组尚未安装：" + id)).ToArray();

        void Disable(IEnumerable<int> roots)
        {
            var dependents = next.Select((entry, index) => (entry, index))
                .Where(pair => pair.entry.Enabled && !pair.entry.PendingDelete)
                .SelectMany(pair => ModDiagnosticView.RequiredIDs(pair.entry).Select(id => (id, pair.index)))
                .ToLookup(edge => edge.id, edge => edge.index, StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<int>(roots);
            var visited = new HashSet<int>();
            while (pending.TryPop(out int index))
            {
                if (!visited.Add(index)) continue;
                var entry = next[index];
                if (entry.Enabled) next[index] = entry with { Enabled = false };
                foreach (int dependent in dependents[entry.UniqueID]) pending.Push(dependent);
            }
        }

        if (enabled) EnableRequired(next, targets, explicitSelection, imported);
        else Disable(targets);
        // Older unverified pairs retain their existing exclusive selection. Imports
        // still leave a newly added second lighting engine off until it is selected.
        if (OperatingSystem.IsIOS()
            && installed.TryGetValue(DynamicShaderId, out int dynamicShader)
            && installed.TryGetValue(RadianceId, out int radiance)
            && next[dynamicShader].Enabled && next[radiance].Enabled
            && (!VerifiedLightingEntry(next[dynamicShader]) || !VerifiedLightingEntry(next[radiance])))
        {
            bool requestsDynamic = enabled && targets.Contains(dynamicShader), requestsRadiance = enabled && targets.Contains(radiance);
            bool keepDynamic = requestsDynamic != requestsRadiance ? requestsDynamic
                : original[dynamicShader].Enabled && !original[radiance].Enabled;
            Disable(new[] { keepDynamic ? radiance : dynamicShader });
        }
        return next;
    }

    private void EnableRequired(List<ModPackage> next, IEnumerable<int> roots, bool explicitSelection,
        IReadOnlyList<ModPackage>? imported)
    {
        var byId = next.Select((entry, index) => (entry.UniqueID, index))
            .ToDictionary(pair => pair.UniqueID, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<int>(roots);
        var visited = new HashSet<int>();
        while (pending.TryPop(out int index))
        {
            if (!visited.Add(index)) continue;
            var entry = next[index];
            if (!entry.Enabled || entry.PendingDelete) next[index] = entry with { Enabled = true, PendingDelete = false };
            if (ModCompanion.For(entry) is { } companion && byId.TryGetValue(companion.Id, out int pack)
                && companion.Matches(next[pack]) && (explicitSelection || imported?.Contains(entry) == true))
                pending.Push(pack);
            // Only a deliberate selection opts in companion packs. A subsequent
            // app update or reconciliation must not change a previous decision.
            if (explicitSelection && ExpansionSet.For(entry) is { } set &&
                set.All(part => !byId.TryGetValue(part.Id, out int other) ||
                    ExpansionSet.Paired(set, entry, part, next[other])) &&
                (!byId.TryGetValue(set[0].Id, out int main) || !byId.TryGetValue(set[1].Id, out int code) ||
                    next[main].Version == next[code].Version))
                foreach (var part in set)
                    if (byId.TryGetValue(part.Id, out int other)) pending.Push(other);
            foreach (string id in ModDiagnosticView.RequiredIDs(entry))
            {
                if (!byId.TryGetValue(id, out int required))
                {
                    // A deleted built-in stays removed until a selected mod needs it again.
                    if (!frameworkArchives.TryGetValue(id, out string? archive)) continue;
                    if (TryImportFramework(id, archive) is not { } installed) continue;
                    required = next.Count;
                    next.Add(installed);
                    byId.Add(id, required);
                }
                if (!next[required].PendingDelete || frameworkArchives.ContainsKey(id)) pending.Push(required);
            }
        }
    }

    /// <summary>Queues removal; running mods retain their files until the next process launch.</summary>
    public void Remove(string uniqueID)
    {
        lock (transaction)
        {
            var next = BuildSelection(false, new[] { uniqueID });
            int index = next.FindIndex(entry => entry.UniqueID.Equals(uniqueID, StringComparison.OrdinalIgnoreCase));
            next[index] = next[index] with { PendingDelete = true };
            Save(next);
        }
    }

    public void UndoRemove(string uniqueID)
    {
        lock (transaction)
            Save(entries.Select(entry => entry.UniqueID.Equals(uniqueID, StringComparison.OrdinalIgnoreCase)
                ? entry with { PendingDelete = false } : entry).ToList());
    }

    /// <summary>Must run only before constructing SMAPI, when no game session owns the files.</summary>
    public void ApplyBeforeGameStart() => ApplyBeforeGameStart(null);

    public ModLoadResult[] ApplyBeforeGameStart(StartupTrial? trial)
    {
        lock (transaction)
        {
            if (filesRoot is not null)
                foreach (var p in entries)
                    if (published.TryGetValue(p.Key, out string? folder) &&
                        (!OrdinaryDirectory(filesRoot) || !OrdinaryDirectory(folder) || ReadKey(folder) != p.Key))
                        unavailable.Add(p.Key);
            ReconcileEnabled();
            var skipped = StartupSkips(trial?.Root);
            if (trial is not null && !TrialPackages(skipped!).SequenceEqual(trial.Affected))
                throw new InvalidOperationException("排查范围已变化，请重新确认。");
            PublishSelection(skipped);
            return skipped?.Values.ToArray() ?? Array.Empty<ModLoadResult>();
        }
    }

    private void PublishSelection(Dictionary<string, ModLoadResult>? skipped)
    {
        var selected = entries.Where(entry => entry.Enabled && !entry.PendingDelete &&
            skipped?.ContainsKey(entry.UniqueID) != true).ToArray();
        foreach (var entry in selected)
        {
            string folder = PackagePath(entry.Key);
            if (!Directory.Exists(folder))
                throw new InvalidDataException("找不到已安装模组的文件夹：" + entry.Name);
            if (entry.UniqueID == "leroymilo.USJB" && entry.Version == "2.5.1" &&
                entry.ContentPackFor == "Pathoschild.ContentPatcher")
                SupplyBuildingImages(folder);
            SupplyBabyPigTexture(folder, entry);
            // Dependency versions, optional dependencies and load failures are
            // resolved by SMAPI itself, which can skip one broken Mod safely.
        }
        string parent = Path.GetDirectoryName(activeRoot)!;
        // Reuse the published selection only if the receipt and the links on disk agree.
        if (!entries.Any(entry => entry.PendingDelete || entry.ReplacedKeys is not null) && File.Exists(Path.Combine(activeRoot, ".activation.json"))
            && ReadActivated().SetEquals(selected.Select(entry => entry.Key))
            && Directory.EnumerateFileSystemEntries(activeRoot).Count() == selected.Length + 1
            && selected.All(entry => {
                var link = new DirectoryInfo(Path.Combine(activeRoot, entry.Key));
                return link.LinkTarget is string target && Path.GetFullPath(target, activeRoot) == PackagePath(entry.Key);
            }))
            return;
        string next = Path.Combine(parent, ".StarDuo-next-" + Guid.NewGuid().ToString("N"));
        string previous = Path.Combine(parent, ".StarDuo-previous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(next);
        bool oldMoved = false, nextMoved = false;
        try
        {
            foreach (var entry in selected)
                Directory.CreateSymbolicLink(Path.Combine(next, entry.Key), Path.GetRelativePath(next, PackagePath(entry.Key)));
            File.WriteAllText(Path.Combine(next, ".activation.json"), JsonSerializer.Serialize(selected.Select(entry => entry.Key), Json));
            if (Directory.Exists(activeRoot)) { Directory.Move(activeRoot, previous); oldMoved = true; }
            Directory.Move(next, activeRoot); nextMoved = true;
        }
        catch
        {
            if (!nextMoved && oldMoved) Directory.Move(previous, activeRoot);
            throw;
        }
        finally
        {
            if (Directory.Exists(next)) RemoveActivationDirectory(next);
            if (nextMoved && oldMoved) RemoveActivationDirectory(previous);
        }
        // Move removed packages to recoverable storage only after links are switched.
        foreach (string key in entries.SelectMany(entry => entry.ReplacedKeys ?? Array.Empty<string>())
            .Concat(entries.Where(entry => entry.PendingDelete).Select(entry => entry.Key)))
        {
            string source = PackagePath(key);
            string trash = Path.Combine(root, "Removed", key);
            if (OrdinaryDirectory(source) && (!published.ContainsKey(key) ||
                (OrdinaryDirectory(filesRoot!) && ReadKey(source) == key && !unavailable.Contains(key))))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
                Directory.Move(source, trash);
                published.TryRemove(key, out _);
            }
        }
        Save(entries.Where(entry => !entry.PendingDelete)
            .Select(entry => entry.ReplacedKeys is null ? entry : entry with { ReplacedKeys = null }).ToList());
    }

    private List<(ZipArchiveEntry Entry, string Relative)> ValidateArchive(ZipArchive archive, CancellationToken cancellation, ImportLimits? upper = null)
    {
        var bound = upper ?? limits;
        if (archive.Entries.Count > bound.Entries) throw new InvalidDataException("压缩包中的文件和文件夹数量超过了导入上限。");
        long total = 0;
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(ZipArchiveEntry Entry, string Relative)>();
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            string normalized = entry.FullName.Replace('\\', '/').Normalize(NormalizationForm.FormC);
            bool directory = normalized.EndsWith('/');
            normalized = normalized.TrimEnd('/');
            string[] segments = normalized.Split('/');
            if (normalized.StartsWith('/') || segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.Any(character => char.IsControl(character) || character == ':') || segment.EndsWith('.') || segment.EndsWith(' ')))
                throw new InvalidDataException("压缩包中的路径不安全：" + entry.FullName);
            int mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (mode is not (0 or 0x8000 or 0x4000)) throw new InvalidDataException("无法导入链接或特殊文件。");
            if (!paths.TryAdd(normalized, directory)) throw new InvalidDataException("压缩包中有重复或仅大小写不同的路径：" + normalized);
            if (!directory && directories.Contains(normalized))
                throw new InvalidDataException("压缩包中的文件与文件夹同名：" + normalized);
            for (int count = 1; count < segments.Length; count++)
            {
                string prefix = string.Join('/', segments.Take(count));
                if (paths.TryGetValue(prefix, out bool isDirectory) && !isDirectory)
                    throw new InvalidDataException("压缩包中的同一路径同时用于文件和文件夹：" + prefix);
                directories.Add(prefix);
            }
            if (directory) directories.Add(normalized);
            if (segments.Contains("__MACOSX") || segments.Last() == ".DS_Store") continue;
            entries.Add((entry, normalized));
        }
        var profile = DesktopModSource.ArchivePrefix(directories, paths);
        if (profile != null)
        {
            entries.RemoveAll(item => !item.Relative.StartsWith(profile,StringComparison.OrdinalIgnoreCase) ||
                item.Relative.Length == profile.Length || item.Relative[profile.Length] == '.');
            if (entries.Count == 0) throw new InvalidDataException("desktop/Mods 里没有可导入的桌面模组。");
        }
        // Only selected items will be opened. Keep the entry, link and path
        // checks above for the entire archive, even for ignored profiles.
        foreach (var (entry, _) in entries)
        {
            if (entry.Length < 0 || entry.Length > bound.FileBytes || entry.Length > bound.TotalBytes - total)
                throw new InvalidDataException("压缩包超过了导入大小上限。");
            total += entry.Length;
        }
        return entries;
    }

    private static string FindManifest(string directory)
    {
        string path = Path.Combine(directory, "manifest.json");
        return File.Exists(path) ? path : Directory.EnumerateFiles(directory)
            .FirstOrDefault(file => Path.GetFileName(file).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    private static JsonDocument ReadManifest(string path) => JsonDocument.Parse(File.ReadAllText(path),
        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    private static string NexusIdFrom(JsonElement manifest)
    {
        if (!Property(manifest, "UpdateKeys", out var keys) || keys.ValueKind != JsonValueKind.Array) return "";
        foreach (var key in keys.EnumerateArray())
        {
            if (key.ValueKind != JsonValueKind.String || key.GetString() is not { } raw) continue;
            int colon = raw.IndexOf(':');
            if (colon < 0 || !raw.AsSpan(0, colon).Trim().Equals("Nexus", StringComparison.OrdinalIgnoreCase)) continue;
            var value = raw.AsSpan(colon + 1);
            int subkey = value.IndexOf('@');
            if (subkey >= 0) value = value[..subkey];
            if (uint.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
                return id.ToString(CultureInfo.InvariantCulture);
        }
        return "";
    }

    private static ModPackage ParseManifest(string path)
    {
        using var manifest = ReadManifest(path);
        var data = manifest.RootElement;
        string id = String(data, "UniqueID") ?? throw new InvalidDataException("模组清单缺少 UniqueID（唯一标识）。");
        if (!IdPattern.IsMatch(id)) throw new InvalidDataException("SMAPI 模组标识无效：" + id);
        string name = String(data, "Name") ?? throw new InvalidDataException(id + " 的清单缺少 Name（名称）。");
        string version = String(data, "Version") ?? throw new InvalidDataException(id + " 的清单缺少 Version（版本）。");
        string? entryDll = String(data, "EntryDll");
        string? contentPack = Property(data, "ContentPackFor", out var pack) ? String(pack, "UniqueID") : null;
        if (string.IsNullOrWhiteSpace(entryDll) == string.IsNullOrWhiteSpace(contentPack))
            throw new InvalidDataException(id + " 的清单需要指定 EntryDll（入口文件）或 ContentPackFor（内容包对应的模组），两者只能选一个。");
        if (entryDll is not null)
        {
            string entry = entryDll.Replace('\\', '/');
            if (entry.StartsWith('/') || entry.Split('/').Any(part => part is ".." or "." || part.Contains(':')) ||
                !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, entry)))
                throw new InvalidDataException(id + " 的入口文件不存在或路径不安全。");
        }
        var dependencies = new List<ModDependency>();
        if (Property(data, "Dependencies", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array) throw new InvalidDataException(id + " 的清单中 Dependencies（依赖项）格式有误。");
            foreach (var dependency in list.EnumerateArray())
                dependencies.Add(new ModDependency(String(dependency, "UniqueID") ?? throw new InvalidDataException("依赖项缺少 UniqueID（唯一标识）。"),
                    !Property(dependency, "IsRequired", out var required) || required.GetBoolean(), String(dependency, "MinimumVersion")));
        }
        return new ModPackage(Guid.NewGuid().ToString("N"), id, name, version, entryDll, contentPack, dependencies.ToArray())
            { NexusId = NexusIdFrom(data), ContentPackMinimumVersion = String(pack, "MinimumVersion") };
    }

    private void Save(List<ModPackage> next)
    {
        for (int i = 0; i < next.Count; i++)
            if (next[i].NexusId is null && legacyNexusIds.TryGetValue(next[i].Key, out var id))
                next[i] = next[i] with { NexusId = id };
        string temporary = catalog + ".writing";
        File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
        File.Move(temporary, catalog, overwrite: true);
        entries = next;
    }

    private HashSet<string> ReadActivated()
    {
        var path = Path.Combine(activeRoot, ".activation.json");
        return File.Exists(path) ? new(JsonSerializer.Deserialize<string[]>(File.ReadAllText(path), Json) ?? Array.Empty<string>(), StringComparer.Ordinal) : new();
    }

    private void ValidateCatalog()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool ValidKey(string key) => Guid.TryParseExact(key, "N", out _) && keys.Add(key);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            if (!ValidKey(entry.Key) || !IdPattern.IsMatch(entry.UniqueID) || !ids.Add(entry.UniqueID)
                || entry.ReplacedKeys?.All(ValidKey) == false)
                throw new InvalidDataException("模组清单中有无效或重复的模组包。");
    }

    private bool VerifiedLightingEntry(ModPackage entry)
    {
        if (string.IsNullOrWhiteSpace(entry.EntryDll)) return false;
        string folder = PackagePath(entry.Key);
        try
        {
            string file = Path.GetFullPath(Path.Combine(folder, entry.EntryDll.Replace('\\', '/')));
            if (!IsWithin(file, folder)) return false;
            // Re-read the installed entry so a replaced DLL or an old catalog
            // cannot inherit a previous module's verified status.
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return false;
            var metadata = pe.GetMetadataReader();
            var module = metadata.GetModuleDefinition();
            string name = metadata.GetString(module.Name);
            return Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase)
                && LightingModules.Matches(entry.UniqueID, name, metadata.GetGuid(module.Mvid))
                && LightingModules.MatchesImage(entry.UniqueID, stream);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsLightingMod(ModPackage entry) => StringComparer.OrdinalIgnoreCase.Equals(entry.UniqueID, DynamicShaderId)
        || StringComparer.OrdinalIgnoreCase.Equals(entry.UniqueID, RadianceId);

    private static bool IsWithin(string path, string parent) => path == parent || path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    private static bool Property(JsonElement value, string key, out JsonElement result)
    {
        if (value.ValueKind != JsonValueKind.Object) { result = default; return false; }
        foreach (var property in value.EnumerateObject())
            if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) { result = property.Value; return true; }
        result = default; return false;
    }
    private static string? String(JsonElement value, string key) => Property(value, key, out var result) && result.ValueKind != JsonValueKind.Null ? result.GetString() : null;

    private static void RemoveActivationDirectory(string path)
    {
        foreach (var directory in new DirectoryInfo(path).EnumerateDirectories())
        {
            if (directory.LinkTarget is null) throw new InvalidDataException("启用目录中有预期之外的普通文件或文件夹。");
            directory.Delete();
        }
        foreach (var file in Directory.GetFiles(path)) File.Delete(file);
        Directory.Delete(path);
    }
}
