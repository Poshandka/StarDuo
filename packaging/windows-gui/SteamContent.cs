// Shared by the Windows GUI and the offline builders for both platforms.
// Keep compatible with the Windows .NET Framework 4.x compiler.
#if NET
#nullable disable
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

internal sealed class SteamContentError : IOException
{
    internal readonly string Folder, Details;
    internal SteamContentError(string folder, string title, string details) : base(title)
    {
        Folder = folder;
        Details = details;
    }
}

internal sealed class SteamContent
{
    private sealed class Entry
    {
        internal string Name, Hash, File;
        internal long Size;
    }

    private readonly Dictionary<string, Entry> expected =
        new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> added = new List<string>();
    private readonly List<Entry> candidates = new List<Entry>();
    private readonly List<string> missing = new List<string>(), extra = new List<string>(),
        changed = new List<string>(), casing = new List<string>(), unreadable = new List<string>(),
        links = new List<string>(), unknown = new List<string>();
    private readonly string root;

    private SteamContent(string folder)
    {
        root = folder;
        using (var stream = typeof(SteamContent).Assembly.GetManifestResourceStream("StarDuo.SteamContent"))
        {
            const string bad = "素材检查清单缺失或无效，请重新解压完整的打包助手。";
            if (stream == null) throw new InvalidDataException(bad);
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] fields = line.Split(new[] { ' ' }, 3);
                    long size;
                    if (fields.Length != 3 || fields[0].Length != 64 || !long.TryParse(fields[1], out size)
                        || size < 0 || fields[2].Length == 0 || expected.ContainsKey(fields[2]))
                        throw new InvalidDataException(bad);
                    expected.Add(fields[2], new Entry { Name = fields[2], Size = size, Hash = fields[0] });
                }
                if (expected.Count == 0) throw new InvalidDataException(bad);
            }
        }
    }

    // No second full read on a normal build. If the cheap check detects
    // anything, check the remaining hashes too, so one report covers mixed cases.
    internal static int Check(string game, bool full, Action<string> status, string customKit = null)
    {
        status("正在核对 Steam 素材目录…");
        var scan = new SteamContent(Path.Combine(game, "Content"));
        scan.Walk(new DirectoryInfo(scan.root), "");
        foreach (Entry entry in scan.expected.Values)
        {
            // A failed enumeration is not proof that the descendants are missing.
            if (!scan.unknown.Exists(prefix => entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                scan.missing.Add(entry.Name);
        }
        // Only the full check of the staged copy approves additions and replacements.
        // Keep missing originals, ambiguous paths and non-XNB extras as structural errors.
        if (customKit != null)
        {
            scan.added.AddRange(scan.extra.FindAll(IsTextureCandidate));
            scan.extra.RemoveAll(IsTextureCandidate);
        }
        if (customKit != null && (!full || scan.Count > scan.changed.Count))
        {
            // Report structural errors first. Never send mismatched paths to Node.
            scan.changed.Clear();
            if (scan.Count > 0) scan.Report();
            return 0;
        }
        if (full || scan.Count > 0) scan.VerifyFiles(status);
        int accepted = 0;
        if (customKit != null && scan.changed.Count + scan.added.Count > 0)
            accepted = scan.CheckTextures(customKit, status);
        if (scan.Count > 0) scan.Report();
        return accepted;
    }

    private static bool IsTextureCandidate(string name)
    {
        // Only pass portable relative names to the line-based decoder protocol.
        if (!name.EndsWith(".xnb", StringComparison.Ordinal) || name.IndexOf('/') <= 0) return false;
        foreach (char c in name)
            if (char.IsControl(c) || "\\:*?\"<>|".IndexOf(c) >= 0) return false;
        return true;
    }

    private int Count
    {
        get { return missing.Count + extra.Count + changed.Count + casing.Count + unreadable.Count + links.Count; }
    }

    private void Walk(DirectoryInfo folder, string prefix)
    {
        FileSystemInfo[] children;
        try
        {
            if ((File.GetAttributes(folder.FullName) & FileAttributes.ReparsePoint) != 0)
            {
                unknown.Add(prefix);
                links.Add(prefix.Length == 0 ? "Content/" : prefix);
                return;
            }
            children = folder.GetFileSystemInfos();
        }
        catch (DirectoryNotFoundException) { MissingDirectory(prefix); return; }
        catch (FileNotFoundException) { MissingDirectory(prefix); return; }
        catch (IOException) { Blocked(prefix); return; }
        catch (UnauthorizedAccessException) { Blocked(prefix); return; }

        foreach (FileSystemInfo item in children)
        {
            if (item.Name.StartsWith(".", StringComparison.Ordinal)) continue;
            string name = prefix + item.Name;
            var sub = item as DirectoryInfo;
            if (sub != null) { Walk(sub, name + "/"); continue; }
            Entry entry;
            bool known = expected.TryGetValue(name, out entry);
            if (known) expected.Remove(name);
            try
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) { links.Add(name); continue; }
                // Once an original has been matched it is removed from expected.
                // Never treat a case or Unicode alias of it as an additional asset.
                if (!seen.Add(name.Normalize())) { casing.Add(name + "（路径重名）"); continue; }
                if (!known) { extra.Add(name); continue; }
                if (entry.Name != name) casing.Add(name + "  →  " + entry.Name);
                if (((FileInfo)item).Length != entry.Size) { changed.Add(name); continue; }
                entry.File = item.FullName;
                candidates.Add(entry);
            }
            catch (IOException) { unreadable.Add(name); }
            catch (UnauthorizedAccessException) { unreadable.Add(name); }
        }
    }

    private int CheckTextures(string kit, Action<string> status)
    {
        status("正在检查 " + (changed.Count + added.Count) + " 项自定义素材…");
        string local = Path.Combine(kit, "local");
        string node = Environment.OSVersion.Platform == PlatformID.Win32NT ? "node.exe" : "node";
        var start = new ProcessStartInfo(Path.Combine(local, node), "custom_content.mjs") {
            WorkingDirectory = local, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.EnvironmentVariables.Remove("NODE_OPTIONS");
        start.EnvironmentVariables.Remove("NODE_PATH");
        start.EnvironmentVariables["STARDUO_CONTENT_ROOT"] = root;
        using (var process = Process.Start(start))
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using (var input = process.StandardInput.BaseStream)
            {
                // Only names absent from the Steam index receive the addition marker.
                var requests = new List<string>(changed);
                foreach (string name in added) requests.Add("+" + name);
                byte[] names = Encoding.UTF8.GetBytes(String.Join("\n", requests));
                input.Write(names, 0, names.Length);
            }
            if (!process.WaitForExit(120000))
            {
                process.Kill();
                throw new IOException("自定义贴图检查超时，请检查替换的 XNB。");
            }
            if (process.ExitCode != 0)
                throw new IOException("自定义贴图读取器未完成检查，请核对助手组件。\n" + error.Result);
            var accepted = new HashSet<string>(output.Result.Split(new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            int count = changed.RemoveAll(accepted.Contains) + added.RemoveAll(accepted.Contains);
            extra.AddRange(added);
            return count;
        }
    }

    private void MissingDirectory(string prefix)
    {
        unknown.Add(prefix);
        missing.Add(prefix.Length == 0 ? "Content/" : prefix);
    }

    private void Blocked(string prefix)
    {
        unknown.Add(prefix);
        unreadable.Add(prefix.Length == 0 ? "Content/" : prefix);
    }

    private void VerifyFiles(Action<string> status)
    {
        using (var sha = SHA256.Create())
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                Entry entry = candidates[i];
                if (i % 128 == 0 || entry.Size >= 10000000)
                    status("正在比对素材内容  " + (i + 1) + " / " + candidates.Count);
                try
                {
                    using (var input = new FileStream(entry.File, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 65536, FileOptions.SequentialScan))
                    {
                        string hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                        if (!hash.Equals(entry.Hash, StringComparison.OrdinalIgnoreCase))
                            changed.Add(entry.File.Substring(root.Length + 1).Replace('\\', '/'));
                    }
                }
                catch (IOException) { sha.Initialize(); unreadable.Add(entry.Name); }
                catch (UnauthorizedAccessException) { sha.Initialize(); unreadable.Add(entry.Name); }
            }
        }
    }

    private static void Group(StringBuilder text, string title, List<string> paths, string remedy)
    {
        if (paths.Count == 0) return;
        paths.Sort(StringComparer.Ordinal);
        text.Append("【").Append(title).Append(" · ").Append(paths.Count).Append("】 ").AppendLine(remedy);
        foreach (string path in paths) text.Append("  ").AppendLine(path);
        text.AppendLine();
    }

    private void Report()
    {
        var text = new StringBuilder();
        const string verify = "备份后到 Steam → 属性 → 已安装文件 → 验证完整性。";
        Group(text, "无法读取", unreadable, "关闭占用程序，确认本地文件和读取权限后重试。");
        Group(text, "不支持的链接", links, "请改用本机实际文件或目录。未读取链接内容。");
        Group(text, "多余", extra, "未识别为支持的新增 XNB 贴图。请检查文件类型和目录，备份可移到游戏目录外。");
        Group(text, "路径大小写不同", casing, "先改为临时名称，再改成箭头右侧的名称。");
        Group(text, "缺失", missing, verify);
        Group(text, "大小或内容不符", changed, "仅有效的 XNB 贴图可以替换。请检查文件类型和可读性。");
        throw new SteamContentError(root, "发现 " + Count + " 项素材问题", text.ToString().TrimEnd());
    }
}
