// Manual updates for the portable Windows kit. No services, scheduled jobs,
// installation privileges or changes to Windows update settings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

internal static class BuilderUpdate
{
    internal const string Page = "https://github.com/Poshandka/StarDuo/releases/latest";
    private const string Api = "https://api.github.com/repos/Poshandka/StarDuo/releases/latest";
    internal const string Executable = "StarDuo Builder.exe";
    private const string Prefix = ".StarDuo-Update-";
    private const string Invalid = "发布信息无效或与本机不匹配，已停止更新。";

    [DataContract] private sealed class Release
    {
        [DataMember(IsRequired = true)] public string tag_name { get; set; }
        [DataMember(IsRequired = true)] public bool draft { get; set; }
        [DataMember(IsRequired = true)] public bool prerelease { get; set; }
        [DataMember] public string body { get; set; }
        [DataMember(IsRequired = true)] public Asset[] assets { get; set; }
    }
    [DataContract] private sealed class Asset
    {
        [DataMember] public string name { get; set; }
        [DataMember] public string state { get; set; }
        [DataMember] public string browser_download_url { get; set; }
        [DataMember] public long size { get; set; }
        [DataMember] public string digest { get; set; }
    }

    internal sealed class Candidate
    {
        internal string Version, Summary, Url, Hash;
        internal long Size;
    }

    private static Version Numbers(string value)
    {
        Version version;
        if (!Version.TryParse(value, out version) || value != version.ToString() ||
            Math.Max(Math.Max(version.Major, version.Minor), Math.Max(version.Build, version.Revision)) > 999999)
            throw new InvalidDataException(Invalid);
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    internal static Candidate Parse(Stream stream, string installed)
    {
        var release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
        if (release == null || release.draft || release.prerelease || String.IsNullOrEmpty(release.tag_name)
            || release.tag_name[0] != 'v' || release.assets == null) throw new InvalidDataException(Invalid);
        string tag = release.tag_name, version = tag.Substring(1);
        if (Numbers(version) <= Numbers(installed)) return null;
        string name = "StarDuo-" + version + "-Windows-x64.zip";
        string url = "https://github.com/Poshandka/StarDuo/releases/download/" + tag + "/" + name;
        var choices = Array.FindAll(release.assets, x => x != null && x.name == name);
        if (choices.Length != 1) throw new InvalidDataException(Invalid);
        var item = choices[0];
        if (item.state != "uploaded" || item.browser_download_url != url || item.size < 1 || item.size > 536870912 ||
            item.digest == null || item.digest.Length != 71 || !item.digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException(Invalid);
        string hash = item.digest.Substring(7);
        foreach (char c in hash) if (!Uri.IsHexDigit(c)) throw new InvalidDataException(Invalid);
        var lines = (release.body ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string summary = lines.Length == 0 ? "" : lines[0];
        return new Candidate { Version = version, Summary = summary.Substring(0, Math.Min(summary.Length, 180)),
            Url = url, Hash = hash, Size = item.size };
    }

    private static void Fetch(string url, Stream output, long limit, bool metadata)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.UserAgent = "StarDuo-Builder";
        if ((int)ServicePointManager.SecurityProtocol != 0) ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        request.Accept = metadata ? "application/vnd.github+json" : "application/octet-stream";
        request.AllowAutoRedirect = !metadata;
        request.Timeout = request.ReadWriteTimeout = metadata ? 12000 : 60000;
        using (var response = (HttpWebResponse)request.GetResponse())
        {
            Uri target = response.ResponseUri;
            if (response.StatusCode != HttpStatusCode.OK || target.Scheme != "https" || response.ContentLength > limit ||
                (metadata ? target.AbsoluteUri != Api : target.Host != "github.com" &&
                 target.Host != "release-assets.githubusercontent.com" && target.Host != "objects.githubusercontent.com"))
                throw new InvalidDataException(Invalid);
            using (var input = response.GetResponseStream())
            {
                var buffer = new byte[65536];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + n > limit) throw new InvalidDataException(Invalid);
                    output.Write(buffer, 0, n);
                }
            }
        }
    }

