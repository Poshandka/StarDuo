using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class LocalGameAssets
{
    private static string Python(string kit)
    {
        if (!OperatingSystem.IsMacOS()) return Path.Combine(kit, "desktop", "python", "python.exe");
        string? python = Environment.GetEnvironmentVariable("STARDUO_OFFLINE_PYTHON");
        if (string.IsNullOrEmpty(python) || !Path.IsPathFullyQualified(python) || !File.Exists(python))
            throw new InvalidDataException("Missing offline Python runtime.");
        return python;
    }

    public static void Prepare(string kit, string inputs, string content, string app, string work, bool customTextures)
    {
        Console.WriteLine("Building the offline encyclopedia, app icons and save support from your Steam installation...");
        string local = Path.Combine(kit, "local");
        bool mac = OperatingSystem.IsMacOS();
        string node = Path.Combine(local, mac ? "node" : "node.exe");
        string xnb = Path.Combine(local, "xnb");
        Run(node, Path.Combine(local, "build_stardew_wiki.mjs"), content, xnb, Path.Combine(app, "dm", "stardew-wiki.json"));
        Run(Python(kit), ["-I", "-B", Path.Combine(local, "game_icons.py"), node, xnb, content, app,
            .. customTextures ? new[] { "--custom-content" } : Array.Empty<string>()]);
        File.Copy(Path.Combine(app, "TextCopy.dll"), Path.Combine(inputs, "TextCopy.dll"));
        // End the reflection process before removing its private game assemblies on Windows.
        // The child must use the same compatible apphost even when the parent was started with dotnet.
        string tools = Path.Combine(kit, "tools");
        string win10 = Path.Combine(tools, "StarDuo.Builder.Win10.exe");
        string builder = mac ? Path.Combine(tools, "StarDuo.Builder") :
            OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            && File.Exists(win10) ? win10 : Path.Combine(tools, "StarDuo.Builder.exe");
        Run(builder, "--local-save-serializers", inputs,
            Path.Combine(work, "save-code"), Path.Combine(app, "GameRuntime", "StarDuo.GameXmlSerializers.dll"));
    }

    internal static void GenerateSaveSerializers(string inputs, string work, string destination)
    {
        GameXmlSource.Generate(inputs, work);
        string source = Path.Combine(work, "GameXmlSerializers.cs");
        string kit = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        Run(Python(kit), "-I", "-B", Path.Combine(kit, "local", "xml_reader_names.py"), source);

        // Compile against this runtime and the inspected Steam types; a separately installed SDK isn't required.
        string platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("Cannot locate the bundled .NET platform assemblies.");
        var references = platform.Split(Path.PathSeparator).Concat(Directory.GetFiles(Path.Combine(work, "Inputs"), "*.dll"))
            .GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Select(group => MetadataReference.CreateFromFile(group.Last()));
        var compilation = CSharpCompilation.Create("StarDuo.GameXmlSerializers",
            [CSharpSyntaxTree.ParseText(File.ReadAllText(source))], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default, deterministic: true));
        using var output = File.Create(destination);
        var result = compilation.Emit(output);
        if (!result.Success)
            throw new InvalidDataException("Save serializer compilation failed. " + string.Join(Environment.NewLine,
                result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
    }

    private static void Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Could not launch " + Path.GetFileName(program));
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidDataException(Path.GetFileName(program) + " failed with exit code " + process.ExitCode);
    }
}
