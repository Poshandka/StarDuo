using System.Reflection;
using System.Text.Json;

// The driver, kit, host manifest and final IPA must all refer to the same build.
internal sealed record BuildIdentity(string version, string build, string sourceId, string method,
                                     string? commit, string? templateSHA256 = null)
{
    public const string Name = "StarDuoBuild.json";
    private static string Pin(string name) => typeof(BuildIdentity).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == name).Value ?? "";
    public static string Version => Pin("StarDuoRelease");

    public static BuildIdentity Read(JsonElement value)
    {
        var stamp = value.Deserialize<BuildIdentity>();
        if (stamp is not { method: "template", sourceId.Length: 64, templateSHA256: null }
            || stamp.version != Version || stamp.build != Pin("StarDuoBuild") || stamp.sourceId != Pin("StarDuoSourceId"))
            throw new InvalidDataException("Release, build or source mismatch in iOS template. Extract a fresh kit.");
        return stamp;
    }

    public static BuildIdentity ReadFile(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 4096)
            throw new InvalidDataException("Missing or invalid template identity. Extract a fresh kit.");
        using var data = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(data.RootElement);
    }

    public static BuildIdentity CheckKit(string kit)
    {
        if (File.ReadAllText(Path.Combine(kit, "VERSION")).Trim() != Version)
            throw new InvalidDataException("The template version differs from the kit. Extract a fresh kit.");
        return ReadFile(Path.Combine(kit, "local", Name));
    }

    // The release builder validates the binary plist, including iPad-specific overrides,
    // and embeds the resulting hash. Check the actual bytes again in the output ZIP.
    public static void CheckPlist(string hash)
    {
        if (hash != Pin("StarDuoPlistSHA256"))
            throw new InvalidDataException("IPA Info.plist differs from the verified four-orientation device template.");
    }
}