    internal static Candidate Check(string version)
    {
        string advertised = null;
        const string prefix = "https://github.com/Poshandka/StarDuo/releases/tag/v";
        try
        {
            if ((int)ServicePointManager.SecurityProtocol != 0) ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var head = (HttpWebRequest)WebRequest.Create(Page);
            head.Method = "HEAD";
            head.UserAgent = "StarDuo-Builder";
            head.Timeout = head.ReadWriteTimeout = 10000;
            using (var response = (HttpWebResponse)head.GetResponse())
            {
                string url = response.ResponseUri.AbsoluteUri;
                if (response.StatusCode == HttpStatusCode.OK && url.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string tag = url.Substring(prefix.Length);
                    if (Numbers(tag) <= Numbers(version)) return null;
                    advertised = tag;
                }
            }
        }
        catch (WebException) { /* Try the release metadata if HEAD is unavailable. */ }
        catch (InvalidDataException) { }
        using (var data = new MemoryStream())
        {
            try { Fetch(Api, data, 1048576, true); }
            catch (WebException)
            {
                if (advertised == null) throw new IOException("暂时无法连接 GitHub 检查更新。仍可离线打包，请稍后再试。");
                throw new IOException("发现 v" + advertised + "，暂时无法核对更新包，未替换当前版本。请稍后再试。");
            }
            data.Position = 0;
            var next = Parse(data, version);
            if (advertised != null && (next == null || next.Version != advertised)) throw new InvalidDataException(Invalid);
            return next;
        }
    }

