// Windows 10 / 11, built with the inbox .NET Framework C# compiler.
// The offline kit's builder remains authoritative for all Steam and archive checks.
using System;
using System.ComponentModel;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class PackageJob
{
    internal static readonly string[] Keys = { "cp", "spacecore", "gmcm" };

    // Environment.OSVersion can report Windows 8 on an unmanifested .NET Framework process.
    // Read the installed build number directly instead of relying on the compatibility shim.
    internal static int SystemBuild()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return 0;
        int value;
        try
        {
            const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            if (Int32.TryParse(Registry.GetValue(key, "CurrentBuildNumber", null) as string, out value)
                && value > 0) return value;
        }
        catch (Exception ex)
        {
            if (!(ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)) throw;
        }
        var info = new VersionInfo { Size = Marshal.SizeOf(typeof(VersionInfo)) };
        if (RtlGetVersion(ref info) == 0) return info.Build;
        return Environment.OSVersion.Version.Build;
    }

    [StructLayout(LayoutKind.Sequential, Size = 276)]
    private struct VersionInfo { internal int Size, Major, Minor, Build; }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int RtlGetVersion(ref VersionInfo info);

    internal static string BuilderProgram(string kit, int build)
    {
        return Path.Combine(kit, "tools", build > 0 && build < 22000
            ? "StarDuo.Builder.Win10.exe" : "StarDuo.Builder.exe");
    }

    internal static string Selection(bool[] chosen)
    {
        var selected = new System.Collections.Generic.List<string>();
        for (int i = 0; i < Keys.Length; ++i)
            if (chosen[i]) selected.Add(Keys[i]);
        return selected.Count == 0 ? "none" : String.Join(",", selected);
    }

    internal static bool[] ParseSelection(string value)
    {
        var chosen = new bool[Keys.Length];
        if (value == "none") return chosen;
        foreach (string key in value.Split(','))
        {
            int index = Array.IndexOf(Keys, key);
            if (index < 0 || chosen[index]) throw new ArgumentException("前置 Mod 选项无效，请重新勾选。");
            chosen[index] = true;
        }
        return chosen;
    }

    internal static string[] FrameworkState(string kit, int build, bool prepare, string selection)
    {
        bool[] requested = ParseSelection(selection);
        string program = BuilderProgram(kit, build);
        string args = (prepare ? "--prepare-frameworks " : "--check-frameworks ") + selection;
        var start = new ProcessStartInfo(program, args) {
            WorkingDirectory = kit, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        using (var process = Process.Start(start))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(prepare ? 240000 : 30000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new IOException(prepare ? "补齐前置超时，请检查网络和工具包的写入权限。" : "环境检测超时，请重新检测。");
            }
            string error = stderr.GetAwaiter().GetResult().Trim();
            string output = stdout.GetAwaiter().GetResult();
            if (process.ExitCode != 0 && (prepare || process.ExitCode != 3))
            {
                if (error.Length > 700) error = error.Substring(error.Length - 700);
                throw new IOException((prepare ? "补齐前置失败，请检查网络、缓存与写入权限。" : Hint(error)) + "\n" + error);
            }
            var state = new string[Keys.Length];
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.StartsWith("FRAMEWORK ", StringComparison.Ordinal)) continue;
                string[] fields = line.Split(' ');
                int index = Array.IndexOf(Keys, fields[1]);
                if (fields.Length != 3 || index < 0 || state[index] != null || !requested[index]
                    || (fields[2] != "ready" && fields[2] != "missing" && fields[2] != "invalid"))
                    throw new InvalidDataException("无法读取前置 Mod 状态，请完整解压同一版本工具包。");
                state[index] = fields[2];
            }
            for (int i = 0; i < Keys.Length; ++i)
                if (requested[i] && (state[i] == null || (prepare && state[i] != "ready")))
                    throw new InvalidDataException("无法确认前置 Mod 的状态，请检查工具包。");
            return state;
        }
    }

    internal static string Folder(string path)
    {
        string text = path.Trim().Trim('"');
        if (text.Length == 0 || text.IndexOfAny(Path.GetInvalidPathChars()) != -1)
            throw new ArgumentException("请选择文件夹。");
        string full = Path.GetFullPath(text);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("找不到文件夹，请检查路径。\n" + full);
        return full;
    }

    internal static bool HasGame(string path)
    {
        // Farm.xnb may itself be missing. Let the content inspector explain it.
        return File.Exists(Path.Combine(path, "Stardew Valley.dll"));
    }

    // Windows argv uses backslashes before a closing quote as escapes.
    internal static string Quote(string path)
    {
        if (path.Contains("\"")) throw new ArgumentException("文件夹路径不能包含双引号。");
        return "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";
    }

    internal static string NextOutput(string folder, string version, bool desktop)
    {
        Version release;
        if (!Version.TryParse(version, out release)) throw new InvalidDataException("工具包版本不完整，请重新解压。");
        string stem = Path.Combine(folder, "Stardew-" + release + (desktop ? "-Windows-x64" : ""));
        string suffix = desktop ? ".zip" : ".ipa";
        string next = stem + suffix;
        for (int i = 2; File.Exists(next) || Directory.Exists(next); ++i)
            next = stem + " (" + i + ")" + suffix;
        return next;
    }

    private static string Hint(string error)
    {
        if (error.IndexOf("support CET", StringComparison.OrdinalIgnoreCase) >= 0)
            return "系统不支持所选启动程序的 CET 设置，请完整解压包含 Windows 10 兼容版入口的统一工具包。";
        if (error.IndexOf("framework-cache", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("framework checksum", StringComparison.OrdinalIgnoreCase) >= 0)
            return "请点「一键补齐」重新校验选中的前置 Mod。";
        if (error.Contains("Steam") || error.Contains("Stardew Valley.dll"))
            return "请核对游戏版本，并在 Steam 中验证游戏文件完整性。";
        if (error.Contains("template") || error.Contains("checksum") || error.Contains("Offline tool"))
            return "请将同一版本的 Windows 离线工具包完整解压到新目录。";
        return "请检查工具包、可用磁盘空间和文件夹写入权限。";
    }

    internal static string Build(string kit, string gamePath, string targetPath, Action<string> status, bool desktop,
        string frameworks = null, bool customContent = false)
    {
        string toolset = Path.Combine(kit, "desktop");
        string script = Path.Combine(toolset, "pack.py");
        string program = desktop ? Path.Combine(toolset, "python", "python.exe")
                                 : BuilderProgram(kit, SystemBuild());
        bool ready = desktop ? File.Exists(script) && File.Exists(Path.Combine(toolset, "layout.json"))
                             : File.Exists(Path.Combine(kit, "ios-host.zip"));
        string release = Path.Combine(kit, "VERSION");
        if (!File.Exists(program) || !ready || !File.Exists(release))
            throw new FileNotFoundException("请把打包助手放在完整解压的 Windows 离线工具包内，与 starduo.cmd 放在一起。");
        if (!desktop && (File.Exists(Path.Combine(kit, "starduo.py")) ||
            !File.Exists(Path.Combine(kit, "local", "StarDuoBuild.json"))))
            throw new InvalidDataException("请将当期 Windows 助手完整解压到新文件夹，勿混入源码或旧工具。");
        string game = Folder(gamePath);
        if (!HasGame(game)) throw new DirectoryNotFoundException("请选择包含 Stardew Valley.dll 和 Content 的 Windows 游戏目录。\n在 Steam 中打开「已安装文件 → 浏览」即可找到。");
        string target = targetPath.Trim().Trim('"');
        if (target.Length == 0) throw new ArgumentException("请选择保存位置。");
        string output = NextOutput(Path.GetFullPath(target), File.ReadAllText(release).Trim(), desktop);
        string gameRoot = game.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (output.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请在游戏文件夹外保存成品。");
        if (desktop && output.StartsWith(toolset + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请在工具包的 desktop 文件夹外保存 ZIP。");

        SteamContent.Check(game, false, status, customContent ? kit : null);
        status(desktop ? "正在核对 Windows 离线工具…" : "正在核对 iOS 组件和游戏版本…");
        // The desktop script prints the final path to a pipe, which may be outside the system code page.
        string args = (desktop ? "-I -B -X utf8 " + Quote(script) + " --desktop " : "")
                    + Quote(game) + " --output " + Quote(output);
        if (frameworks != null)
            args += " --frameworks " + Selection(ParseSelection(frameworks));
        if (customContent) args += " --custom-content";
        var start = new ProcessStartInfo(program, args) {
            WorkingDirectory = kit, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (desktop) start.StandardOutputEncoding = start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        using (var process = Process.Start(start))
        {
            // Drain both pipes concurrently even when a child tool reports a long error.
            var stderr = process.StandardError.ReadToEndAsync();
            bool checkingResources = false;
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                checkingResources = line.StartsWith("Copying and checking") ||
                    line.StartsWith("Checking the Steam game");
                if (line.StartsWith("Downloading ")) status("正在下载并校验前置 Mod…");
                else if (line.StartsWith("Checking the Steam game")) status("正在校验游戏文件并制作桌面版…");
                else if (line.StartsWith("Verified the iOS template")) status("正在准备游戏程序…");
                else if (line.StartsWith("Copying and checking")) status("正在复制并校验游戏资源…");
                else if (line.StartsWith("Custom textures: ")) status(line);
                else if (line.StartsWith("Building the offline")) status("正在生成百科、图标和存档支持…");
                else if (line.StartsWith("Writing the iPhone")) status("正在写入并校验完整 IPA…");
            }
            process.WaitForExit();
            string details = stderr.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                // Includes same-length edits, which only the backend's SHA-256
                // check can detect on the fast path. Keep unrelated errors intact.
                if (checkingResources || details.Contains("Steam Content") ||
                    details.Contains("Steam file verification failed") || details.Contains("game resources") ||
                    details.IndexOf(Path.Combine(game, "Content") + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    SteamContent.Check(game, true, status, customContent ? kit : null);
                if (details.Length > 1400) details = details.Substring(details.Length - 1400);
                throw new IOException(Hint(details) + "\n\n退出码 " + process.ExitCode + "\n" + details);
            }
        }
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new IOException("打包器已退出，但找不到新生成的文件。\n" + output);
        return output;
    }
}

internal sealed partial class Packager : Form
{
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "--finish-update")
        {
            try { BuilderUpdate.Finish(args); }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "打包助手更新未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }
        Application.Run(new Packager());
    }

    private static readonly Color Ink = Color.FromArgb(87, 47, 36);
    private static readonly Color Paper = Color.FromArgb(255, 229, 173);
    private static readonly Color Field = Color.FromArgb(255, 246, 211);
    private readonly string kit = AppDomain.CurrentDomain.BaseDirectory;
    private readonly BackgroundWorker worker = new BackgroundWorker { WorkerReportsProgress = true };
    private readonly TextBox game = new TextBox(), target = new TextBox();
    private readonly Label status = new Label(), note = new Label(), credit = new Label();
    private readonly PixelButton github = new PixelButton(), redbook = new PixelButton();
    private readonly PixelButton release = new PixelButton();
    private bool updating;
    private readonly LinkLabel reveal = new LinkLabel();
    private readonly ProgressBar progress = new ProgressBar();
    private readonly PixelButton ipa = new PixelButton(), windows = new PixelButton(), build = new PixelButton();
    private readonly System.Collections.Generic.Dictionary<string, Image> images =
        new System.Collections.Generic.Dictionary<string, Image>();
    private readonly PixelButton prepare = new PixelButton();
    private readonly LinkLabel inspect = new LinkLabel();
    private readonly Label environment = new Label(), pathHint = new Label();
    private string environmentDetail;
    private bool environmentReady;
    private readonly ToolTip tips = new ToolTip();
    private readonly PixelCheck customContent = new PixelCheck();
    private readonly PixelCheck[] mods = { new PixelCheck(), new PixelCheck(), new PixelCheck() };
    private readonly string[] modTitles = {
        "Content Patcher 2.9.1", "SpaceCore 1.28.4", "Generic Mod Config Menu 1.16.0"
    };
    private readonly int systemBuild = PackageJob.SystemBuild();
    private string[] damaged = new string[0], frameworkState;
    private bool initialized, settingChecks, haveSelection;
    private string checkError;
    private enum Work { Check, Prepare, Build, RecheckContent }
    private Work current;
    private readonly float scale;
    private readonly Font body, heading, action, small;
    private bool desktop;
    private string product;

    private Packager()
    {
        SuspendLayout();
        Text = "StarDuo  ·  打包助手";
        BackColor = Paper;
        ForeColor = Ink;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception) { /* A source-built helper can also run with the default icon. */ }

        // Keep a 720×668 logical canvas, including on small high-DPI laptops.
        var area = Screen.PrimaryScreen.WorkingArea;
        using (Graphics g = CreateGraphics())
            scale = Math.Min(g.DpiX / 96f, Math.Min((area.Width - 32) / 720f, (area.Height - 80) / 668f));
        ClientSize = new Size(Px(720), Px(668));
        Font = body = new Font("Microsoft YaHei UI", Px(15), FontStyle.Regular, GraphicsUnit.Pixel);
        heading = new Font(Font.FontFamily, Px(16), FontStyle.Bold, GraphicsUnit.Pixel);
        small = new Font(Font.FontFamily, Px(13), FontStyle.Bold, GraphicsUnit.Pixel);
        action = new Font(Font.FontFamily, Px(18), FontStyle.Bold, GraphicsUnit.Pixel);

        foreach (string name in new[] { "farm", "panel", "tab-on", "tab-off", "folder", "chest",
                                       "phone", "monitor", "go", "wood", "check", "github", "redbook", "sprout", "refresh" })
        {
            images[name] = null;
            string file = Path.Combine(kit, "tools", "art", name + ".png");
            if (File.Exists(file))
            {
                try { using (var art = Image.FromFile(file)) images[name] = new Bitmap(art); }
                catch (Exception) { /* Text and solid-color controls work even with an incomplete art folder. */ }
            }
        }

        Put(ipa, "完整 IPA", 56, 174, 296, 48).Glyph = images["phone"];
        Put(windows, "Windows 桌面版", 368, 174, 296, 48).Glyph = images["monitor"];
        ipa.Font = windows.Font = heading;
        ipa.GlyphSize = windows.GlyphSize = Px(32);
        ipa.Click += (s, e) => SelectProduct(false);
        windows.Click += (s, e) => SelectProduct(true);
        Put(note, "", 56, 222, 608, 38).TextAlign = ContentAlignment.MiddleCenter;
        AddPath(game, "Steam 游戏文件夹", 310);
        Put(pathHint, "可拖入 Stardew Valley 文件夹", 274, 277, 210, 26).TextAlign = ContentAlignment.MiddleRight;
        Put(customContent, "自定义素材兼容模式", 292, 270, 194, 34).Mark = images["check"];
        customContent.InkColor = Ink;
        customContent.AccessibleName = customContent.Text;
        tips.SetToolTip(customContent, "保留 Content 原路径上替换的 XNB 贴图。只读检查，不会还原游戏文件。");
        customContent.CheckedChanged += (s, e) => { UpdateNote(); ResetResult(); };
        Put(pcButton, "PC Mod  0/0", 492, 269, 172, 36).Skin = images["wood"];
        pcButton.Font = small;
        pcButton.Click += (s, e) => ChoosePcMods();
        AddPath(target, "保存到", 396);
        tips.SetToolTip(target, "同名文件会自动编号");
        target.Text = Path.Combine(kit, "output");
        try
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", "") as string;
            if (!String.IsNullOrEmpty(steam))
            {
                string guess = Path.Combine(steam, "steamapps", "common", "Stardew Valley");
                if (PackageJob.HasGame(guess)) game.Text = Path.GetFullPath(guess);
            }
        }
        catch (Exception) { /* The folder picker also works without registry access. */ }

        Put(new Label(), "前置 Mod", 56, 462, 128, 38).Font = heading;
        string[] labels = { "Content Patcher", "SpaceCore", "GMCM" };
        int[] starts = { 202, 414, 576, 664 };
        for (int i = 0; i < mods.Length; ++i)
        {
            var choice = Put(mods[i], labels[i], starts[i], 464, starts[i + 1] - starts[i], 34);
            choice.Mark = images["check"];
            choice.InkColor = Ink;
            choice.AccessibleName = modTitles[i];
            choice.CheckedChanged += (s, e) => {
                if (settingChecks) return;
                SaveSelection();
                ResetResult();
                ScanMods(false);
            };
        }

        Put(environment, "", 56, 502, 408, 40).Font = small;
        Put(inspect, "环境详情", 590, 502, 74, 40).TextAlign = ContentAlignment.MiddleRight;
        inspect.LinkColor = inspect.VisitedLinkColor = Color.FromArgb(35, 94, 43);
        Put(prepare, "一键补齐", 552, 503, 112, 38).Skin = images["wood"];
        prepare.Font = heading;
        inspect.LinkClicked += (s, e) => ShowEnvironment();
        prepare.Click += (s, e) => Begin(Work.Prepare);
        tips.SetToolTip(inspect, "查看检测结果或重新检测");

        Put(release, "检查更新", 334, 90, 136, 26).Font = small;
        release.Skin = images["tab-on"];
        release.Glyph = images["refresh"];
        release.GlyphSize = Px(16);
        release.AccessibleName = "检查打包助手更新";
        tips.SetToolTip(release, "检查 GitHub 正式版，确认后才下载");
        release.Click += (s, e) => CheckUpdate();
        ReadVersion();
        Put(status, "", 56, 565, 396, 28).Font = heading;
        Put(credit, "by Poshanka", 84, 583, 130, 28).Font = heading;
        AddWebsite(github, "GitHub", "github", 220, "https://github.com/Poshandka/StarDuo");
        AddWebsite(redbook, "小红书", "redbook", 324, "https://xhslink.com/o/3VwQf1aEJ3h");
        Put(progress, "", 56, 604, 360, 10).Style = ProgressBarStyle.Marquee;
        Put(reveal, "打开所在文件夹", 56, 595, 172, 26).LinkColor = Color.FromArgb(30, 94, 49);
        reveal.LinkClicked += (sender, e) => Reveal();
        Put(build, "", 464, 571, 200, 52).Skin = images["go"];
        build.ForeColor = Color.White;
        build.Click += (s, e) => Begin(Work.Build);
        AcceptButton = build;

        AllowDrop = true;
        DragEnter += delegate(object sender, DragEventArgs e) {
            if (!worker.IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += delegate(object sender, DragEventArgs e) {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (!worker.IsBusy && paths != null && paths.Length == 1 && Directory.Exists(paths[0])) game.Text = paths[0];
        };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (updating && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            if (worker.IsBusy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                status.Text = "任务仍在进行，请完成后再关闭窗口。";
            }
        };
        worker.DoWork += Execute;
        worker.ProgressChanged += (sender, e) => status.Text = (string)e.UserState;
        worker.RunWorkerCompleted += Finish;
        Shown += (s, e) => { initialized = true; Begin(Work.Check); };
        SelectProduct(false);
        ResumeLayout();
    }

    private int Px(int value) { return (int)Math.Round(value * scale); }
    private Rectangle Box(int x, int y, int w, int h)
    {
        return Rectangle.FromLTRB(Px(x), Px(y), Px(x + w), Px(y + h));
    }

    private T Put<T>(T control, string text, int x, int y, int width, int height) where T : Control
    {
        control.Text = text;
        control.Bounds = Box(x, y, width, height);
        var label = control as Label;
        if (label != null)
        {
            label.BackColor = Color.Transparent;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.AutoEllipsis = true;
            label.UseMnemonic = false;
        }
        var button = control as PixelButton;
        if (button != null)
        {
            button.Font = action;
            button.GlyphSize = Px(40);
        }
        Controls.Add(control);
        return control;
    }

    private void AddPath(TextBox input, string label, int y)
    {
        Put(new Label(), label, 90, y - 32, 196, 26).Font = heading;
        input.BorderStyle = BorderStyle.None;
        input.BackColor = Field;
        input.ForeColor = Ink;
        input.AccessibleName = label;
        Put(input, "", 69, y + 10, 474, 24);
        var choose = Put(new PixelButton(), "选择", 568, y, 96, 40);
        input.TextChanged += (sender, e) => {
            if (input == game) { customContent.Checked = false; ScanMods(true); }
            choose.Text = String.IsNullOrWhiteSpace(input.Text) ? "选择" : "更改";
            ResetResult();
        };
        choose.AccessibleName = "选择" + label;
        choose.Skin = images["wood"];
        choose.Font = heading;
        choose.Click += delegate {
            using (var dialog = new FolderBrowserDialog { Description = label, ShowNewFolderButton = input == target })
            {
                if (Directory.Exists(input.Text)) dialog.SelectedPath = input.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) input.Text = dialog.SelectedPath;
            }
        };
    }

    private void SelectProduct(bool useWindows)
    {
        desktop = useWindows;
        ipa.Mark = windows.Mark = images["check"];
        ipa.Selected = !desktop;
        windows.Selected = desktop;
        ipa.Skin = images[desktop ? "tab-off" : "tab-on"];
        windows.Skin = images[desktop ? "tab-on" : "tab-off"];
        ipa.Invalidate();
        windows.Invalidate();
        UpdateNote();
        ResetResult();
        if (initialized) Begin(Work.Check);
    }

    private void UpdateNote()
    {
        note.Text = customContent.Checked ? "保留原路径上替换的 XNB 贴图，其他文件照常校验。原游戏不变。"
            : desktop ? "生成 Windows x64 压缩包，完整解压后打开 Stardew.exe。"
            : "适用于 iPhone 和 iPad，自行签名后安装。";
    }

    private void AddWebsite(PixelButton button, string title, string icon, int x, string address)
    {
        Put(button, title + " ↗", x, 579, 96, 36).Skin = images["wood"];
        button.Font = small;
        button.Glyph = images[icon];
        button.GlyphSize = Px(17);
        button.AccessibleName = "打开" + title;
        tips.SetToolTip(button, address);
        button.Click += (s, e) =>
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (Win32Exception)
            {
                MessageBox.Show(this, "请用浏览器打开 " + address, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
    }

    private async void CheckUpdate()
    {
        if (worker.IsBusy || updating || String.IsNullOrEmpty(release.VersionText)) return;
        string saved = release.VersionText;
        updating = true;
        Enabled = false;
        bool ready = false;
        try
        {
            release.Text = "检查中…";
            var next = await System.Threading.Tasks.Task.Run(() => BuilderUpdate.Check(saved.Substring(1)));
            if (next == null)
            {
                MessageBox.Show(this, "StarDuo 打包助手 " + saved + " 已是最新正式版。", "检查更新",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var text = next.Summary + "\n\n将下载 " + (next.Size / 1048576.0).ToString("0.0") +
                " MB，校验后在当前位置更新助手并重启。游戏和已生成的安装包保持原样。\n\n现在更新吗？";
            if (MessageBox.Show(this, text, "更新打包助手到 v" + next.Version + "？",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            release.Text = "更新中…";
            await System.Threading.Tasks.Task.Run(() => BuilderUpdate.Prepare(kit, next));
            ready = true;
        }
        catch (Exception error)
        {
            if (MessageBox.Show(this, error.Message + "\n\n要在浏览器中查看 GitHub 发布页吗？", "未完成更新",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(BuilderUpdate.Page) { UseShellExecute = true }); }
                catch (Win32Exception) { MessageBox.Show(this, BuilderUpdate.Page); }
            }
        }
        finally
        {
            updating = false;
            Enabled = true;
            release.Text = "检查更新";
        }
        if (ready) Close();
    }

    private void ReadVersion()
    {
        release.VersionText = null;
        try
        {
            Version v;
            if (Version.TryParse(File.ReadAllText(Path.Combine(kit, "VERSION")).Trim(), out v))
            {
                release.VersionText = "v" + v;
                release.AccessibleName = "检查更新，当前版本 " + v;
            }
        }
        catch (IOException) { /* Build reports incomplete kits with a recovery hint. */ }
        catch (UnauthorizedAccessException) { }
        release.Invalidate();
    }

    private string SelectedKeys()
    {
        return PackageJob.Selection(Array.ConvertAll(mods, mod => mod.Checked));
    }

    private static string SelectionPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (String.IsNullOrEmpty(root)) throw new IOException("找不到本地设置文件夹。");
        return Path.Combine(root, "StarDuo", "Builder", "frameworks.txt");
    }

    private void LoadSelection()
    {
        // A saved explicit 'none' takes precedence over any existing ZIPs.
        bool[] choice = Array.ConvertAll(frameworkState, state => state == "ready");
        try
        {
            var file = new FileInfo(SelectionPath());
            if (file.Exists && file.Length < 128)
                choice = PackageJob.ParseSelection(File.ReadAllText(file.FullName).Trim());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        settingChecks = true;
        for (int i = 0; i < mods.Length; ++i) mods[i].Checked = choice[i];
        settingChecks = false;
    }

    private void SaveSelection()
    {
        try
        {
            string path = SelectionPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, SelectedKeys());
        }
        catch (IOException) { /* Read-only profile. Keep the selection for this session. */ }
        catch (UnauthorizedAccessException) { }
    }

    private void ResetResult()
    {
        product = null;
        status.Text = "";
        UpdateControls();
    }

    private void ShowEnvironment()
    {
        if (worker.IsBusy || updating) return;
        using (var dialog = new Form { Text = "环境详情", BackColor = Paper, ForeColor = Ink, Font = body,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(Px(480), Px(252)) })
        {
            var info = new TextBox { Bounds = Box(20, 18, 440, 160), BackColor = Field, ForeColor = Ink,
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, TabStop = false,
                Text = (systemBuild < 22000 ? "Windows 10 x64" : "Windows 11 x64") + "  ·  " +
                    environment.Text + "\r\n\r\n" + environmentDetail };
            var retry = new PixelButton { Text = "重新检测", Bounds = Box(20, 193, 112, 40),
                Skin = images["wood"], Font = heading, DialogResult = DialogResult.Retry };
            var done = new PixelButton { Text = "完成", Bounds = Box(364, 193, 96, 40),
                Skin = images["wood"], Font = heading, DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange(new Control[] { info, retry, done });
            dialog.AcceptButton = dialog.CancelButton = done;
            if (dialog.ShowDialog(this) == DialogResult.Retry) Begin(Work.Check);
        }
    }

    private void UpdateControls()
    {
        bool busy = worker.IsBusy;
        bool ready = frameworkState != null && damaged.Length == 0;
        foreach (Control control in Controls)
            if (control is TextBox || control is Button) control.Enabled = !busy;

        int chosen = 0, missing = 0;
        for (int i = 0; i < mods.Length; ++i)
        {
            mods[i].Enabled = ready && !busy;
            string state = !ready ? "待检测" : frameworkState[i] == "ready" ? "已缓存"
                : frameworkState[i] == "invalid" ? "缓存损坏，勾选后重新下载" : "需要下载";
            tips.SetToolTip(mods[i], modTitles[i] + " · " + state);
            if (!mods[i].Checked) continue;
            ++chosen;
            if (ready && frameworkState[i] != "ready") ++missing;
        }
        SetPcButton();
        release.Enabled = !busy && !String.IsNullOrEmpty(release.VersionText);
        pathHint.Visible = String.IsNullOrWhiteSpace(game.Text);
        customContent.Visible = !String.IsNullOrWhiteSpace(game.Text);
        customContent.Enabled = !busy;
        environmentReady = ready && missing == 0 && !(busy && current == Work.Check);
        if (checkError != null)
        {
            environment.Text = "环境检测失败";
            environmentDetail = checkError;
        }
        else if (damaged.Length != 0)
        {
            environment.Text = "工具包有 " + damaged.Length + " 项缺失或损坏";
            environmentDetail = "点「一键补齐」选择原版工具包 ZIP。\r\n" + String.Join("\r\n", damaged);
        }
        else
        {
            environment.Text = busy && current == Work.Check ? "正在检测环境…" : !ready
                ? "待检测" : missing > 0 ? "需下载 " + missing + " 项前置" : "环境已就绪";
            environmentDetail = !ready ? "检测工具包及前置缓存，无需联网" : missing > 0
                ? "已选 " + chosen + " 项前置，需下载 " + missing + " 项。生成时只会联网补齐已勾选的缺失项。"
                : "已选 " + chosen + " 项前置，可离线生成";
            if (ready)
                for (int i = 0; i < mods.Length; ++i)
                    environmentDetail += "\r\n" + tips.GetToolTip(mods[i]);
        }
        environment.Bounds = environmentReady ? Box(84, 502, 372, 40) : Box(56, 502, 408, 40);
        environment.ForeColor = environmentReady ? Color.FromArgb(35, 94, 43) : Ink;
        bool needsRepair = damaged.Length != 0 || missing > 0;
        inspect.Enabled = !busy;
        inspect.Bounds = Box(needsRepair ? 462 : 590, 502, 74, 40);
        prepare.Visible = needsRepair;
        tips.SetToolTip(prepare, damaged.Length != 0 ? "从已下载的同版本 ZIP 恢复缺少或损坏的组件。"
            : "联网下载并校验已选缺件，保留其他已缓存的 Mod。");
        prepare.Enabled = !busy && needsRepair;
        build.Enabled = !modScanning && unavailable.Count == 0 && (scanFailure.Length == 0 || picked.Count == 0) && ready && !busy && game.Text.Trim().Length != 0 && target.Text.Trim().Length != 0;
        reveal.Visible = product != null && !busy;
        progress.Visible = busy;
        bool idle = !busy && product == null && String.IsNullOrEmpty(status.Text);
        credit.Visible = github.Visible = redbook.Visible = idle;
        status.Visible = !idle;
        status.Bounds = busy || product != null ? Box(56, 565, 396, 28) : Box(56, 583, 396, 28);
        Invalidate(Box(56, 510, 22, 100));
        build.Text = busy ? current == Work.Check || current == Work.RecheckContent ? "正在检测…" : current == Work.Prepare ? "正在补齐…" : "正在打包…"
                          : product != null ? "再次生成" : desktop ? "生成桌面版" : "生成完整 IPA";
        build.Glyph = product == null ? null : images["check"];
        build.Invalidate();
    }

    private sealed class Request
    {
        internal Work Action;
        internal bool Desktop, CustomContent;
        internal int Textures;
        internal string Game, Output, Selection, Archive;
        internal string[] Damaged, State, LocalMods;
        internal string Product;
    }

    private void Begin(Work action)
    {
        if (worker.IsBusy) return;
        if (action == Work.Build && (modScanning || unavailable.Count > 0)) return;
        string archive = null;
        if (action == Work.Prepare && damaged.Length != 0)
        {
            using (var dialog = new OpenFileDialog {
                Title = "请选择原来下载的 Windows 工具包 ZIP",
                Filter = "StarDuo 工具包 (*.zip)|*.zip", CheckFileExists = true, RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                archive = dialog.FileName;
            }
        }
        ++modGeneration;
        modScanning = false;
        tips.SetToolTip(status, "");
        current = action;
        checkError = null;
        product = null;
        status.Text = action == Work.Check ? "正在检测本机环境…" : action == Work.Prepare
            ? "正在检查所需组件…" : "正在检查文件夹…";
        worker.RunWorkerAsync(new Request {
            Action = action, Desktop = desktop, Game = game.Text, CustomContent = customContent.Checked,
            Output = target.Text, Selection = SelectedKeys(), Archive = archive, LocalMods = picked.ToArray()
        });
        UpdateControls();
    }

    private void Execute(object sender, DoWorkEventArgs e)
    {
        var job = (Request)e.Argument;
        e.Result = job;
        if (job.Archive != null)
        {
            worker.ReportProgress(0, "正在从原始 ZIP 恢复工具…");
            KitRepair.Restore(kit, job.Archive, job.Desktop, job.CustomContent);
        }
        job.Damaged = KitRepair.Damaged(kit, job.Desktop, job.CustomContent);
        if (job.Damaged.Length != 0) return;
        if (job.Action == Work.RecheckContent)
        {
            job.Textures = SteamContent.Check(PackageJob.Folder(job.Game), true,
                text => worker.ReportProgress(0, text), job.CustomContent ? kit : null);
            return;
        }
        if (job.Action == Work.Build)
        {
            job.Product = PcMods.Build(kit, job.Game, job.Output, text => {
                const string prefix = "Custom textures: ";
                if (text.StartsWith(prefix) && Int32.TryParse(text.Substring(prefix.Length), out job.Textures))
                    text = "已核对 " + job.Textures + " 张自定义贴图…";
                worker.ReportProgress(0, text);
            }, job.Desktop, job.Selection, job.LocalMods, job.CustomContent);
            return;
        }
        if (job.Action == Work.Prepare && job.Selection != "none")
        {
            worker.ReportProgress(0, "正在补齐并校验已选前置…");
            PackageJob.FrameworkState(kit, systemBuild, true, job.Selection);
        }
        job.State = PackageJob.FrameworkState(kit, systemBuild, false, String.Join(",", PackageJob.Keys));
    }

    private void Finish(object sender, RunWorkerCompletedEventArgs e)
    {
        if (e.Error != null)
        {
            if (current == Work.Check)
            {
                damaged = new string[0];
                frameworkState = null;
                checkError = e.Error.Message;
                status.Text = "请完整解压工具包，再重新检测。";
            }
            else status.Text = e.Error is SteamContentError ? "游戏素材未通过检查，请按清单处理。" : "未完成，请检查提示后重试。";
            UpdateControls();
            var mismatch = e.Error as SteamContentError;
            if (mismatch != null) ShowContentIssues(mismatch);
            else if (current != Work.Check)
            {
                MessageBox.Show(this, e.Error.Message, current == Work.RecheckContent ? "素材检查未完成" :
                    current == Work.Build ? "打包未完成" : "补齐未完成",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }
        var job = (Request)e.Result;
        damaged = job.Damaged;
        if (damaged.Length > 0)
        {
            status.Text = "请先恢复缺少或损坏的组件。";
        }
        else if (job.Action == Work.RecheckContent)
        {
            status.Text = job.CustomContent ? "检查通过，已识别 " + job.Textures + " 张自定义贴图。" : "素材检查通过，可以重新生成。";
        }
        else if (job.Action == Work.Build)
        {
            product = job.Product;
            for (int i = 0; i < mods.Length; ++i)
                if (mods[i].Checked) frameworkState[i] = "ready";
            status.Text = job.CustomContent ? "已生成 · 保留自定义贴图 " + job.Textures + " 张 · PC Mod " + job.LocalMods.Length + " 个"
                : "已生成 · PC Mod " + job.LocalMods.Length + " 个 · " + Path.GetFileName(product);
            tips.SetToolTip(status, job.LocalMods.Length == 0 ? "本次未选电脑上的 Mod。点「PC Mod」选择后重新生成。"
                : "已核对勾选的 Mod。安装后请在 Mod 管理中启用，已有同 ID 的版本及配置保留。");
        }
        else
        {
            ReadVersion();
            frameworkState = job.State;
            if (!haveSelection)
            {
                LoadSelection();
                haveSelection = true;
            }
            status.Text = "";
            ScanMods(false);
        }
        UpdateControls();
    }

    private void ShowContentIssues(SteamContentError issue)
    {
        using (var dialog = new Form {
            Text = "StarDuo  ·  游戏素材检查", BackColor = Paper, ForeColor = Ink, Font = body,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.None, ClientSize = new Size(Px(682), Px(480))
        })
        {
            dialog.MinimumSize = dialog.Size;
            var title = new Label { Text = issue.Message, Bounds = Box(20, 16, 646, 30), Font = action };
            var note = new Label { Text = "以下路径相对于 Content。助手未改动游戏文件。",
                Bounds = Box(20, 51, 646, 28), UseMnemonic = false };
            var list = new TextBox {
                Text = issue.Details, Multiline = true, ReadOnly = true, WordWrap = true,
                ScrollBars = ScrollBars.Vertical, BackColor = Field, ForeColor = Ink, MaxLength = 0,
                Bounds = Box(20, 87, 642, 312), AccessibleName = "异常文件与处理方法",
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            var copy = new PixelButton { Text = "复制清单", Bounds = Box(20, 418, 134, 42), Font = heading,
                Skin = images["wood"], Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            copy.Click += (s, e) => {
                try { Clipboard.SetText(issue.Details); copy.Text = "已复制"; }
                catch (ExternalException) { list.Focus(); list.SelectAll(); copy.Text = "按 Ctrl+C 复制"; }
            };
            var browse = new PixelButton { Text = "打开游戏目录", Bounds = Box(166, 418, 144, 42), Font = heading,
                Skin = images["wood"], Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
            browse.Click += (s, e) => {
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.Windows), "explorer.exe"), "\"" +
                        Path.GetDirectoryName(issue.Folder) + "\"") { UseShellExecute = false });
                }
                catch (Win32Exception ex) { MessageBox.Show(dialog, ex.Message, "无法打开游戏目录"); }
            };
            var retry = new PixelButton { Text = "重新检查", Bounds = Box(392, 418, 144, 42), Font = heading,
                Skin = images["go"], ForeColor = Color.White, DialogResult = DialogResult.Retry, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            var close = new PixelButton { Text = "关闭", Bounds = Box(548, 418, 114, 42), Font = heading,
                Skin = images["wood"], DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            dialog.Controls.AddRange(new Control[] { title, note, list, copy, browse, retry, close });
            dialog.CancelButton = close;
            dialog.Shown += (s, e) => { list.Select(0, 0); list.ScrollToCaret(); retry.Focus(); };
            if (dialog.ShowDialog(this) == DialogResult.Retry) Begin(Work.RecheckContent);
        }
    }

    private void Reveal()
    {
        try
        {
            if (!File.Exists(product)) throw new FileNotFoundException("找不到文件，可能已移动。\n" + product);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                "/select,\"" + product + "\"") { UseShellExecute = false });
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "无法定位文件"); }
    }

    private static void PaintTile(Graphics g, Image tile, Rectangle box, Color fallback)
    {
        if (tile == null)
        {
            if (fallback == Color.Transparent) return;
            using (var fill = new SolidBrush(fallback)) g.FillRectangle(fill, box);
            ControlPaint.DrawBorder(g, box, Ink, ButtonBorderStyle.Solid);
            return;
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(tile, box, 0, 0, tile.Width, tile.Height, GraphicsUnit.Pixel);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (images == null || images.Count == 0) { base.OnPaintBackground(e); return; }
        Graphics g = e.Graphics;
        // Keep the sign, farm and horizon at their native proportions; extend the meadow.
        PaintTile(g, images["farm"], Box(0, 0, 720, 600), Color.FromArgb(233, 188, 111));
        if (images["farm"] != null)
            g.DrawImage(images["farm"], Box(0, 574, 720, 94), 0, 253, 360, 47, GraphicsUnit.Pixel);
        if (images["farm"] == null)
            TextRenderer.DrawText(g, "StarDuo", action, Box(0, 48, 720, 38), Ink, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, "打包助手", heading, Box(250, 87, 74, 32), Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        PaintTile(g, images["panel"], Box(28, 150, 664, 492), Paper);
        if (credit.Visible) PaintTile(g, images["sprout"], Box(56, 586, 22, 22), Color.Transparent);
        if (environmentReady) PaintTile(g, images["check"], Box(56, 512, 20, 20), Color.Transparent);
        PaintTile(g, images["folder"], Box(56, 278, 26, 26), Color.Transparent);
        PaintTile(g, images["chest"], Box(56, 364, 26, 26), Color.Transparent);
        using (var rule = new SolidBrush(Color.FromArgb(210, 140, 65)))
        using (var field = new SolidBrush(Field))
        {
            foreach (int y in new[] { 260, 450, 552 })
                g.FillRectangle(rule, Box(56, y, 608, 2));
            foreach (int y in new[] { 310, 396 })
            {
                g.FillRectangle(rule, Box(56, y + 1, 500, 38));
                g.FillRectangle(field, Box(58, y + 3, 496, 34));
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tips.Dispose();
            worker.Dispose();
            foreach (Image image in images.Values) if (image != null) image.Dispose();
            if (body != null) body.Dispose();
            if (heading != null) heading.Dispose();
            if (action != null) action.Dispose();
            if (small != null) small.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class PixelCheck : CheckBox
    {
        internal Image Mark;
        internal Color InkColor;
        internal PixelCheck()
        {
            Appearance = Appearance.Button;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color ink = !Enabled ? Color.FromArgb(140, 108, 78) : Checked ? Color.FromArgb(35, 94, 43) : InkColor;
            int side = Height * 3 / 5, gap = Height / 5;
            var box = new Rectangle(0, (Height - side) / 2, side, side);
            e.Graphics.Clear(Paper);
            using (var fill = new SolidBrush(Field)) e.Graphics.FillRectangle(fill, box);
            ControlPaint.DrawBorder(e.Graphics, box, Color.FromArgb(192, 124, 67), ButtonBorderStyle.Solid);
            if (Checked && Mark != null)
                PaintTile(e.Graphics, Mark, Rectangle.Inflate(box, -2, -2), Color.Transparent);
            else if (Checked)
                ControlPaint.DrawMenuGlyph(e.Graphics, box, MenuGlyph.Checkmark, ink, Field);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(box.Right + gap, 0, Width - box.Right - gap, Height),
                ink, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ink, Field);
        }
    }

    // Keep normal Button keyboard, focus and accessibility behavior while drawing pixel skins.
    private sealed class PixelButton : Button
    {
        internal Image Skin, Glyph, Mark;
        internal int GlyphSize;
        internal bool Selected;
        internal string VersionText;
        internal PixelButton()
        {
            FlatStyle = FlatStyle.Flat;
            BackColor = Paper;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            bool over = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            int press = over && Capture ? 2 : 0;
            var fallback = ForeColor == Color.White ? Color.FromArgb(61, 126, 52)
                : Selected ? Color.FromArgb(255, 212, 103) : Color.FromArgb(227, 163, 85);
            PaintTile(g, Skin, ClientRectangle, fallback);
            if (over || !Enabled)
            {
                using (var shade = new SolidBrush(over ? Color.FromArgb(30, Color.White) : Color.FromArgb(65, Paper)))
                    g.FillRectangle(shade, Rectangle.Inflate(ClientRectangle, -4, -4));
            }
            int offset = 0;
            const TextFormatFlags center = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding;
            if (!String.IsNullOrEmpty(VersionText))
            {
                offset = Width * 49 / 136;
                TextRenderer.DrawText(g, VersionText, Font, new Rectangle(0, press, offset, Height),
                    ForeColor, center | TextFormatFlags.EndEllipsis);
                using (var divider = new Pen(Color.FromArgb(100, Ink)))
                    g.DrawLine(divider, offset, Height / 4 + press, offset, Height * 3 / 4 + press);
            }
            int side = Glyph == null ? 0 : GlyphSize;
            int gap = side == 0 ? 0 : side / 4;
            int textWidth = Math.Min(Width - offset - side - gap, TextRenderer.MeasureText(Text, Font, Size.Empty, center).Width);
            int left = offset + (Width - offset - textWidth - side - gap) / 2;
            PaintTile(g, Glyph, new Rectangle(left, (Height - side) / 2 + press, side, side), Color.Transparent);
            var label = new Rectangle(left + side + gap, press, textWidth, Height);
            TextRenderer.DrawText(g, Text, Font, label, ForeColor, center);
            if (Selected && Mark != null)
            {
                int markSize = GlyphSize * 3 / 5;
                PaintTile(g, Mark, new Rectangle(Width - GlyphSize, (Height - markSize) / 2 + press,
                    markSize, markSize), Color.Transparent);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -6, -6), ForeColor, Paper);
        }
    }
}
