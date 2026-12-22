// Windows 10 / 11, built with the inbox .NET Framework C# compiler.
// The offline kit's builder remains authoritative for all Steam and archive checks.
using System;
using System.ComponentModel;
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
        return File.Exists(Path.Combine(path, "Stardew Valley.dll"))
            && File.Exists(Path.Combine(path, "Content", "Maps", "Farm.xnb"));
    }

    // Windows argv uses backslashes before a closing quote as escapes.
    private static string Quote(string path)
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

        status(desktop ? "正在核对 Windows 离线工具…" : "正在核对 iOS 模板和游戏版本…");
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
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                if (line.StartsWith("Downloading ")) status("正在下载并校验前置 Mod…");
                else if (line.StartsWith("Checking the Steam game")) status("正在校验游戏文件并制作桌面版…");
                else if (line.StartsWith("Verified the iOS template")) status("正在准备游戏程序…");
                else if (line.StartsWith("Copying and checking")) status("正在复制并校验游戏资源…");
                else if (line.StartsWith("Building the offline")) status("正在生成百科、图标和存档支持…");
                else if (line.StartsWith("Writing the iPhone")) status("正在写入并校验完整 IPA…");
            }
            process.WaitForExit();
            string details = stderr.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0)
            {
                if (details.Length > 1400) details = details.Substring(details.Length - 1400);
                throw new IOException(Hint(details) + "\n\n退出码 " + process.ExitCode + "\n" + details);
            }
        }
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new IOException("打包器已退出，但找不到新生成的文件。\n" + output);
        return output;
    }
}

