// Keep recovery independent of the embedded .NET runtime, which may itself be missing.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

internal static class KitRepair
{
    private const string Manifest = "tools/kit-files.sha256";
    private const string Incomplete = "工具包清单缺失或无效，请将统一版 ZIP 完整解压到新目录。";
    private const string WrongZip = "压缩包与本工具包不匹配，请选择原来下载的同版 Windows ZIP。";

    private sealed class Entry
    {
        internal string Name;
        internal string Hash;
        internal long Length;
    }

    // Only shipped runtime components may be restored. The user's game, output,
    // cached Mods and settings never occur in the recovery set.
    private static List<Entry> FilesFor(string kit, bool desktop, bool customContent)
    {
        string index = Path.Combine(kit, Manifest);
        if (!File.Exists(index) || new FileInfo(index).Length > 1048576)
            throw new InvalidDataException(Incomplete);
        var result = new List<Entry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadAllLines(index, Encoding.UTF8))
        {
            string[] parts = line.Split(new char[] { ' ' }, 3);
            long size;
            if (parts.Length != 3 || parts[0].Length != 64 || !long.TryParse(parts[1], out size)
                    || size < 0 || size > 512L * 1024 * 1024) throw new InvalidDataException(Incomplete);
            string name = parts[2];
            if (!names.Add(name) || !(name == "VERSION" || name == "ios-host.zip"
                || name.StartsWith("tools/", StringComparison.Ordinal) || name.StartsWith("local/", StringComparison.Ordinal)
                || name.StartsWith("desktop/", StringComparison.Ordinal)) || name == Manifest
                || name.IndexOfAny(new char[] { ':', '\\', '\0' }) >= 0)
                throw new InvalidDataException(Incomplete);
            foreach (string part in name.Split('/'))
                if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" "))
                    throw new InvalidDataException(Incomplete);
            bool desktopOnly = name.StartsWith("desktop/", StringComparison.Ordinal)
                && !name.StartsWith("desktop/python/", StringComparison.Ordinal);
            bool textureReader = customContent && (name == "local/node.exe" || name == "local/custom_content.mjs"
                || name.StartsWith("local/xnb/", StringComparison.Ordinal));
            if (desktop ? name == "ios-host.zip" || name.StartsWith("local/", StringComparison.Ordinal) && !textureReader : desktopOnly)
                continue;
            result.Add(new Entry { Name = name, Length = size, Hash = parts[0] });
        }
        foreach (string required in new [] { "VERSION", "tools/StarDuo.Builder.exe", "tools/StarDuo.Builder.Win10.exe",
            "tools/StarDuo.Builder.dll", "tools/coreclr.dll", "desktop/python/python.exe", "desktop/pack.py",
            "desktop/layout.json", "local/node.exe", "ios-host.zip" })
            if (!names.Contains(required)) throw new InvalidDataException(Incomplete);
        return result;
    }

    internal static string Local(string kit, string name)
    {
        string path = kit;
        foreach (string part in name.Split('/'))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("请使用未包含链接的完整工具包。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    private static bool Valid(string path, Entry entry)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != entry.Length) return false;
        using (var sha = SHA256.Create())
        using (var input = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "")
                .Equals(entry.Hash, StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] Damaged(string kit, bool desktop, bool customContent = false)
    {
        var bad = new List<string>();
        foreach (Entry entry in FilesFor(kit, desktop, customContent))
            if (!Valid(Local(kit, entry.Name), entry)) bad.Add(entry.Name);
        return bad.ToArray();
    }

    internal static void Restore(string kit, string sourceZip, bool desktop, bool customContent = false)
    {
        var entries = FilesFor(kit, desktop, customContent);
        string stage = Path.Combine(kit, ".repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var repairs = new List<Entry>();
            using (var input = File.OpenRead(sourceZip))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                // Reject different builds even when they use the same version string.
                var index = zip.GetEntry(Manifest);
                var manifestBytes = File.ReadAllBytes(Path.Combine(kit, Manifest));
                if (index == null || index.Length != manifestBytes.Length) throw new InvalidDataException(WrongZip);
                using (var contents = index.Open())
                    foreach (byte b in manifestBytes)
                        if (contents.ReadByte() != b) throw new InvalidDataException(WrongZip);

                var buffer = new byte[65536];
                foreach (Entry item in entries)
                {
                    if (Valid(Local(kit, item.Name), item)) continue;
                    var member = zip.GetEntry(item.Name);
                    if (member == null || member.Length != item.Length) throw new InvalidDataException(WrongZip);
                    string temp = Local(stage, item.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(temp));
                    using (var src = member.Open())
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    {
                        int n;
                        while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + n > item.Length) throw new InvalidDataException(WrongZip);
                            output.Write(buffer, 0, n);
                        }
                    }
                    if (!Valid(temp, item)) throw new InvalidDataException(WrongZip);
                    repairs.Add(item);
                }
            }
            foreach (Entry item in repairs)
            {
                string path = Local(kit, item.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = Local(stage, item.Name);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
        }
        finally { Directory.Delete(stage, true); }
    }
}
