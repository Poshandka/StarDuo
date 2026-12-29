using System.Text.Json;
using System.Text.Json.Nodes;

namespace StarDuo.ModLibrary;

public sealed record ShaderPerspective(bool? Enabled, string? Error = null)
{
    public const string Hint = "关闭可提高室外帧率，场景光照、柔光和景深也会随之关闭。";
    public const string Field = "EnablePerspective";
}

public sealed partial class ModLibrary
{
    private static bool IsDynamicShader(ModPackage package) =>
        string.Equals(package.UniqueID, DynamicShaderId, StringComparison.OrdinalIgnoreCase);

    private static (JsonObject Config, bool Enabled) LoadPerspective(string path, ModPackage package)
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        JsonObject config;
        try
        {
            using var input = File.OpenRead(path);
            config = JsonNode.Parse(input, options, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
            }) as JsonObject ?? throw new InvalidDataException("Mod 的 config.json 应为 JSON 对象。");
        }
        catch (FileNotFoundException) { config = new JsonObject(options); }

        if (config.TryGetPropertyValue(ShaderPerspective.Field, out var value))
        {
            if (value is JsonValue setting && setting.TryGetValue<bool>(out bool enabled))
                return (config, enabled);
            throw new InvalidDataException("config.json 中的 EnablePerspective 应为 true 或 false。");
        }
        // Version 1.1.0 initializes this option to true in ModConfig, even before the first launch.
        if (package.Version == "1.1.0") return (config, true);
        throw new InvalidDataException("此版本的 Mod 尚未提供 EnablePerspective 设置。");
    }

    private ShaderPerspective ReadPerspective(ModPackage package)
    {
        try { return new(LoadPerspective(Path.Combine(PackagePath(package.Key), "config.json"), package).Enabled); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            return new(null, "无法读取三维透视设置。" + e.Message);
        }
    }

    public void SetPerspective(string packageKey, bool enabled)
    {
        lock (transaction)
        {
            var package = entries.FirstOrDefault(item => item.Key == packageKey && !item.PendingDelete && IsDynamicShader(item))
                ?? throw new InvalidOperationException("DynamicShader 已移除，请重新打开 Mod 详情。");
            string path = Path.Combine(PackagePath(package.Key), "config.json");
            var (config, current) = LoadPerspective(path, package);
            if (current == enabled) return;
            config[ShaderPerspective.Field] = enabled;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
                    config.WriteTo(writer);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
    }
}
