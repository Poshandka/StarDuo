using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppleZip = ICSharpCode.SharpZipLib.Zip;

// Steam inputs and the resulting IPA stay on this computer.
return Run(args);

static int Run(string[] arguments)
{
    string? work = null;
    try
    {
        if (arguments is ["--local-save-serializers", var inputs, var generatorWork, var serializerFile])
        {
            LocalGameAssets.GenerateSaveSerializers(inputs, generatorWork, serializerFile);
            return 0;
        }
        string kit = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        if (arguments is ["--check-custom-content", var staged])
        {
            CheckCustomContent(kit, Path.GetFullPath(staged));
            return 0;
        }
        if (arguments is ["--check-kit"])
        {
            BuildIdentity.CheckKit(kit);
            return 0;
        }
        if (arguments is ["--check-frameworks" or "--prepare-frameworks", var keys])
            return LocalFrameworks.Inspect(kit, keys, arguments[0] == "--prepare-frameworks");
        if (arguments is ["--local-frameworks", _] or ["--local-frameworks", _, "--with-frameworks"]
            or ["--local-frameworks", _, "--frameworks", _])
        {
            LocalFrameworks.CopyToApp(kit, Path.GetFullPath(arguments[1]), arguments.Length == 3,
                arguments.Length == 4 ? LocalFrameworks.ParseSelection(arguments[3]) : null);
            return 0;
        }
        string usage = "Usage: " + (OperatingSystem.IsMacOS() ? "StarDuo.Builder" : "starduo.cmd") + " \"<Steam Stardew Valley folder>\" [--output \"<new .ipa file>\"] [--custom-content] [--with-frameworks | --frameworks <none or subset of cp,spacecore,gmcm>]";
        if (arguments is ["--help"] or ["-h"]) { Console.WriteLine(usage); return 0; }
        if (arguments.Length == 0) throw new ArgumentException(usage);
        bool fromKit = !arguments[0].StartsWith("-", StringComparison.Ordinal);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (fromKit) options.Add("--game", arguments[0]);
        bool withFrameworks = false, customContent = false;
        string[]? frameworks = null;
        for (int i = fromKit ? 1 : 0; i < arguments.Length; i++)
        {
            string option = arguments[i];
            if (option == "--custom-content" && !customContent)
            {
                customContent = true;
                continue;
            }
            if (fromKit && option is "--with-frameworks" or "--frameworks")
            {
                if (withFrameworks || frameworks != null) throw new ArgumentException(usage);
                if (option == "--with-frameworks") withFrameworks = true;
                else if (++i < arguments.Length) frameworks = LocalFrameworks.ParseSelection(arguments[i]);
                else throw new ArgumentException(usage);
                continue;
            }
            if (i + 1 >= arguments.Length || option is not ("--game" or "--template" or "--output" or "--mods")
                || (fromKit && option != "--output") || !options.TryAdd(option, arguments[++i]))
                throw new ArgumentException(usage);
        }
        string Required(string key) => Path.GetFullPath(options.GetValueOrDefault(key) ?? throw new ArgumentException("Missing " + key));
        string requested = Required("--game");
        string template = fromKit ? Path.Combine(kit, "ios-host.zip") : Required("--template");
        bool defaultOutput = fromKit && !options.ContainsKey("--output");
        var assembly = Assembly.GetExecutingAssembly();
        var version = BuildIdentity.Version;
        var identity = fromKit ? BuildIdentity.CheckKit(kit) : null;
        string output = defaultOutput ? Path.Combine(kit, "output", $"Stardew-{version}.ipa") : Required("--output");
        if ((!defaultOutput && File.Exists(output)) || !output.EndsWith(".ipa", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a new .ipa output path.");
        bool macKit = fromKit && OperatingSystem.IsMacOS();
        var (game, content) = FindGame(requested, macKit);
        if ((File.GetAttributes(content) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked Steam Content directories are not supported.");
        if (macKit && Inside(output, Path.GetFullPath(Path.Combine(game, ".."))))
            throw new IOException("Choose a destination outside the Steam game directory.");
        if (Inside(output, game) || Inside(output, content)) throw new IOException("Write the output outside the Steam game directory.");
        using var templateFile = File.OpenRead(template);
        string templateHash = Convert.ToHexStringLower(SHA256.HashData(templateFile));
        var pinned = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == "StarDuoHostSHA256")?.Value;
        if ((fromKit || pinned != null) && templateHash != pinned)
            throw new InvalidDataException("The iOS template does not match this builder. Extract the complete kit again.");
        templateFile.Position = 0;
        using var source = new ZipArchive(templateFile, ZipArchiveMode.Read);
        var metadata = source.GetEntry("starduo-template.json") ?? throw new InvalidDataException("Missing portable host manifest.");
        if (metadata.Length > 8 * 1024 * 1024) throw new InvalidDataException("Host manifest is too large.");
        using var manifestStream = metadata.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var root = manifest.RootElement;
        var host = BuildIdentity.Read(root.GetProperty("buildIdentity"));
        if (fromKit && host != identity)
            throw new InvalidDataException("The template and kit have different build identities.");
        string? format = root.GetProperty("format").GetString();
        bool buildLocalAssets = format == "starduo-portable-host-v2";
        if (!buildLocalAssets
            || root.GetProperty("gameAotIncluded").GetBoolean() || root.GetProperty("originalGameAssembliesIncluded").GetBoolean()
            || root.GetProperty("gameContentIncluded").GetBoolean()) throw new InvalidDataException("Invalid portable iOS template.");
        string prefix = root.GetProperty("appPrefix").GetString()!;
        SafeEntry(prefix + "Info.plist");
        string original = Path.Combine(game, "Stardew Valley.dll"), originalHash = Hash(original);
        using var catalogFile = assembly.GetManifestResourceStream(macKit ? "MacSteam.json" : "WindowsSteam.json")!;
        using var catalog = JsonDocument.Parse(catalogFile);
        var knownAssemblies = catalog.RootElement.GetProperty("assemblies");
        bool recognized = knownAssemblies.GetProperty("Stardew Valley.dll").GetString() == originalHash;
        if ((fromKit || customContent) && !recognized)
            throw new InvalidDataException($"Use the unmodified {(macKit ? "Mac" : "Windows")} Steam release 1.6.15.24356. Verify the game files in Steam.");
        if (!root.GetProperty("supportedOriginalSHA256").EnumerateArray().Any(x => x.GetString() == originalHash))
            throw new InvalidDataException("This game build has not been validated for this host. No output was created.");
        work = Path.Combine(Path.GetTempPath(), "StarDuo-Local-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string input = Path.Combine(work, "Inputs"), unpacked = Path.Combine(work, "Host");
        Directory.CreateDirectory(input); Directory.CreateDirectory(unpacked);
        var expected = root.GetProperty("files").EnumerateArray().ToDictionary(x => x.GetProperty("path").GetString()!, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in source.Entries)
        {
            string name = entry.FullName;
            if (name == metadata.FullName) continue;
            SafeEntry(name);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(name) || !expected.TryGetValue(name, out var record)
                || entry.Length != record.GetProperty("bytes").GetInt64() || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("Invalid portable host entry: " + name);
            total = checked(total + entry.Length);
            if (total > 1024L * 1024 * 1024) throw new InvalidDataException("The portable host is too large.");
            string destination = Path.Combine(unpacked, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (var stream = entry.Open()) using (var target = File.Create(destination)) stream.CopyTo(target);
            if (Hash(destination) != record.GetProperty("sha256").GetString()) throw new InvalidDataException("Host checksum failed: " + name);
        }
        if (seen.Count != expected.Count) throw new InvalidDataException("The portable host is incomplete.");
        string app = Path.Combine(unpacked, prefix.Replace('/', Path.DirectorySeparatorChar));
        string stamp = Path.Combine(app, BuildIdentity.Name);
        BuildIdentity.CheckPlist(Hash(Path.Combine(app, "Info.plist")));
        if (BuildIdentity.ReadFile(stamp) != host)
            throw new InvalidDataException("The app and template have different build identities.");
        string method = macKit ? "mac-offline" : "windows-offline";
        var delivered = host with { method = method, templateSHA256 = templateHash };
        File.WriteAllText(stamp, JsonSerializer.Serialize(delivered));
        Console.WriteLine($"Verified the iOS template {version} ({host.build}) {host.sourceId[..12]}. Preparing the local Steam game...");
        string[] dependencies = ["BmFont.dll", "GalaxyCSharp.dll", "Lidgren.Network.dll", "StardewValley.GameData.dll", "Steamworks.NET.dll",
            "System.Data.HashFunction.Core.dll", "System.Data.HashFunction.Interfaces.dll", "System.Data.HashFunction.xxHash.dll", "xTile.dll"];
        var inputHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in dependencies.Append("Stardew Valley.dll").Append("MonoGame.Framework.dll"))
        {
            string path = Path.Combine(game, name), copy = Path.Combine(input, name);
            if ((macKit || customContent) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked Steam assemblies are not supported: " + name);
            File.Copy(path, copy);
            string checksum = Hash(copy);
            if (recognized && checksum != knownAssemblies.GetProperty(name).GetString())
                throw new InvalidDataException("Steam file differs from the supported version: " + name);
            inputHashes.Add(path, checksum);
        }
        string runtime = Path.Combine(app, "GameRuntime"); Directory.CreateDirectory(runtime);
        string prepared = Path.Combine(work, "Stardew Valley.dll");
        bool prepareXml = buildLocalAssets || File.Exists(Path.Combine(runtime, "StarDuo.GameXmlSerializers.dll"));
        string instrumented = prepareXml ? Path.Combine(input, "instrumented.dll") : prepared;
        Tool(["source-symbols", Path.Combine(input, "Stardew Valley.dll"), Path.Combine(runtime, "SourceSymbols", "Stardew Valley.pe")],
            Path.Combine(work, "source-symbols.log"));
        Tool(["instrument", Path.Combine(input, "Stardew Valley.dll"), instrumented], Path.Combine(work, "preparation.log"));
        if (prepareXml)
            Tool(["prepared-xml", instrumented, prepared], Path.Combine(work, "xml-preparation.log"));
        string auditPath = Path.Combine(work, "api-audit.log");
        Tool(["audit", prepared, Path.Combine(app, "MonoGame.Framework.dll")], auditPath);
        using var apiAudit = JsonDocument.Parse(File.ReadAllText(auditPath));
        string preparedHash = Hash(prepared);
        foreach (string name in dependencies)
        {
            string installed = Path.Combine(app, name);
            if (name == "StardewValley.GameData.dll" && root.TryGetProperty("preparePlantableRule", out var garden) && garden.GetBoolean())
                Tool(["data-hooks", Path.Combine(input, name), installed], Path.Combine(work, "plantable-rule.log"));
            else if (name == "xTile.dll" && root.TryGetProperty("prepareTileDraw", out var tileDraw) && tileDraw.GetBoolean())
                Tool([recognized ? "portable-tile-hooks" : "render-hooks", Path.Combine(input, name), installed], Path.Combine(work, "tile-rendering.log"));
            else
                File.Copy(Path.Combine(input, name), installed);
            File.Copy(installed, Path.Combine(runtime, name));
        }
        File.Copy(prepared, Path.Combine(app, "Stardew Valley.dll"));
        File.Copy(prepared, Path.Combine(runtime, "Stardew Valley.dll"));
        File.WriteAllText(Path.Combine(app, "CompiledCore.json"), JsonSerializer.Serialize(new { preparedSHA256 = preparedHash }));
        var resources = new List<object>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        Console.WriteLine("Copying and checking the game resources...");
        foreach (string file in LocalFiles(content).Order(StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(content, file).Replace('\\', '/');
            SafeEntry(relative);
            string target = Path.Combine(runtime, "Content", relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
            string checksum = Hash(file);
            if (Hash(target) != checksum) throw new IOException("A resource changed while it was copied.");
            resources.Add(new { path = "Content/" + relative, bytes = new FileInfo(file).Length, sha256 = checksum });
            hashes.Add(relative, checksum);
        }
        int customTextures = 0;
        if (recognized)
        {
            using var treeHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var pair in hashes.OrderBy(x => x.Key, StringComparer.Ordinal))
                treeHash.AppendData(Encoding.UTF8.GetBytes("Content/" + pair.Key + "\0" + pair.Value + "\n"));
            if (hashes.Count != catalog.RootElement.GetProperty("contentFiles").GetInt32()
                || Convert.ToHexStringLower(treeHash.GetHashAndReset()) != catalog.RootElement.GetProperty("contentSHA256").GetString())
            {
                if (!customContent)
                    throw new InvalidDataException("Steam Content 与原版不符。已替换美化贴图可勾选「自定义素材兼容模式」。其他情况请先备份再检查游戏完整性。");
                customTextures = CheckCustomContent(kit, runtime);
            }
        }
        if (macKit)
            LocalFrameworks.CopyOffline(app, withFrameworks, frameworks);
        else if (fromKit && buildLocalAssets)
            LocalFrameworks.CopyToApp(kit, app, withFrameworks, frameworks);
        if (buildLocalAssets)
            LocalGameAssets.Prepare(kit, input, Path.Combine(runtime, "Content"), app, work, customTextures > 0);
        if (options.TryGetValue("--mods", out string? mods))
        {
            string folder = Path.GetFullPath(mods);
            using var archive = ZipFile.Open(Path.Combine(app, "ModSeed.zip"), ZipArchiveMode.Create);
            foreach (string file in LocalFiles(folder).Order(StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (relative.Split('/').Any(p => p.StartsWith('.'))) continue;
                SafeEntry(relative);
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Mod links are not accepted.");
                archive.CreateEntryFromFile(file, relative, CompressionLevel.Optimal);
            }
        }
        StarDuo.ModManagement.BundledRuntimeInstaller.WriteIndex(Path.Combine(app, "GameRuntimeManifest.json"),
            StarDuo.ModManagement.BundledRuntimeInstaller.CreateIndex(runtime));
        File.WriteAllText(Path.Combine(app, "StarDuoFullPackage.json"), JsonSerializer.Serialize(new {
            format = "starduo-full-ipa", gameVersion = catalog.RootElement.GetProperty("gameVersion").GetString(),
            originalGameSHA256 = originalHash, preparedGameSHA256 = preparedHash,
            resourcesSeparate = false, localPackaging = true, runtimeStrategy = "portable-interpreter", contentFiles = resources
        }));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temporary = output + "." + Guid.NewGuid().ToString("N") + ".writing";
        try
        {
            var packaged = new Dictionary<string, (string Hash, int Attributes)>(StringComparer.Ordinal);
            Console.WriteLine("Writing the iPhone and iPad archive...");
            using (var outputFile = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new AppleZip.ZipOutputStream(outputFile))
            {
                archive.SetLevel(4);
                foreach (string file in Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    string name = prefix + Path.GetRelativePath(app, file).Replace('\\', '/');
                    int attributes = expected.TryGetValue(name, out var item) ? item.GetProperty("externalAttributes").GetInt32() : (0x81a4 << 16);
                    // Unzip reads the executable bits only when the entry identifies its attributes as Unix.
                    var entry = new AppleZip.ZipEntry(name) {
                        HostSystem = (int)AppleZip.HostSystemID.Unix, ExternalFileAttributes = attributes,
                        IsUnicodeText = true, DateTime = new DateTime(1980, 1, 1), Size = new FileInfo(file).Length
                    };
                    archive.PutNextEntry(entry);
                    using var inputFile = File.OpenRead(file);
                    inputFile.CopyTo(archive);
                    archive.CloseEntry();
                    packaged.Add(name, (Hash(file), attributes));
                }
            }
            using (var headers = new AppleZip.ZipFile(temporary))
                foreach (AppleZip.ZipEntry entry in headers)
                    if (entry.HostSystem != (int)AppleZip.HostSystemID.Unix || entry.ExternalFileAttributes != packaged[entry.Name].Attributes)
                        throw new InvalidDataException("iOS file permissions were lost: " + entry.Name);
            using (var archive = ZipFile.OpenRead(temporary))
            {
                if (archive.Entries.Count != packaged.Count ||
                    archive.Entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != packaged.Count)
                    throw new InvalidDataException("The IPA file list is incomplete or duplicated.");
                using (var record = archive.GetEntry(prefix + BuildIdentity.Name)!.Open())
                    if (JsonSerializer.Deserialize<BuildIdentity>(record) != delivered)
                        throw new InvalidDataException("The IPA build identity changed during packaging.");
                foreach (var entry in archive.Entries)
                {
                    using var stream = entry.Open();
                    string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
                    if (entry.FullName == prefix + "Info.plist") BuildIdentity.CheckPlist(actual);
                    if (actual != packaged[entry.FullName].Hash)
                        throw new InvalidDataException("IPA verification failed: " + entry.FullName);
                }
            }
            if (inputHashes.Any(pair => Hash(pair.Key) != pair.Value) || hashes.Any(pair => Hash(Path.Combine(content, pair.Key)) != pair.Value))
                throw new IOException("Steam files changed during packaging. Run the command again after Steam finishes updating.");
            string ipaHash = Hash(temporary);
            output = Publish(temporary, output, defaultOutput);
            var receipt = new { status = "passed", buildIdentity = delivered, output = Path.GetFileName(output), bytes = new FileInfo(output).Length, sha256 = ipaHash,
                hostSHA256 = templateHash, originalSHA256 = originalHash, preparedSHA256 = preparedHash,
                contentFiles = resources.Count, customTextures, archiveFiles = packaged.Count, runtimeStrategy = "portable-interpreter",
                macToolsInvoked = OperatingSystem.IsMacOS() && buildLocalAssets, gameFilesUploaded = false, gameInputsUnchanged = true,
                frameworkReferencesChecked = apiAudit.RootElement.GetProperty("Checked").GetInt32(),
                frameworkReferencesMissing = apiAudit.RootElement.GetProperty("Missing").GetArrayLength(),
                preparedXmlSerializers = prepareXml,
                operatingSystem = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                processArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString() };
            if (!fromKit) File.WriteAllText(output + ".verification.json", JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(JsonSerializer.Serialize(receipt));
            Console.WriteLine("IPA: " + output);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return 0;
    }
    catch (SteamContentError error)
    {
        Console.Error.WriteLine("Steam Content: " + error.Message + "\n" + error.Details);
        return 1;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine("StarDuo local packaging failed: " + (error.InnerException?.Message ?? error.Message));
        return 1;
    }
    finally
    {
        if (work != null && Directory.Exists(work))
        {
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { Console.Error.WriteLine("Temporary files could not be removed: " + work); }
            catch (UnauthorizedAccessException) { Console.Error.WriteLine("Temporary files could not be removed: " + work); }
        }
    }
}

// Inspect the private copy that will actually be archived. Both desktop ZIPs
// invoke this same check, with the same embedded index as the IPA builder.
static int CheckCustomContent(string kit, string staged)
{
    int count = SteamContent.Check(staged, true, _ => { }, kit);
    Console.WriteLine("Custom textures: " + count);
    return count;
}

static string Publish(string temporary, string output, bool numberExisting)
{
    string candidate = output;
    for (int index = 2; ; index++)
    {
        try { File.Move(temporary, candidate); return candidate; }
        catch (IOException) when (numberExisting && File.Exists(candidate))
        {
            candidate = Path.Combine(Path.GetDirectoryName(output)!, $"{Path.GetFileNameWithoutExtension(output)} ({index}).ipa");
        }
    }
}

static void Tool(string[] arguments, string log)
{
    var old = Console.Out;
    using var writer = File.CreateText(log);
    try
    {
        Console.SetOut(writer);
        var assembly = Assembly.Load("AssemblyPreparation");
        int result = (int)assembly.EntryPoint!.Invoke(null, [arguments])!;
        if (result != 0) throw new InvalidDataException("The local game preparation/API audit failed. See " + log);
    }
    finally { Console.SetOut(old); }
}
static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
static IEnumerable<string> LocalFiles(string root)
{
    foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
    {
        if (entry.Name.StartsWith('.')) continue;
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Links inside local input directories are not accepted: " + entry.Name);
        if (entry is DirectoryInfo directory)
        { foreach (string file in LocalFiles(directory.FullName)) yield return file; }
        else yield return entry.FullName;
    }
}
static bool Inside(string file, string root) => file.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
    OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
static void SafeEntry(string name)
{
    if (name.StartsWith('/') || name.Contains('\\') || name.Contains(':') || name.Split('/').Any(p => p is "" or "." or ".."))
        throw new InvalidDataException("Invalid relative path: " + name);
}
static (string Game, string Content) FindGame(string root, bool macKit)
{
    if (macKit)
    {
        string MacOS(string dir) => Path.Combine(dir, "Contents", "MacOS");
        string[] direct = [Path.Combine(root, "MacOS"), MacOS(root), Path.TrimEndingDirectorySeparator(root)];
        foreach (string candidate in direct.Concat(Directory.EnumerateDirectories(root, "*.app").Order(StringComparer.Ordinal).Select(MacOS)))
        {
            string contents = Path.GetFullPath(Path.Combine(candidate, ".."));
            string resources = Path.Combine(contents, "Resources");
            string content = Path.Combine(resources, "Content");
            if (!File.Exists(Path.Combine(candidate, "Stardew Valley.dll")) ||
                !File.Exists(Path.Combine(content, "Maps", "Farm.xnb"))) continue;
            if (new[] { contents, candidate, resources, content }.Any(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException("Linked Steam directories are not supported.");
            return (candidate, content);
        }
        throw new DirectoryNotFoundException("Select the Mac Steam game folder, app or Contents directory.");
    }
    foreach (string candidate in new[] { root, Path.Combine(root, "MacOS"), Path.Combine(root, "Contents", "MacOS") })
    {
        if (!File.Exists(Path.Combine(candidate, "Stardew Valley.dll"))) continue;
        foreach (string content in new[] { Path.Combine(candidate, "Content"), Path.GetFullPath(Path.Combine(candidate, "..", "Resources", "Content")) })
            if (File.Exists(Path.Combine(content, "Maps", "Farm.xnb"))) return (candidate, content);
    }
    throw new DirectoryNotFoundException("No supported Stardew Valley.dll and Content directory were found.");
}
