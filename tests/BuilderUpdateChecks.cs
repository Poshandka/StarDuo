using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class CheckBuilderUpdates
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static BuilderUpdate.Candidate Read(string json, string version)
    {
        using (var data = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return BuilderUpdate.Parse(data, version);
    }

    public static void Main(string[] args)
    {
        var json = File.ReadAllText(args[0]);
        var next = Read(json, "1.0");
        Check(next.Version == args[2] && next.Url.EndsWith("/" + Path.GetFileName(args[1])), "platform");
        Check(Read(json, args[2]) == null && Read(json, "999.0") == null, "no downgrade");
        Check(Read(json, args[2] + ".0") == null, "same version");
        foreach (string text in new [] {json.Replace("sha256:", "bad:"), json.Replace("Windows-x64", "Wrong"),
            json.Replace("https://github.com/", "https://invalid.example/"), json.Replace("uploaded", "partial")})
        {
            try { Read(text, "1.0"); throw new Exception("untrusted candidate"); }
            catch (InvalidDataException) { }
        }

        string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string kit = Path.Combine(temp, "StarDuo 测试"), incoming = Path.Combine(temp, "new"), backup = Path.Combine(temp, "old");
        Directory.CreateDirectory(kit);
        try
        {
            string prior = Path.Combine(kit, "VERSION"), custom = Path.Combine(kit, "AppIcon.png");
            File.WriteAllText(prior, "1.0");
            File.WriteAllText(custom, "untouched");
            Directory.CreateDirectory(Path.Combine(kit, "framework-cache"));
            File.WriteAllText(Path.Combine(kit,"framework-cache","keep"), "user");
            try { BuilderUpdate.Extract(prior, incoming, next); throw new Exception("short read"); }
            catch (InvalidDataException) { }
            var files = BuilderUpdate.Extract(args[1], incoming, next);
            try
            {
                BuilderUpdate.Apply(kit, incoming, backup, files, () => { throw new IOException("mock"); });
                throw new Exception("launch failure");
            }
            catch (IOException e) { Check(e.Message == "mock", e.Message); }
            Check(File.ReadAllText(prior) == "1.0" && !File.Exists(Path.Combine(kit, BuilderUpdate.Executable)), "rollback");
            File.WriteAllText(Path.Combine(incoming, "VERSION"), next.Version);
            BuilderUpdate.Apply(kit, incoming, backup, files, () => {
                Check(File.Exists(Path.Combine(kit, BuilderUpdate.Executable)), "installed");
                Check(File.ReadAllText(prior) == next.Version, "upgraded");
            });
            Check(File.ReadAllText(custom) == "untouched" &&
                File.ReadAllText(Path.Combine(kit, "framework-cache", "keep")) == "user", "personal data intact");
            Console.WriteLine("Windows release selection, 4 refusals, digest, " + files.Count + " files, rollback and update OK");
        }
        finally { Directory.Delete(temp, true); }
    }
}