internal sealed class Packager : Form
{
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main()
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Packager());
    }

    private static readonly Color Ink = Color.FromArgb(87, 47, 36);
    private static readonly Color Paper = Color.FromArgb(255, 229, 173);
    private static readonly Color Field = Color.FromArgb(255, 246, 211);
    private readonly string kit = AppDomain.CurrentDomain.BaseDirectory;
    private readonly BackgroundWorker worker = new BackgroundWorker { WorkerReportsProgress = true };
    private readonly TextBox game = new TextBox(), target = new TextBox();
    private readonly Label status = new Label(), note = new Label(), version = new Label();
    private readonly LinkLabel reveal = new LinkLabel();
    private readonly ProgressBar progress = new ProgressBar();
    private readonly PixelButton ipa = new PixelButton(), windows = new PixelButton(), build = new PixelButton();
    private readonly System.Collections.Generic.Dictionary<string, Image> images =
        new System.Collections.Generic.Dictionary<string, Image>();
    private readonly PixelButton inspect = new PixelButton(), prepare = new PixelButton();
    private readonly Label environment = new Label(), detail = new Label(), selectionHint = new Label();
    private readonly ToolTip tips = new ToolTip();
    private readonly PixelCheck[] mods = { new PixelCheck(), new PixelCheck(), new PixelCheck() };
    private readonly string[] modTitles = {
        "Content Patcher 2.9.1", "SpaceCore 1.28.4", "Generic Mod Config Menu 1.16.0"
    };
    private readonly int systemBuild = PackageJob.SystemBuild();
    private string[] damaged = new string[0], frameworkState;
    private bool initialized, settingChecks, haveSelection;
    private string checkError;
    private enum Work { Check, Prepare, Build }
    private Work current;
    private readonly float scale;
    private readonly Font body, heading, action;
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
        action = new Font(Font.FontFamily, Px(18), FontStyle.Bold, GraphicsUnit.Pixel);

        foreach (string name in new[] { "farm", "panel", "tab-on", "tab-off", "folder", "chest",
                                       "phone", "monitor", "go", "wood", "check" })
        {
            images[name] = null;
            string file = Path.Combine(kit, "tools", "art", name + ".png");
            if (File.Exists(file))
            {
                try { using (var art = Image.FromFile(file)) images[name] = new Bitmap(art); }
                catch (Exception) { /* Text and solid-color controls work even with an incomplete art folder. */ }
            }
        }

        Put(ipa, "完整 IPA", 56, 171, 296, 46).Glyph = images["phone"];
        Put(windows, "Windows 桌面版", 368, 171, 296, 46).Glyph = images["monitor"];
        ipa.Click += (s, e) => SelectProduct(false);
        windows.Click += (s, e) => SelectProduct(true);
        Put(note, "", 56, 221, 608, 28).TextAlign = ContentAlignment.MiddleCenter;
        AddPath(game, "Steam 游戏文件夹", 288);
        AddPath(target, "保存到", 360);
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

        Put(new Label(), "前置 Mod", 56, 414, 120, 28).Font = heading;
        Put(selectionHint, "", 176, 414, 488, 28).TextAlign = ContentAlignment.MiddleRight;
        string[] labels = { "Content Patcher", "SpaceCore", "GMCM" };
        for (int i = 0; i < mods.Length; ++i)
        {
            var choice = Put(mods[i], labels[i], 56 + 206 * i, 445, 196, 36);
            choice.Mark = images["check"];
            choice.InkColor = Ink;
            choice.AccessibleName = modTitles[i];
            choice.CheckedChanged += (s, e) => {
                if (settingChecks) return;
                SaveSelection();
                ResetResult();
            };
        }

        Put(environment, "", 56, 495, 362, 28).Font = heading;
        Put(detail, "", 56, 522, 362, 25);
        Put(inspect, "重新检测", 426, 501, 110, 40).Skin = images["wood"];
        Put(prepare, "一键补齐", 546, 501, 118, 40).Skin = images["wood"];
        inspect.Font = prepare.Font = heading;
        inspect.Click += (s, e) => Begin(Work.Check);
        prepare.Click += (s, e) => Begin(Work.Prepare);
        tips.SetToolTip(inspect, "离线核对工具包及三个前置 Mod 的完整性。");

        Put(status, "", 56, 565, 396, 28).Font = heading;
        Put(version, "本地打包", 56, 595, 390, 26);
        Put(progress, "", 56, 604, 360, 10).Style = ProgressBarStyle.Marquee;
        Put(reveal, "打开所在文件夹", 56, 595, 172, 26).LinkColor = Color.FromArgb(30, 94, 49);
        reveal.LinkClicked += (sender, e) => Reveal();
        Put(build, "", 464, 567, 200, 52).Skin = images["go"];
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
        Put(new Label(), label, 92, y - 30, 560, 30).Font = heading;
        input.BorderStyle = BorderStyle.None;
        input.BackColor = Field;
        input.ForeColor = Ink;
        input.AccessibleName = label;
        Put(input, "", 69, y + 10, 474, 24);
        input.TextChanged += (sender, e) => ResetResult();
        var choose = Put(new PixelButton(), input == game ? "选择" : "更改", 568, y, 96, 40);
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
        note.Text = desktop ? "生成 Windows x64 压缩包，完整解压后打开 Stardew.exe。"
                            : "适用于 iPhone 和 iPad，自行签名后安装。";
        ResetResult();
        if (initialized) Begin(Work.Check);
    }

    private void ReadVersion()
    {
        try
        {
            Version v;
            if (Version.TryParse(File.ReadAllText(Path.Combine(kit, "VERSION")).Trim(), out v))
                version.Text = "StarDuo " + v + "    ·    本地打包";
        }
        catch (IOException) { /* Build reports incomplete kits with a recovery hint. */ }
        catch (UnauthorizedAccessException) { }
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
        status.Text = String.IsNullOrWhiteSpace(game.Text) ? "请选择或拖入 Steam 游戏文件夹。" : "同名文件会自动编号，保留已有成品。";
        UpdateControls();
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
        selectionHint.Text = missing > 0 ? "生成时仅联网补齐已勾选的缺失项" : "可选 · 勾选后随成品一起打包";
        string platform = systemBuild < 22000 ? "Windows 10 x64" : "Windows 11 x64";
        if (checkError != null)
        {
            environment.Text = "环境检测失败";
            detail.Text = checkError.Split('\n')[0];
            tips.SetToolTip(detail, checkError);
        }
        else if (damaged.Length != 0)
        {
            environment.Text = "工具包有 " + damaged.Length + " 项缺失或损坏";
            detail.Text = "点「一键补齐」选择原版工具包 ZIP";
            tips.SetToolTip(detail, String.Join("\n", damaged, 0, Math.Min(5, damaged.Length)));
        }
        else
        {
            environment.Text = platform + (busy && current == Work.Check ? "  ·  检测中…" : !ready
                ? "  ·  待检测" : missing > 0 ? "  ·  前置待补齐" : "  ·  环境就绪");
            detail.Text = !ready ? "检测工具包及前置缓存，无需联网" : missing > 0
                ? "已选 " + chosen + " 项前置，需下载 " + missing + " 项"
                : "已选 " + chosen + " 项前置，可离线生成";
            tips.SetToolTip(detail, "");
        }
        environment.ForeColor = ready && missing == 0 ? Color.FromArgb(35, 94, 43) : Ink;
        tips.SetToolTip(prepare, damaged.Length != 0 ? "从已下载的同版本 ZIP 恢复缺少或损坏的组件。"
            : "联网下载并校验已选缺件，保留其他已缓存的 Mod。");
        prepare.Enabled = !busy && (damaged.Length != 0 || missing > 0);
        build.Enabled = ready && !busy && game.Text.Trim().Length != 0 && target.Text.Trim().Length != 0;
        reveal.Visible = product != null && !busy;
        progress.Visible = busy;
        version.Visible = !busy && product == null;
        build.Text = busy ? current == Work.Check ? "正在检测…" : current == Work.Prepare ? "正在补齐…" : "正在打包…"
                          : product != null ? "再次生成" : desktop ? "生成桌面版" : "生成完整 IPA";
        build.Glyph = product == null ? null : images["check"];
        build.Invalidate();
    }

    private sealed class Request
    {
        internal Work Action;
        internal bool Desktop;
        internal string Game, Output, Selection, Archive;
        internal string[] Damaged, State;
        internal string Product;
    }

    private void Begin(Work action)
    {
        if (worker.IsBusy) return;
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
        current = action;
        checkError = null;
        product = null;
        status.Text = action == Work.Check ? "正在检测本机环境…" : action == Work.Prepare
            ? "正在检查所需组件…" : "正在检查文件夹…";
        worker.RunWorkerAsync(new Request {
            Action = action, Desktop = desktop, Game = game.Text,
            Output = target.Text, Selection = SelectedKeys(), Archive = archive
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
        if (job.Action == Work.Build)
        {
            job.Product = PackageJob.Build(kit, job.Game, job.Output, text => worker.ReportProgress(0, text),
                job.Desktop, job.Selection);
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
            else status.Text = "未完成，请检查提示后重试。";
            UpdateControls();
            if (current != Work.Check)
            {
                MessageBox.Show(this, e.Error.Message, current == Work.Build ? "打包未完成" : "补齐未完成",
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
        else if (job.Action == Work.Build)
        {
            product = job.Product;
            for (int i = 0; i < mods.Length; ++i)
                if (mods[i].Checked) frameworkState[i] = "ready";
            status.Text = "已生成  " + Path.GetFileName(product);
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
            status.Text = job.Action == Work.Prepare ? "已补齐并重新检测。" :
                String.IsNullOrWhiteSpace(game.Text) ? "请选择或拖入 Steam 游戏文件夹。" : "同名文件会自动编号，保留已有成品。";
        }
        UpdateControls();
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
        TextRenderer.DrawText(g, "打包助手", heading, Box(0, 85, 720, 32), Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        PaintTile(g, images["panel"], Box(28, 150, 664, 494), Paper);
        PaintTile(g, images["folder"], Box(56, 257, 32, 32), Color.Transparent);
        PaintTile(g, images["chest"], Box(56, 329, 32, 32), Color.Transparent);
        using (var rule = new SolidBrush(Color.FromArgb(210, 140, 65)))
        using (var frame = new SolidBrush(Ink))
        using (var field = new SolidBrush(Field))
        {
            foreach (int y in new[] { 252, 411, 490, 551 })
                g.FillRectangle(rule, Box(56, y, 608, 2));
            foreach (int y in new[] { 288, 360 })
            {
                g.FillRectangle(frame, Box(56, y, 500, 40));
                g.FillRectangle(rule, Box(58, y + 2, 496, 36));
                g.FillRectangle(field, Box(60, y + 5, 492, 31));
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
            int side = Height * 2 / 3, gap = Height / 4;
            var box = new Rectangle(gap, (Height - side) / 2, side, side);
            e.Graphics.Clear(Checked ? Color.FromArgb(255, 242, 180) : Field);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Checked ? ink : Color.FromArgb(192, 124, 67), ButtonBorderStyle.Solid);
            ControlPaint.DrawBorder(e.Graphics, box, ink, ButtonBorderStyle.Solid);
            if (Checked && Mark != null)
                PaintTile(e.Graphics, Mark, Rectangle.Inflate(box, -2, -2), Color.Transparent);
            else if (Checked)
                ControlPaint.DrawMenuGlyph(e.Graphics, box, MenuGlyph.Checkmark, ink, Field);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(box.Right + gap, 0, Width - box.Right - gap, Height),
                ink, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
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
            int side = Glyph == null ? 0 : GlyphSize;
            int textWidth = TextRenderer.MeasureText(Text, Font).Width;
            int left = (Width - textWidth - side) / 2;
            PaintTile(g, Glyph, new Rectangle(left, (Height - side) / 2 + press, side, side), Color.Transparent);
            var label = new Rectangle(left + side, press, textWidth, Height);
            TextRenderer.DrawText(g, Text, Font, label, ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter);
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
