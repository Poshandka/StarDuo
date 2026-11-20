using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StarDuo.ModLibrary;

public sealed record ModDependency(string UniqueID, bool IsRequired = true, string? MinimumVersion = null);
public sealed record ModPackage(string Key, string UniqueID, string Name, string Version,
    string? EntryDll, string? ContentPackFor, ModDependency[] Dependencies,
    bool Enabled = true, bool PendingDelete = false);
public sealed record ImportLimits(int Entries = 30000, long TotalBytes = 2L * 1024 * 1024 * 1024, long FileBytes = 128L * 1024 * 1024);
public sealed record ModState(ModPackage Package, bool Activated, bool RequiresRestart);

/// <summary>
/// Stores original mod packages outside SMAPI's scan root. A launch-time directory
/// transaction exposes only enabled packages through relative sandbox-local links.
/// No imported code is executed by this library, and activation is not a load-success claim.
/// </summary>
public sealed partial class ModLibrary
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_.-]{1,200}$", RegexOptions.CultureInvariant);
    private readonly string root, packages, activeRoot, catalog;
    private readonly ImportLimits limits;
    private List<ModPackage> entries;

    public ModLibrary(string libraryRoot, string smapiModsRoot, ImportLimits? limits = null)
    {
        root = Path.GetFullPath(libraryRoot);
        packages = Path.Combine(root, "Packages");
        activeRoot = Path.Combine(Path.GetFullPath(smapiModsRoot), "StarDuo");
        catalog = Path.Combine(root, "catalog.json");
        this.limits = limits ?? new();
        Directory.CreateDirectory(packages);
        Directory.CreateDirectory(Path.GetDirectoryName(activeRoot)!);
        entries = File.Exists(catalog)
            ? JsonSerializer.Deserialize<List<ModPackage>>(File.ReadAllText(catalog), Json) ?? throw new InvalidDataException("The mod catalog is empty.")
            : new();
        ValidateCatalog();
    }

    public IReadOnlyList<ModState> GetStates()
    {
        var activated = ReadActivated();
        return entries.Select(entry => new ModState(entry, activated.Contains(entry.Key),
            entry.PendingDelete || entry.Enabled != activated.Contains(entry.Key))).ToArray();
    }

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
    private IReadOnlyList<ModPackage> ImportZip(Stream stream,bool enabled)
    {
        string staging = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var moved = new List<string>();
        try
        {
            var manifests = new List<string>();
            var directories = new HashSet<string>(StringComparer.Ordinal);
            var buffer = new byte[65536];
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            {
                var paths = ValidateArchive(archive);
                foreach (var (entry, relative) in paths)
                {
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
                        written += count;
                        if (written > entry.Length || written > limits.FileBytes)
                            throw new InvalidDataException("An archive entry exceeds its declared size.");
                        output.Write(buffer, 0, count);
                    }
                    if (written != entry.Length) throw new InvalidDataException("An archive entry is incomplete.");
                }
            }
            var roots = new List<string>();
            var imported = new List<ModPackage>();
            foreach (var manifest in manifests.OrderBy(path => path.Length))
            {
                string modRoot = Path.GetDirectoryName(manifest)!;
                if (roots.Any(parent => IsWithin(modRoot, parent))) continue;
                var entry = ParseManifest(manifest) with { Enabled=enabled };
                if (entries.Concat(imported).Any(previous => previous.UniqueID.Equals(entry.UniqueID, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("A mod with this UniqueID is already installed: " + entry.UniqueID);
                roots.Add(modRoot);
                imported.Add(entry);
            }
            if (imported.Count == 0) throw new InvalidDataException("This archive has no SMAPI manifest.json. Import the mod release ZIP, not its source code.");
            for (int index = 0; index < imported.Count; index++)
            {
                var destination = Path.Combine(packages, imported[index].Key);
                Directory.Move(roots[index], destination);
                moved.Add(destination);
            }
            Save(entries.Concat(imported).ToList());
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

    /// <summary>Updates the next-launch selection. Required installed dependencies follow it.</summary>
    public void SetEnabled(string uniqueID, bool enabled)
    {
        var next = entries.ToList();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Change(string id, bool value)
        {
            int index = next.FindIndex(entry => entry.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || next[index].PendingDelete)
            {
                if (id.Equals(uniqueID, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected mod is not installed: " + id);
                // Preserve the requested selection. SMAPI reports a missing
                // dependency for this Mod without blocking the entire game.
                return;
            }
            if (!visiting.Add(id)) return;
            var entry = next[index];
            next[index] = entry with { Enabled = value };
            if (value)
                foreach (var dependency in RequiredDependencies(entry)) Change(dependency, true);
            else
                foreach (var dependent in next.Where(candidate => candidate.Enabled && !candidate.PendingDelete &&
                    RequiredDependencies(candidate).Contains(id, StringComparer.OrdinalIgnoreCase)).ToArray())
                    Change(dependent.UniqueID, false);
        }
        Change(uniqueID, enabled);
        Save(next);
    }

    /// <summary>Queues removal; running mods retain their files until the next process launch.</summary>
    public void Remove(string uniqueID)
    {
        SetEnabled(uniqueID, false);
        Save(entries.Select(entry => entry.UniqueID.Equals(uniqueID, StringComparison.OrdinalIgnoreCase)
            ? entry with { PendingDelete = true } : entry).ToList());
    }

    public void UndoRemove(string uniqueID) => Save(entries.Select(entry => entry.UniqueID.Equals(uniqueID, StringComparison.OrdinalIgnoreCase)
        ? entry with { PendingDelete = false } : entry).ToList());

    /// <summary>Must run only before constructing SMAPI, when no game session owns the files.</summary>
    public void ApplyBeforeGameStart()
    {
        var selected = entries.Where(entry => entry.Enabled && !entry.PendingDelete).ToArray();
        foreach (var entry in selected)
        {
            if (!Directory.Exists(Path.Combine(packages, entry.Key)))
                throw new InvalidDataException("An installed mod directory is missing: " + entry.Name);
            // Dependency versions, optional dependencies and load failures are
            // resolved by SMAPI itself, which can skip one broken Mod safely.
        }
        string parent = Path.GetDirectoryName(activeRoot)!;
        // Reuse the published selection only if the receipt and the links on disk agree.
        if (!entries.Any(entry => entry.PendingDelete) && File.Exists(Path.Combine(activeRoot, ".activation.json"))
            && ReadActivated().SetEquals(selected.Select(entry => entry.Key))
            && Directory.EnumerateFileSystemEntries(activeRoot).Count() == selected.Length + 1
            && selected.All(entry => {
                var link = new DirectoryInfo(Path.Combine(activeRoot, entry.Key));
                return link.LinkTarget is string target && Path.GetFullPath(target, activeRoot) == Path.Combine(packages, entry.Key);
            }))
            return;
        string next = Path.Combine(parent, ".StarDuo-next-" + Guid.NewGuid().ToString("N"));
        string previous = Path.Combine(parent, ".StarDuo-previous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(next);
        bool oldMoved = false, nextMoved = false;
        try
        {
            foreach (var entry in selected)
                Directory.CreateSymbolicLink(Path.Combine(next, entry.Key), Path.GetRelativePath(next, Path.Combine(packages, entry.Key)));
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
        foreach (var entry in entries.Where(entry => entry.PendingDelete).ToArray())
        {
            string source = Path.Combine(packages, entry.Key);
            string trash = Path.Combine(root, "Removed", entry.Key);
            if (Directory.Exists(source))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
                Directory.Move(source, trash);
            }
        }
        Save(entries.Where(entry => !entry.PendingDelete).ToList());
    }

    private List<(ZipArchiveEntry Entry, string Relative)> ValidateArchive(ZipArchive archive)
    {
        if (archive.Entries.Count > limits.Entries) throw new InvalidDataException("The archive has too many entries.");
        long total = 0;
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(ZipArchiveEntry, string)>();
        foreach (var entry in archive.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/').Normalize(NormalizationForm.FormC);
            bool directory = normalized.EndsWith('/');
            normalized = normalized.TrimEnd('/');
            string[] segments = normalized.Split('/');
            if (normalized.StartsWith('/') || segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.Any(character => char.IsControl(character) || character == ':') || segment.EndsWith('.') || segment.EndsWith(' ')))
                throw new InvalidDataException("Unsafe archive path: " + entry.FullName);
            int mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (mode is not (0 or 0x8000 or 0x4000)) throw new InvalidDataException("Links and special files cannot be imported.");
            if (entry.Length < 0 || entry.Length > limits.FileBytes || entry.Length > limits.TotalBytes - total)
                throw new InvalidDataException("The archive exceeds the import size limit.");
            total += entry.Length;
            if (!paths.TryAdd(normalized, directory)) throw new InvalidDataException("Duplicate or case-colliding archive path: " + normalized);
            if (!directory && directories.Contains(normalized))
                throw new InvalidDataException("An archive file collides with a directory: " + normalized);
            for (int count = 1; count < segments.Length; count++)
            {
                string prefix = string.Join('/', segments.Take(count));
                if (paths.TryGetValue(prefix, out bool isDirectory) && !isDirectory)
                    throw new InvalidDataException("An archive file is also used as a directory: " + prefix);
                directories.Add(prefix);
            }
            if (directory) directories.Add(normalized);
            if (segments.Contains("__MACOSX") || segments.Last() == ".DS_Store") continue;
            entries.Add((entry, Path.Combine(segments)));
        }
        return entries;
    }

    private static ModPackage ParseManifest(string path)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var data = manifest.RootElement;
        string id = String(data, "UniqueID") ?? throw new InvalidDataException("A manifest has no UniqueID.");
        if (!IdPattern.IsMatch(id)) throw new InvalidDataException("Invalid SMAPI UniqueID: " + id);
        string name = String(data, "Name") ?? throw new InvalidDataException(id + " has no Name.");
        string version = String(data, "Version") ?? throw new InvalidDataException(id + " has no Version.");
        string? entryDll = String(data, "EntryDll");
        string? contentPack = Property(data, "ContentPackFor", out var pack) ? String(pack, "UniqueID") : null;
        if (string.IsNullOrWhiteSpace(entryDll) == string.IsNullOrWhiteSpace(contentPack))
            throw new InvalidDataException(id + " must define either EntryDll or ContentPackFor.");
        if (entryDll is not null)
        {
            string entry = entryDll.Replace('\\', '/');
            if (entry.StartsWith('/') || entry.Split('/').Any(part => part is ".." or "." || part.Contains(':')) ||
                !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, entry)))
                throw new InvalidDataException(id + " has a missing or unsafe EntryDll.");
        }
        var dependencies = new List<ModDependency>();
        if (Property(data, "Dependencies", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array) throw new InvalidDataException(id + " has invalid Dependencies.");
            foreach (var dependency in list.EnumerateArray())
                dependencies.Add(new ModDependency(String(dependency, "UniqueID") ?? throw new InvalidDataException("A dependency has no UniqueID."),
                    !Property(dependency, "IsRequired", out var required) || required.GetBoolean(), String(dependency, "MinimumVersion")));
        }
        return new ModPackage(Guid.NewGuid().ToString("N"), id, name, version, entryDll, contentPack, dependencies.ToArray());
    }

    private void Save(List<ModPackage> next)
    {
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
        var keys = new HashSet<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            if (!Guid.TryParseExact(entry.Key, "N", out _) || !keys.Add(entry.Key) || !IdPattern.IsMatch(entry.UniqueID) || !ids.Add(entry.UniqueID))
                throw new InvalidDataException("The mod catalog contains an invalid or duplicate package.");
    }

    private static IEnumerable<string> RequiredDependencies(ModPackage entry) =>
        entry.Dependencies.Where(dependency => dependency.IsRequired).Select(dependency => dependency.UniqueID)
            .Concat(entry.ContentPackFor is null ? Array.Empty<string>() : new[] { entry.ContentPackFor });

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
            if (directory.LinkTarget is null) throw new InvalidDataException("An activation directory contains unexpected non-link data.");
            directory.Delete();
        }
        foreach (var file in Directory.GetFiles(path)) File.Delete(file);
        Directory.Delete(path);
    }
}
