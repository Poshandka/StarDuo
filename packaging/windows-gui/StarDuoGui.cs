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
                if (!prepare) throw new TimeoutException("环境检测超时，请重新检测。");
                throw new IOException("补齐前置超时，请检查网络和工具包的写入权限。");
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
        string frameworks = null)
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

        SteamContent.Check(game, false, status, kit);
        status(desktop ? "正在核对 Windows 离线工具…" : "正在核对 iOS 组件和游戏版本…");
        // The desktop script prints the final path to a pipe, which may be outside the system code page.
        string args = (desktop ? "-I -B -X utf8 " + Quote(script) + " --desktop " : "")
                    + Quote(game) + " --output " + Quote(output);
        if (frameworks != null)
            args += " --frameworks " + Selection(ParseSelection(frameworks));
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
                    SteamContent.Check(game, true, status, kit);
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
    private readonly Label gameSummary = new Label();
    private readonly Label status = new Label(), note = new Label(), credit = new Label();
    private readonly PixelButton githubLink = new PixelButton(), redbookLink = new PixelButton();
    private readonly EntryButton adjust = new EntryButton();
    private readonly PixelButton chooseGame = new PixelButton(), chooseTarget = new PixelButton();
    private readonly PixelButton release = new PixelButton();
    private bool updating;
    private readonly LinkLabel reveal = new LinkLabel();
    private readonly ProgressBar progress = new ProgressBar();
    private readonly PixelButton ipa = new PixelButton(), windows = new PixelButton(), build = new PixelButton();
    private readonly System.Collections.Generic.Dictionary<string, Image> images =
        new System.Collections.Generic.Dictionary<string, Image>();
    private readonly PixelButton prepare = new PixelButton();
    private readonly LinkLabel inspect = new LinkLabel();
    private readonly EntryButton environment = new EntryButton();
    private string environmentDetail, environmentSummary;
    private Action noticeAction;
    private readonly ToolTip tips = new ToolTip();
    private bool automaticFrameworks = true;
    private bool[] manualFrameworks = new bool[PackageJob.Keys.Length];
    private static readonly string[] frameworkNames = { "Content Patcher", "SpaceCore", "GMCM" };
    private readonly string[] modTitles = {
        "Content Patcher 2.9.1", "SpaceCore 1.28.4", "Generic Mod Config Menu 1.16.0"
    };
    private readonly int systemBuild = PackageJob.SystemBuild();
    private string[] damaged = new string[0], frameworkState;
    private bool initialized, haveSelection;
    private Exception checkError;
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

        // Keep a 720×640 logical canvas, including on small high-DPI laptops.
        var area = Screen.PrimaryScreen.WorkingArea;
        using (Graphics g = CreateGraphics())
            scale = Math.Min(g.DpiX / 96f, Math.Min((area.Width - 32) / 720f, (area.Height - 80) / 640f));
        ClientSize = new Size(Px(720), Px(640));
        Font = body = new Font("Microsoft YaHei UI", Px(15), FontStyle.Regular, GraphicsUnit.Pixel);
        heading = new Font(Font.FontFamily, Px(16), FontStyle.Bold, GraphicsUnit.Pixel);
        small = new Font(Font.FontFamily, Px(13), FontStyle.Bold, GraphicsUnit.Pixel);
        action = new Font(Font.FontFamily, Px(18), FontStyle.Bold, GraphicsUnit.Pixel);

        foreach (string name in new[] { "farm", "panel", "tab-on", "tab-off", "folder", "chest",
                                       "phone", "monitor", "go", "wood", "check", "sprout", "refresh",
                                       "save-slot", "puzzle", "layers", "next", "attention", "stop",
                                       "github", "github-small", "redbook", "redbook-small" })
        {
            images[name] = null;
            string file = Path.Combine(kit, "tools", "art", name + ".png");
            if (File.Exists(file))
            {
                try { using (var art = Image.FromFile(file)) images[name] = new Bitmap(art); }
                catch (Exception) { /* Text and solid-color controls work even with an incomplete art folder. */ }
            }
        }

        Put(ipa, "完整 IPA", 56, 134, 296, 48).Glyph = images["phone"];
        Put(windows, "Windows 桌面版", 368, 134, 296, 48).Glyph = images["monitor"];
        ipa.Font = windows.Font = heading;
        ipa.GlyphSize = windows.GlyphSize = Px(32);
        ipa.Click += (s, e) => SelectProduct(false);
        windows.Click += (s, e) => SelectProduct(true);
        Put(note, "", 56, 182, 608, 32).TextAlign = ContentAlignment.MiddleCenter;
        AddPath(game, "游戏目录", 224);
        AddPath(target, "保存到", 272);
        Put(new Label(), "本次打包内容", 56, 327, 220, 31).Font = heading;
        var privacy = Put(new Label(), "可能含个人数据，仅供自用", 336, 327, 328, 31);
        privacy.TextAlign = ContentAlignment.MiddleRight;
        privacy.Font = small;
        AddContentRow("存档", "save-slot", saveButton, 360);
        AddContentRow("Mod", "puzzle", pcButton, 404);
        AddContentRow("前置框架", "layers", adjust, 448);
        saveButton.Click += (s, e) => ChooseLocal(true);
        pcButton.Click += (s, e) => ChooseLocal(false);
        adjust.Click += (s, e) => ChooseFrameworks();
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

        Put(environment, "", 56, 501, 400, 40).Font = small;
        environment.Click += (s, e) => { if (noticeAction != null) noticeAction(); };
        Put(inspect, "环境详情", 590, 501, 74, 40).TextAlign = ContentAlignment.MiddleRight;
        inspect.LinkColor = inspect.VisitedLinkColor = Color.FromArgb(35, 94, 43);
        Put(prepare, "一键补齐", 552, 502, 112, 38).Skin = images["wood"];
        prepare.Font = heading;
        inspect.LinkClicked += (s, e) => ShowEnvironment();
        prepare.Click += (s, e) => Begin(Work.Prepare);
        tips.SetToolTip(inspect, "查看检测结果或重新检测");

        Put(release, "检查更新", 334, 67, 136, 26).Font = small;
        release.Skin = images["tab-on"];
        release.Glyph = images["refresh"];
        release.GlyphSize = Px(16);
        release.AccessibleName = "检查打包助手更新";
        tips.SetToolTip(release, "检查 GitHub 正式版，确认后才下载");
        release.Click += (s, e) => CheckUpdate();
        ReadVersion();
        Put(status, "", 56, 537, 396, 28).Font = heading;
        Put(credit, "by Poshanka", 84, 555, 130, 28).Font = heading;
        AddWebsite(githubLink, "GitHub", "github", 228, "https://github.com/Poshandka/StarDuo");
        AddWebsite(redbookLink, "小红书", "redbook", 276, "https://xhslink.com/o/3VwQf1aEJ3h");
        Put(progress, "", 56, 576, 360, 10).Style = ProgressBarStyle.Marquee;
        Put(reveal, "再次生成", 56, 567, 172, 26).LinkColor = Color.FromArgb(30, 94, 49);
        reveal.LinkClicked += (sender, e) => Begin(Work.Build);
        Put(build, "", 464, 543, 200, 52).Skin = images["go"];
        build.ForeColor = Color.White;
        build.Click += (s, e) => { if (product == null) Begin(Work.Build); else Reveal(); };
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
        // DPI measurement creates the handle before ClientSize is known.
        Load += (s, e) => CenterToScreen();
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
        Put(new Label(), label, 90, y, 92, 40).Font = heading;
        input.BorderStyle = BorderStyle.None;
        input.BackColor = Field;
        input.ForeColor = Ink;
        input.AccessibleName = label;
        Put(input, "", 195, y + 10, 350, 24);
        var summary = Put(input == game ? gameSummary : new Label(), "", 194, y + 5, 352, 30);
        summary.BackColor = Field;
        if (input == game)
        {
            // Paint inside the summary so the tick disappears while editing the full path.
            summary.Padding = new Padding(0, 0, Px(26), 0);
            summary.Paint += (sender, e) => {
                if (!gameFound) return;
                int side = Px(18);
                PaintTile(e.Graphics, images["check"], new Rectangle(summary.ClientSize.Width - side - Px(2),
                    (summary.ClientSize.Height - side) / 2, side, side), Color.Transparent);
            };
        }
        summary.Cursor = Cursors.IBeam;
        summary.BringToFront();
        Action showName = () => {
            var path = input.Text.Trim().Trim('"').TrimEnd('\\', '/');
            summary.Text = path.Length > 0 ? path.Split('\\', '/').Last() :
                input == game ? "选择或拖入 Steam 游戏文件夹" : "选择保存位置";
            summary.Visible = !input.Enabled || !input.Focused;
            tips.SetToolTip(summary, input.Text);
        };
        showName();
        // Leave fires before the edit control loses keyboard focus.
        input.GotFocus += (s, e) => showName();
        input.LostFocus += (s, e) => showName();
        input.EnabledChanged += (s, e) => showName();
        summary.Click += (s, e) => { input.Focus(); input.SelectAll(); };
        var choose = Put(input == game ? chooseGame : chooseTarget, "选择", 568, y, 96, 40);
        input.TextChanged += (sender, e) => {
            showName();
            if (input == game) ScanMods(true);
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
        ResetResult();
        if (initialized) Begin(Work.Check);
    }

    private void AddContentRow(string title, string icon, EntryButton button, int y)
    {
        Put(button, title, 56, y, 608, 44).Font = heading;
        button.Icon = images[icon];
        button.Cursor = Cursors.Hand;
    }

    private Image WebsiteGlyph(string icon, int size)
    {
        // Smaller screens need their own pixel grid to preserve the lettering and tail.
        var full = images[icon];
        if (full != null && full.Width <= size) return full;
        return images[icon + "-small"] ?? full;
    }

    private void AddWebsite(PixelButton button, string title, string icon, int x, string address)
    {
        Put(button, title, x, 546, 46, 46);
        button.IconOnly = true;
        button.Font = small;
        button.GlyphSize = Px(36);
        button.Glyph = WebsiteGlyph(icon, button.GlyphSize);
        button.AccessibleName = "打开" + title;
        tips.SetToolTip(button, title);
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

    private bool[] MatchedFrameworks()
    {
        var keys = localRows.Where(r => !r.blocked && picked.Contains(r.key) && r.frameworks != null)
            .SelectMany(r => r.frameworks).ToArray();
        return Array.ConvertAll(PackageJob.Keys, key => keys.Contains(key));
    }

    private string SelectedKeys()
    {
        return PackageJob.Selection(automaticFrameworks ? MatchedFrameworks() : manualFrameworks);
    }

    private void ChooseFrameworks()
    {
        using (var dialog = new Form { Text = "前置框架", BackColor = Paper, ForeColor = Ink, Font = body,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(Px(496), Px(304)) })
        {
            var auto = new RadioButton { Text = "自动匹配", Bounds = Box(24, 16, 184, 34), Checked = automaticFrameworks };
            var manual = new RadioButton { Text = "手动选择", Bounds = Box(248, 16, 184, 34), Checked = !automaticFrameworks };
            var hint = new Label { Bounds = Box(24, 60, 448, 48) };
            var ok = new Button { Text = "确定", Bounds = Box(364, 248, 108, 36), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Bounds = Box(248, 248, 108, 36), DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange(new Control[] { auto, manual, hint, cancel, ok });
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            var choices = automaticFrameworks ? MatchedFrameworks() : (bool[])manualFrameworks.Clone();
            var checks = new PixelCheck[choices.Length];
            for (int i = 0; i < checks.Length; i++)
            {
                int index = i;
                var check = new PixelCheck { Text = modTitles[i], Bounds = Box(24, 110 + 40 * i, 452, 36),
                    Mark = images["check"], InkColor = Ink };
                check.CheckedChanged += (s, e) => { if (check.Enabled && manual.Checked) choices[index] = check.Checked; };
                dialog.Controls.Add(checks[i] = check);
            }
            var pending = new Label { Text = "确定后将重新扫描，匹配结果会显示在主窗口。", Bounds = Box(24, 144, 448, 52) };
            dialog.Controls.Add(pending);
            Action render = () => {
                bool rescan = auto.Checked && !automaticFrameworks;
                pending.Visible = rescan;
                hint.Text = auto.Checked ? "优先使用电脑上的框架。仅为已选 Mod 匹配缺少的必需框架。" :
                    "勾选后使用内置版本。电脑上同名框架及其配置不会随包带入。";
                var preview = auto.Checked ? MatchedFrameworks() : choices;
                for (int i = 0; i < checks.Length; i++)
                {
                    checks[i].Visible = !rescan;
                    checks[i].Enabled = !auto.Checked;
                    checks[i].Checked = preview[i];
                }
            };
            auto.CheckedChanged += (s, e) => render();
            render();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (auto.Checked == automaticFrameworks && (auto.Checked || choices.SequenceEqual(manualFrameworks))) return;
            automaticFrameworks = auto.Checked;
            manualFrameworks = choices;
            SaveSelection();
            ResetResult();
            ScanMods(false, restore: true);
        }
    }

    private static string SelectionPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (String.IsNullOrEmpty(root)) throw new IOException("找不到本地设置文件夹。");
        return Path.Combine(root, "StarDuo", "Builder", "frameworks.txt");
    }

    private void LoadSelection()
    {
        // Preserve existing manual settings, including an explicit "none".
        try
        {
            var file = new FileInfo(SelectionPath());
            if (!file.Exists || file.Length >= 128) return;
            string saved = File.ReadAllText(file.FullName).Trim();
            if (saved == "auto") return;
            manualFrameworks = PackageJob.ParseSelection(saved);
            automaticFrameworks = false;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }

    private void SaveSelection()
    {
        try
        {
            string path = SelectionPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, automaticFrameworks ? "auto" : SelectedKeys());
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
                    environmentSummary + "\r\n\r\n" + environmentDetail };
            var retry = new PixelButton { Text = "重新检测", Bounds = Box(20, 193, 112, 40),
                Skin = images["wood"], Font = heading, DialogResult = DialogResult.Retry };
            var done = new PixelButton { Text = "完成", Bounds = Box(364, 193, 96, 40),
                Skin = images["wood"], Font = heading, DialogResult = DialogResult.Cancel };
            var repair = new PixelButton { Text = "一键补齐", Bounds = Box(144, 193, 112, 40),
                Skin = images["wood"], Font = heading, DialogResult = DialogResult.Yes, Visible = prepare.Visible };
            dialog.Controls.AddRange(new Control[] { info, retry, repair, done });
            dialog.AcceptButton = dialog.CancelButton = done;
            DialogResult answer = dialog.ShowDialog(this);
            if (answer == DialogResult.Retry) Begin(Work.Check);
            else if (answer == DialogResult.Yes) prepare.PerformClick();
        }
    }

    private void UpdateControls()
    {
        bool busy = worker.IsBusy;
        bool ready = frameworkState != null && damaged.Length == 0;
        foreach (Control control in Controls)
            if (control is TextBox || control is Button) control.Enabled = !busy;

        var active = automaticFrameworks ? MatchedFrameworks() : manualFrameworks;
        var titles = frameworkNames.Where((name, i) => active[i]).ToArray();
        int chosen = titles.Length;
        int missing = ready ? frameworkState.Where((state, i) => active[i] && state != "ready").Count() : 0;
        string mode = automaticFrameworks ? "自动匹配" : "手动选择";
        adjust.SetSummary(mode + (chosen > 0 ? " " + chosen + " 个" : automaticFrameworks ? "" : " · 不带入"), "");
        tips.SetToolTip(adjust, chosen > 0 ? mode + " · " + String.Join("、", titles) : adjust.Value);
        adjust.Enabled = ready && !busy && !modScanning;
        int blockedMods = localRows.Count(r => r.blocked && !r.skipped);
        int blockedSaves = farms.Count(r => r.blocked && !r.skipped);
        SetPcButton(blockedMods, blockedSaves);
        gameSummary.Invalidate();
        release.Enabled = !busy && !String.IsNullOrEmpty(release.VersionText);
        bool invalid = initialized && !busy && !modScanning && ready && !String.IsNullOrWhiteSpace(game.Text) && !gameFound;
        note.ForeColor = invalid ? Color.DarkRed : Ink;
        note.Text = invalid ? "未找到游戏，请在 Steam「已安装文件」中点「浏览」"
            : desktop ? "生成 Windows x64 压缩包，完整解压后打开 Stardew.exe。"
            : "适用于 iPhone 和 iPad，自行签名后安装。";
        if (checkError != null)
        {
            environmentSummary = checkError is TimeoutException ? "环境检测超时" : "环境检测失败";
            environmentDetail = checkError.Message;
        }
        else if (damaged.Length != 0)
        {
            environmentSummary = "工具包有 " + damaged.Length + " 项缺失或损坏";
            environmentDetail = "点「一键补齐」选择原版工具包 ZIP。\r\n" + String.Join("\r\n", damaged);
        }
        else
        {
            environmentSummary = busy && current == Work.Check ? "正在检测环境…" : !ready
                ? "待检测" : missing > 0 ? "需下载 " + missing + " 项前置" : "环境已就绪";
            environmentDetail = !ready ? "检测工具包及前置缓存，无需联网" : missing > 0
                ? "已选 " + chosen + " 项前置，需下载 " + missing + " 项。" +
                    (automaticFrameworks ? "点「一键补齐」下载并校验这些框架。" : "生成时只会联网补齐已勾选的缺失项。")
                : "已选 " + chosen + " 项前置，可离线生成";
            if (ready)
                for (int i = 0; i < modTitles.Length; ++i)
                    environmentDetail += "\r\n" + modTitles[i] + " · " +
                        (frameworkState[i] == "ready" ? "已缓存" : frameworkState[i] == "invalid" ? "缓存损坏" : "未缓存");
        }
        bool needsRepair = damaged.Length != 0 || missing > 0;
        environment.Bounds = Box(56, 501, needsRepair ? 400 : 508, 40);
        inspect.Enabled = !busy;
        inspect.Bounds = Box(needsRepair ? 462 : 590, 501, 74, 40);
        prepare.Visible = needsRepair;
        tips.SetToolTip(prepare, damaged.Length != 0 ? "从已下载的同版本 ZIP 恢复缺少或损坏的组件。"
            : "联网下载并校验已选缺件，保留其他已缓存的 Mod。");
        prepare.Enabled = !busy && needsRepair;
        build.Enabled = Scanned && ready && gameFound && !busy && (!automaticFrameworks || missing == 0)
            && game.Text.Trim().Length != 0 && target.Text.Trim().Length != 0;
        reveal.Visible = product != null && !busy;
        progress.Visible = busy;
        bool idle = !busy && product == null && String.IsNullOrEmpty(status.Text);
        credit.Visible = githubLink.Visible = redbookLink.Visible = idle;
        reveal.Enabled = !busy;
        status.Visible = !idle;
        status.Bounds = busy || product != null ? Box(56, 537, 396, 28) : Box(56, 555, 396, 28);
        Invalidate(Box(56, 555, 156, 28));
        build.Text = busy ? current == Work.Check || current == Work.RecheckContent ? "正在检测…" : current == Work.Prepare ? "正在补齐…" : "正在打包…"
                          : product != null ? "打开所在文件夹" : desktop ? "生成桌面版" : "生成完整 IPA";
        UpdateNotice(busy, missing, blockedMods, blockedSaves);
        build.Glyph = product == null ? null : images["check"];
        build.Invalidate();
    }

    private void SetNotice(string text, string icon = null, Action onClick = null)
    {
        noticeAction = onClick;
        environment.Text = text;
        environment.Icon = icon == null ? null : images[icon];
        environment.ForeColor = icon == "stop" ? Color.DarkRed : icon == "attention" ? Color.SaddleBrown :
            icon == "check" ? Color.FromArgb(35, 94, 43) : Ink;
        environment.Enabled = environment.TabStop = onClick != null;
        environment.Cursor = onClick == null ? Cursors.Default : Cursors.Hand;
        environment.AccessibleName = text;
        tips.SetToolTip(environment, onClick == null ? "" : "点击查看或处理");
        environment.Invalidate();
    }

    private void UpdateNotice(bool busy, int missing, int mods, int saves)
    {
        if (busy || modScanning)
            SetNotice(busy ? build.Text : "正在检查…");
        else if (frameworkState == null && checkError == null && damaged.Length == 0)
            SetNotice("正在检测…");
        else if (checkError != null)
            SetNotice(environmentSummary + "，点击查看详情", "stop", ShowEnvironment);
        else if (damaged.Length > 0 || (automaticFrameworks && missing > 0))
            SetNotice("缺少必要组件，请先补齐", "stop", ShowEnvironment);
        else if (scanFailure.Length > 0)
            SetNotice("扫描失败，点击重新扫描", "stop", () => ScanMods(false));
        else if (!gameFound || String.IsNullOrWhiteSpace(game.Text))
            SetNotice(String.IsNullOrWhiteSpace(game.Text) ? "请选择游戏目录" : "请更改游戏目录", "attention", chooseGame.PerformClick);
        else if (String.IsNullOrWhiteSpace(target.Text))
            SetNotice("请选择保存位置", "attention", chooseTarget.PerformClick);
        else if (unavailable.Count > 0 || missingFarms.Count > 0)
            SetNotice("已选内容有变化，请复核选择", "stop", () => ChooseLocal(unavailable.Count == 0));
        else if (mods > 0 || saves > 0)
        {
            string skipped = (mods > 0 ? mods + " 个 Mod" : "") + (mods > 0 && saves > 0 ? "、" : "") +
                (saves > 0 ? saves + " 个存档" : "");
            SetNotice("可以打包，将跳过 " + skipped, "attention", () => {
                if (mods == 0) ChooseLocal(true);
                else ChooseLocal(false, issues.Any(i => i.kind != "skip" && i.kind != "bundle"), true);
            });
        }
        else if (missing > 0)
            SetNotice("可以打包，生成时将下载 " + missing + " 项前置", "attention", ShowEnvironment);
        else SetNotice("可以打包", "check");
    }

    private sealed class Request
    {
        internal Work Action;
        internal bool Desktop;
        internal int Textures;
        internal string Game, Output, Selection, Archive, SaveRoot;
        internal string[] Damaged, State, LocalMods, Saves;
        internal string Product;
    }

    private void Begin(Work action)
    {
        if (worker.IsBusy) return;
        if (action == Work.Build && !Scanned) return;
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
        status.Text = action == Work.Check ? "" : action == Work.Prepare
            ? "正在检查所需组件…" : "正在检查文件夹…";
        worker.RunWorkerAsync(new Request {
            Action = action, Desktop = desktop, Game = game.Text,
            Output = target.Text, Selection = SelectedKeys(), Archive = archive, LocalMods = picked.ToArray(),
            SaveRoot = saveRoot, Saves = saveSelection.ToArray()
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
            KitRepair.Restore(kit, job.Archive, job.Desktop);
        }
        job.Damaged = KitRepair.Damaged(kit, job.Desktop);
        if (job.Damaged.Length != 0) return;
        if (job.Action == Work.RecheckContent)
        {
            job.Textures = SteamContent.Check(PackageJob.Folder(job.Game), true,
                text => worker.ReportProgress(0, text), kit);
            return;
        }
        if (job.Action == Work.Build)
        {
            job.Product = PcMods.Build(kit, job.Game, job.Output, text => {
                const string prefix = "Custom textures: ";
                if (text.StartsWith(prefix) && Int32.TryParse(text.Substring(prefix.Length), out job.Textures))
                    text = "自动保留 " + job.Textures + " 张自定义贴图…";
                worker.ReportProgress(0, text);
            }, job.Desktop, job.Selection, job.LocalMods, job.SaveRoot, job.Saves);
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
                checkError = e.Error;
                status.Text = "";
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
            status.Text = job.Textures > 0 ? "检查通过，已识别 " + job.Textures + " 张自定义贴图。" : "素材检查通过，可以重新生成。";
        }
        else if (job.Action == Work.Build)
        {
            product = job.Product;
            foreach (string key in job.Selection.Split(','))
                if (key != "none") frameworkState[Array.IndexOf(PackageJob.Keys, key)] = "ready";
            status.Text = "已生成 · 存档 " + job.Saves.Length + " 个 · PC Mod " + job.LocalMods.Length + " 个"
                + (job.Textures > 0 ? " · 保留贴图 " + job.Textures + " 张" : "");
            tips.SetToolTip(status, "已有存档和 Mod 不覆盖。新 Mod 在游戏「Mod 管理」中启用。成品仅供自用。");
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
        g.PixelOffsetMode = PixelOffsetMode.Half;
        if (box.Width < tile.Width || box.Height < tile.Height)
        {
            // Keep fine strokes when downscaling and sample the edges without a transparent fringe.
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using (var attributes = new System.Drawing.Imaging.ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(tile, box, 0, 0, tile.Width, tile.Height, GraphicsUnit.Pixel, attributes);
            }
            return;
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(tile, box, 0, 0, tile.Width, tile.Height, GraphicsUnit.Pixel);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (images == null || images.Count == 0) { base.OnPaintBackground(e); return; }
        Graphics g = e.Graphics;
        // Keep the title and update control on the wooden sign above the shorter panel header.
        PaintTile(g, images["farm"], Box(0, -8, 720, 510), Color.FromArgb(233, 188, 111));
        if (images["farm"] != null)
            g.DrawImage(images["farm"], Box(0, 502, 720, 138), 0, 231, 360, 69, GraphicsUnit.Pixel);
        if (images["farm"] == null)
            TextRenderer.DrawText(g, "StarDuo", action, Box(0, 28, 720, 38), Ink, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, "打包助手", heading, Box(250, 64, 74, 32), Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        PaintTile(g, images["panel"], Box(28, 110, 664, 504), Paper);
        if (credit.Visible) PaintTile(g, images["sprout"], Box(56, 558, 22, 22), Color.Transparent);
        PaintTile(g, images["folder"], Box(56, 231, 26, 26), Color.Transparent);
        PaintTile(g, images["chest"], Box(56, 279, 26, 26), Color.Transparent);
        using (var rule = new SolidBrush(Color.FromArgb(210, 140, 65)))
        using (var field = new SolidBrush(Field))
        {
            if (credit.Visible) g.FillRectangle(rule, Box(208, 557, 2, 24));
            foreach (int y in new[] { 214, 322, 496 })
                g.FillRectangle(rule, Box(56, y, 608, 2));
            foreach (int y in new[] { 224, 272 })
            {
                g.FillRectangle(rule, Box(184, y + 1, 372, 38));
                g.FillRectangle(field, Box(186, y + 3, 368, 34));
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

    // One focusable button owns the icon, label, count and arrow, including their gaps.
    private sealed class EntryButton : Button
    {
        internal Image Icon;
        internal string Value;
        private string warning;

        internal EntryButton()
        {
            FlatStyle = FlatStyle.Flat;
            BackColor = Paper;
            DoubleBuffered = true;
        }

        internal void SetSummary(string value, string issue)
        {
            Value = value;
            warning = issue;
            AccessibleName = Text + "，" + value + (issue.Length == 0 ? "" : "，" + issue);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var owner = (Packager)Parent;
            var g = e.Graphics;
            bool over = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            Color fill = !over ? Paper : Capture ? Color.FromArgb(255, 209, 125) : Field;
            g.Clear(fill);
            const TextFormatFlags format = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            bool notice = Value == null;
            int side = owner.Px(notice ? 20 : 25);
            PaintTile(g, Icon, new Rectangle(0, (Height - side) / 2, side, side), Color.Transparent);
            if (notice)
            {
                int start = Icon == null ? 0 : owner.Px(28);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(start, 0, Width - start, Height), ForeColor, format);
            }
            else
            {
                var ink = Enabled ? Ink : Color.FromArgb(140, 108, 78);
                TextRenderer.DrawText(g, Text, Font, owner.Box(34, 0, 94, 44), ink, format);
                TextRenderer.DrawText(g, Value, owner.body, owner.Box(128, 0, 300, 44), ink, format);
                if (warning.Length != 0)
                {
                    int w = Math.Max(owner.Px(80), TextRenderer.MeasureText(g, warning, owner.small).Width + owner.Px(12));
                    var badge = new Rectangle(owner.Px(572) - w, owner.Px(10), w, owner.Px(24));
                    using (var amber = new SolidBrush(Color.FromArgb(255, 207, 122))) g.FillRectangle(amber, badge);
                    TextRenderer.DrawText(g, warning, owner.small, badge, Color.SaddleBrown, format | TextFormatFlags.HorizontalCenter);
                }
                PaintTile(g, owner.images["next"], owner.Box(586, 14, 16, 16), Color.Transparent);
                if (this != owner.adjust)
                    using (var line = new Pen(Color.FromArgb(231, 183, 115), owner.Px(1)))
                        g.DrawLine(line, owner.Px(34), Height - 1, Width, Height - 1);
                if (!Enabled) using (var shade = new SolidBrush(Color.FromArgb(50, Paper))) g.FillRectangle(shade, ClientRectangle);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), Ink, fill);
        }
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
        internal bool Selected, IconOnly;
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
            if (IconOnly)
            {
                g.Clear(Paper);
                if (Glyph != null)
                {
                    int lift = over && !Capture ? 2 : 0;
                    PaintTile(g, Glyph, new Rectangle((Width - GlyphSize) / 2,
                        (Height - GlyphSize) / 2 + press - lift, GlyphSize, GlyphSize), Color.Transparent);
                }
                else TextRenderer.DrawText(g, Text, Font, ClientRectangle, Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), Ink, Paper);
                return;
            }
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
                int markSize = GlyphSize * 3 / 4;
                PaintTile(g, Mark, new Rectangle(Width - markSize - GlyphSize / 2, (Height - markSize) / 2 + press,
                    markSize, markSize), Color.Transparent);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -6, -6), ForeColor, Paper);
        }
    }
}
