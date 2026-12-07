using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

internal static class LocalFrameworks
{
    private const int MaximumSize = 16 * 1024 * 1024;

    internal static void CopyToApp(string kit, string app, bool fetchMissing)
    {
        using var pinsStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PublicDependencies.json")
            ?? throw new InvalidDataException("Missing public dependency pins.");
        using var pins = JsonDocument.Parse(pinsStream);
        using var client = fetchMissing ? new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaximumSize } : null;
        string cache = Path.Combine(kit, "framework-cache");
        var missing = new List<string>();
        foreach (var pin in pins.RootElement.EnumerateObject())
        {
            const string prefix = "framework-";
            if (!pin.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string id = pin.Name[prefix.Length..];
            string fileName = id + ".zip";
            string path = Path.Combine(cache, fileName);
            string hash = pin.Value[1].GetString()!;
            byte[] bytes;
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length > MaximumSize)
                    throw new InvalidDataException("Framework cache file is too large: " + fileName);
                bytes = File.ReadAllBytes(path);
            }
            else if (client != null)
            {
                var url = new Uri(pin.Value[0].GetString()!);
                if (url.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Expected an HTTPS framework source.");
                Console.WriteLine("Downloading " + id + " from its pinned public source...");
                bytes = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
            }
            else
            {
                missing.Add(id);
                continue;
            }
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
                throw new InvalidDataException("Framework checksum mismatch: " + fileName + ". Remove a bad cached copy and retry with --with-frameworks.");
            if (client != null && !File.Exists(path))
            {
                Directory.CreateDirectory(cache);
                string temporary = Path.Combine(cache, Path.GetRandomFileName());
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    // Concurrent builds have verified the same expected contents.
                    File.Move(temporary, path, true);
                }
                finally { File.Delete(temporary); }
            }
            string destination = Path.Combine(app, "FrameworkMods");
            Directory.CreateDirectory(destination);
            File.WriteAllBytes(Path.Combine(destination, fileName), bytes);
        }
        if (missing.Count > 0)
            Console.WriteLine("Optional frameworks not cached: " + string.Join(", ", missing) +
                ". Add --with-frameworks once to include them in this and later offline builds.");
    }
}
