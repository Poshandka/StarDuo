using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using StarDuo.ModLibrary;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var previous = Path.GetFullPath(Path.Combine(root, "../../../StarDuoData"));
        var profile = Environment.GetEnvironmentVariable("STARDUO_DESKTOP_PROFILE")
            ?? (OperatingSystem.IsMacOS() && Directory.Exists(previous) ? previous : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarDuo", "Desktop"));
        profile = Path.GetFullPath(profile);
        var data = Directory.CreateDirectory(Path.Combine(profile, "Data")).FullName;
        Environment.SetEnvironmentVariable("STARDUO_MAC_PROFILE", profile);
        if (OperatingSystem.IsMacOS()) Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", data);
        try
        {
            using var gameLock = new FileStream(Path.Combine(profile, ".running"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            Directory.SetCurrentDirectory(root);
            var resources = OperatingSystem.IsMacOS() ? Path.GetFullPath(Path.Combine(root, "../Resources")) : root;
            var config = OperatingSystem.IsMacOS() ? data : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (Path.IsPathFullyQualified(config))
                BundledSaves.Install(resources, Path.Combine(config, "StardewValley", "Saves"), profile);
            var mods = Path.Combine(profile, "Mods");
            var library = new ModLibrary(Path.Combine(profile, "ModLibrary"), mods);
            library.InstallBundledFrameworks(root);
            library.ApplyBeforeGameStart();
            var source = Path.Combine(root, "StarDuoCompanion");
            string target = Path.Combine(mods, "StarDuoCompanion");
            Directory.CreateDirectory(target);
            foreach (var original in Directory.EnumerateFiles(source))
            {
                var installed = Path.Combine(target, Path.GetFileName(original));
                Install(original, installed);
            }
            Environment.SetEnvironmentVariable("STARDUO_DESKTOP_RUNTIME", root);
            if (OperatingSystem.IsMacOS())
            {
                root = PrepareMacRuntime(root, profile);
                Directory.SetCurrentDirectory(root);
            }
            Environment.SetEnvironmentVariable("SMAPI_MODS_PATH", mods);
            Environment.SetEnvironmentVariable("SMAPI_NO_TERMINAL", "1");
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                foreach (var folder in new[] { root, Path.Combine(root, "smapi-internal") })
                {
                    var path = Path.Combine(folder, name.Name + ".dll");
                    if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
                }
                return null;
            };
            if (OperatingSystem.IsMacOS())
            {
                var framework = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, "MonoGame.Framework.dll"));
                framework.GetType("Microsoft.Xna.Framework.TitleContainer", true)!
                    .GetProperty("Location", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
                    .SetValue(null, Path.GetFullPath(Path.Combine(root, "../Resources")));
            }
            var smapi = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, "StardewModdingAPI.dll"));
            smapi.EntryPoint!.Invoke(null, new object[] { new[] {"--no-terminal", "--mods-path", mods}.Concat(args).ToArray() });
            return 0;
        }
        catch (Exception error)
        {
            string log = Path.Combine(data, "desktop-startup.log");
            File.WriteAllText(log, error.ToString());
            Console.Error.WriteLine("Stardew could not start. " + log);
            return 1;
        }
    }

    // SMAPI writes downloaded compatibility data next to its own assembly. Give it a
    // writable runtime directory while the signed app continues to own the game assets.
    private static string PrepareMacRuntime(string bundle, string profile)
    {
        var contents = Directory.CreateDirectory(Path.Combine(profile, "DesktopRuntime", "Contents")).FullName;
        var runtime = Directory.CreateDirectory(Path.Combine(contents, "MacOS")).FullName;
        var resources = Path.GetFullPath(Path.Combine(bundle, "../Resources"));
        Link(Path.Combine(contents, "Resources"), resources, directory: true);
        foreach (var source in Directory.EnumerateFiles(bundle))
        {
            var dest = Path.Combine(runtime, Path.GetFileName(source));
            if (Path.GetFileName(source) == "StardewModdingAPI.dll") Install(source, dest);
            else Link(dest, source, directory: false);
        }
        var internalDir = Path.Combine(bundle, "smapi-internal");
        foreach (var source in Directory.EnumerateFiles(internalDir, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(runtime, "smapi-internal", Path.GetRelativePath(internalDir, source));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Install(source, dest);
        }
        return runtime;
    }

    private static void Link(string target, string source, bool directory)
    {
        FileSystemInfo entry = directory ? new DirectoryInfo(target) : new FileInfo(target);
        if (entry.LinkTarget == source) return;
        if (entry.LinkTarget != null) entry.Delete();
        if (directory) Directory.CreateSymbolicLink(target, source);
        else File.CreateSymbolicLink(target, source);
    }

    private static void Install(string source, string target)
    {
        if (File.Exists(target) && SameBytes(source, target)) return;
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.Copy(source, temp); File.Move(temp, target, true); }
        finally { File.Delete(temp); }
    }

    private static bool SameBytes(string a, string b)
    {
        using var left = File.OpenRead(a);
        using var right = File.OpenRead(b);
        if (left.Length != right.Length) return false;
        using var sha = SHA256.Create();
        return sha.ComputeHash(left).SequenceEqual(sha.ComputeHash(right));
    }
}
