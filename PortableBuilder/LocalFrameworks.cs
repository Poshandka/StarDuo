using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

internal static class LocalFrameworks
{
    private const int MaximumSize = 16 * 1024 * 1024;
    private static readonly Dictionary<string, string> Ids = new(StringComparer.Ordinal)
    {
        ["cp"] = "Pathoschild.ContentPatcher",
        ["spacecore"] = "spacechase0.SpaceCore",
        ["gmcm"] = "spacechase0.GenericModConfigMenu"
    };

    internal static string[] ParseSelection(string keys)
    {
        if (keys == "none") return [];
        string[] selected = keys.Split(',');
        if (selected.Any(key => !Ids.ContainsKey(key)) || selected.Distinct().Count() != selected.Length)
            throw new ArgumentException("Choose --frameworks none or a comma-separated subset of cp,spacecore,gmcm.");
        return selected;
    }

    internal static int Inspect(string kit, string keys, bool prepare) =>
        Process(kit, null, ParseSelection(keys), prepare);

    internal static void CopyToApp(string kit, string app, bool fetchMissing, string[]? selected = null)
    {
        // An omitted list keeps the old CLI's offline cache behavior. An empty list means none.
        Process(kit, app, selected ?? Ids.Keys.ToArray(), fetchMissing || selected != null);
    }

    internal static void CopyOffline(string app, bool includeAll, string[]? selected)
    {
        string[] keys = includeAll ? Ids.Keys.ToArray() : selected ?? [];
        if (keys.Length == 0) return;
        string? folder = Environment.GetEnvironmentVariable("STARDUO_OFFLINE_FRAMEWORKS");
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder))
            throw new InvalidDataException("A local framework cache is required for the selected Mods.");
        Process(folder, app, keys, fetchMissing: false, offline: true);
    }

    private static int Process(string kit, string? app, string[] keys, bool fetchMissing, bool offline = false)
    {
        if (keys.Length == 0) return 0;
        using var pinsStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PublicDependencies.json")
            ?? throw new InvalidDataException("Missing public dependency pins.");
        using var pins = JsonDocument.Parse(pinsStream);
        using var client = fetchMissing ? new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaximumSize } : null;
        var cache = new DirectoryInfo(offline ? kit : Path.Combine(kit, "framework-cache"));
        if (cache.Exists && (cache.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked framework cache folders are not supported.");
        var missing = new List<string>();
        bool failed = false;
        foreach (string key in keys)
        {
            string id = Ids[key];
            var pin = pins.RootElement.GetProperty("framework-" + id);
            string fileName = id + ".zip";
            var file = new FileInfo(Path.Combine(cache.FullName, fileName));
            string hash = pin[1].GetString()!;
            byte[]? bytes = null;
            try
            {
                bytes = ReadVerified(file, hash);
                if (offline && bytes == null)
                {
                    // The Mac assistant may use SHA-named cached downloads or canonical ZIP names.
                    bytes = ReadVerified(new FileInfo(Path.Combine(cache.FullName, hash)), hash);
                    if (bytes == null) throw new InvalidDataException("Missing or damaged offline framework: " + id);
                }
                if (bytes == null && client != null)
                {
                    if (app != null) Console.WriteLine("Downloading " + id + " from its pinned public source...");
                    bytes = Download(client, new Uri(pin[0].GetString()!), hash, file.FullName);
                }
            }
            catch (Exception error) when (app == null && error is IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException or InvalidDataException)
            {
                Console.Error.WriteLine("Framework " + key + ": " + error.Message);
                failed = true;
            }
            if (app == null)
            {
                string state = bytes != null ? "ready" : file.Exists ? "invalid" : "missing";
                Console.WriteLine($"FRAMEWORK {key} {state}");
                if (bytes == null) missing.Add(id);
                continue;
            }
            if (bytes == null)
            {
                if (file.Exists)
                    throw new InvalidDataException("Framework checksum mismatch: " + fileName + ". Retry with --with-frameworks.");
                missing.Add(id);
                continue;
            }
            string destination = Path.Combine(app, "FrameworkMods");
            Directory.CreateDirectory(destination);
            File.WriteAllBytes(Path.Combine(destination, fileName), bytes);
        }
        if (app != null && missing.Count > 0)
            Console.WriteLine("Optional frameworks not cached: " + string.Join(", ", missing) +
                ". Add --with-frameworks once to include them in this and later offline builds.");
        return failed ? 1 : app == null && missing.Count > 0 ? 3 : 0;
    }

    private static byte[]? ReadVerified(FileInfo file, string hash)
    {
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        using var stream = file.OpenRead();
        if (stream.Length > MaximumSize) return null;
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes)) == hash ? bytes : null;
    }

    private static byte[] Download(HttpClient client, Uri url, string hash, string path)
    {
        if (url.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Expected an HTTPS framework source.");
        byte[] bytes = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
            throw new InvalidDataException("Framework checksum mismatch: " + Path.GetFileName(path));
        string cache = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(cache);
        string temporary = Path.Combine(cache, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, bytes);
            // Never replace the cached archive until the new bytes have passed their pinned hash.
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
        return bytes;
    }
}