    private static string Digest(Stream input)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    private static bool Allowed(string name)
    {
        if (name.Length == 0 || name.Length > 200 || name.IndexOfAny(new[] { '\\', ':', '\0' }) >= 0) return false;
        string[] parts = name.Split('/');
        foreach (string part in parts)
            if (part.Length == 0 || part.Trim() != part || part.EndsWith(".", StringComparison.Ordinal)
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) != -1) return false;
        if (parts.Length == 1)
            return Array.IndexOf(new[] { Executable, "VERSION", "Start-IPA.cmd", "starduo.cmd", "LICENSE",
                                       "LICENSES.txt", "README.md", "ios-host.zip" }, name) >= 0;
        return parts[0] == "tools" || parts[0] == "local" || parts[0] == "desktop" || parts[0] == "licenses"
            || name == "Vendor/lz4/LICENSE" || name == "TextCopy.Ios/Upstream/LICENSE";
    }

    // Extract only the verified assets into a new, private working directory.
    // The caller holds the same file open through hashing and extraction.
    internal static List<string> Extract(string archive, string incoming, Candidate candidate)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var file = File.OpenRead(archive))
        {
            if (file.Length != candidate.Size || !String.Equals(Digest(file), candidate.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包校验失败。");
            file.Position = 0;
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                long budget = 1073741824L;
                if (zip.Entries.Count > 4096) throw new InvalidDataException(Invalid);
                foreach (var member in zip.Entries)
                {
                    string name = member.FullName;
                    if (!Allowed(name) || !names.Add(name) || member.Length > budget || member.Length < 0
                        || ((member.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                        throw new InvalidDataException(Invalid);
                    budget -= member.Length;
                    string destination = KitRepair.Local(incoming, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (var input = member.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                    {
                        input.CopyTo(output);
                        if (output.Length != member.Length) throw new InvalidDataException(Invalid);
                    }
                }
            }
        }
        if (!names.Contains(Executable) || !names.Contains("VERSION") ||
            File.ReadAllText(Path.Combine(incoming, "VERSION")).Trim() != candidate.Version ||
            KitRepair.Damaged(incoming, false).Length != 0 || KitRepair.Damaged(incoming, true).Length != 0)
            throw new InvalidDataException(Invalid);
        var result = new List<string>(names);
        result.Remove(Executable);
        result.Add(Executable);
        return result;
    }

    // Journal every replaced file, including the EXE last. Never move the kit
    // directory as a whole: the player may keep output and Mods beside it.
    internal static void Apply(string kit, string incoming, string backup, List<string> files, Action launch)
    {
        var done = new Stack<string>();
        try
        {
            foreach (string name in files)
            {
                if (!Allowed(name)) throw new InvalidDataException(Invalid);
                string target = KitRepair.Local(kit, name), old = KitRepair.Local(backup, name);
                string next = KitRepair.Local(incoming, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(old));
                    File.Replace(next, target, old, true);
                }
                else File.Move(next, target);
                done.Push(name);
            }
            launch();
        }
        catch
        {
            bool restored = true;
            while (done.Count > 0)
            {
                string name = done.Pop();
                try
                {
                    string target = KitRepair.Local(kit, name), old = KitRepair.Local(backup, name);
                    if (File.Exists(old)) File.Replace(old, target, null, true);
                    else File.Move(target, KitRepair.Local(incoming, name));
                }
                catch (Exception) { restored = false; }
            }
            if (!restored) throw new IOException("未能完整还原，请保留备份目录 " + backup);
            throw;
        }
    }

    internal static void Prepare(string root, Candidate next)
    {
        string work = Path.Combine(root, Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string zip = Path.Combine(work, "download.zip");
        try
        {
            using (var output = new FileStream(zip, FileMode.CreateNew, FileAccess.Write))
            {
                try { Fetch(next.Url, output, next.Size, false); }
                catch (WebException) { throw new IOException("未能下载完整更新包，原版已保留。请检查网络后再试。"); }
            }
            using (var file = File.OpenRead(zip))
                if (file.Length != next.Size || !String.Equals(Digest(file), next.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包校验失败。");
            // Run this installed version from a sibling of the staged files so
            // the old EXE is no longer locked during replacement.
            string helper = Path.Combine(work, "StarDuo Update.exe");
            File.Copy(Path.Combine(root, Executable), helper);
            using (var parent = Process.GetCurrentProcess())
            {
                string args = "--finish-update " + parent.Id + " " + next.Version + " " + next.Size + " " + next.Hash;
                using (var child = Process.Start(new ProcessStartInfo(helper, args) { WorkingDirectory = work, UseShellExecute = false }))
                {
                    if (child == null) throw new IOException("无法启动更新助手。");
                    for (int i = 0; i < 200 && !child.HasExited; ++i)
                    {
                        if (File.Exists(Path.Combine(work, "ready"))) return;
                        System.Threading.Thread.Sleep(100);
                    }
                    throw new IOException("更新助手未就绪，当前版本未更改。");
                }
            }
        }
        finally
        {
            if (!File.Exists(Path.Combine(work, "ready"))) try { File.Delete(zip); } catch (IOException) { }
        }
    }

    internal static void Finish(string[] args)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Guid token;
        if (args.Length != 5 || !dir.Name.StartsWith(Prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(dir.Name.Substring(Prefix.Length), "N", out token)
            || (dir.Attributes & FileAttributes.ReparsePoint) != 0 || dir.Parent == null)
            throw new InvalidDataException(Invalid);
        string root = dir.Parent.FullName, work = dir.FullName, incoming = Path.Combine(work, "new");
        string executable = Path.Combine(root, Executable);
        var next = new Candidate { Version = args[2], Size = long.Parse(args[3]), Hash = args[4] };
        string zip = Path.Combine(work, "download.zip");
        List<string> files;
        using (var parent = Process.GetProcessById(int.Parse(args[1])))
        {
            if (!String.Equals(parent.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)
                || Numbers(next.Version) <= Numbers(File.ReadAllText(Path.Combine(root, "VERSION")).Trim()))
                throw new InvalidDataException(Invalid);
            files = Extract(zip, incoming, next);
            File.Delete(zip);
            File.WriteAllText(Path.Combine(work, "ready"), "ready");
            if (!parent.WaitForExit(30000)) throw new IOException("请先关闭原助手再更新。");
        }
        Apply(root, incoming, Path.Combine(work, "previous"), files, () => {
            using (var app = Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false }))
                if (app == null || app.WaitForExit(1500)) throw new IOException("新版无法启动，已尝试恢复旧版。");
        });
    }
}
