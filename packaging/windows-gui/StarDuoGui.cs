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
            return "请换用 Windows 10 x64 兼容版离线工具包。";
        if (error.Contains("Steam") || error.Contains("Stardew Valley.dll"))
            return "请核对游戏版本，并在 Steam 中验证游戏文件完整性。";
        if (error.Contains("template") || error.Contains("checksum") || error.Contains("Offline tool"))
            return "请将同一版本的 Windows 离线工具包完整解压到新目录。";
        return "请检查工具包、可用磁盘空间和文件夹写入权限。";
    }

    internal static string Build(string kit, string gamePath, string targetPath, Action<string> status, bool desktop)
    {
        string toolset = Path.Combine(kit, "desktop");
        string script = Path.Combine(toolset, "pack.py");
        string program = desktop ? Path.Combine(toolset, "python", "python.exe")
                                 : Path.Combine(kit, "tools", "StarDuo.Builder.exe");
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
                if (line.StartsWith("Checking the Steam game")) status("正在校验游戏文件并制作桌面版…");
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

        // Keep a 720×600 logical canvas, including on small high-DPI laptops.
        var area = Screen.PrimaryScreen.WorkingArea;
        using (Graphics g = CreateGraphics())
            scale = Math.Min(g.DpiX / 96f, Math.Min((area.Width - 32) / 720f, (area.Height - 80) / 600f));
        ClientSize = new Size(Px(720), Px(600));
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
                try { images[name] = Image.FromFile(file); }
                catch (Exception) { /* Text and solid-color controls work even with an incomplete art folder. */ }
            }
        }

        Put(ipa, "完整 IPA", 56, 178, 296, 48).Glyph = images["phone"];
        Put(windows, "Windows 桌面版", 368, 178, 296, 48).Glyph = images["monitor"];
        ipa.Click += (s, e) => SelectProduct(false);
        windows.Click += (s, e) => SelectProduct(true);
        Put(note, "", 56, 232, 608, 30).TextAlign = ContentAlignment.MiddleCenter;
        AddPath(game, "Steam 游戏文件夹", 312);
        AddPath(target, "保存到", 404);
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

        Put(status, "", 56, 484, 396, 28).Font = heading;
        Put(version, "本地打包", 56, 514, 390, 26);
        try
        {
            Version v;
            if (Version.TryParse(File.ReadAllText(Path.Combine(kit, "VERSION")).Trim(), out v))
                version.Text = "StarDuo " + v + "    ·    本地打包";
        }
        catch (IOException) { /* Build reports incomplete kits with a recovery hint. */ }
        catch (UnauthorizedAccessException) { }
        Put(progress, "", 56, 523, 360, 10).Style = ProgressBarStyle.Marquee;
        Put(reveal, "打开所在文件夹", 56, 514, 172, 26).LinkColor = Color.FromArgb(30, 94, 49);
        reveal.LinkClicked += (sender, e) => Reveal();
        Put(build, "", 464, 486, 200, 52).Skin = images["go"];
        build.ForeColor = Color.White;
        build.Click += Begin;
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
                status.Text = "打包还在进行，请完成后再关闭窗口。";
            }
        };
        worker.DoWork += delegate(object sender, DoWorkEventArgs e) {
            var input = (Tuple<string, string, bool>)e.Argument;
            e.Result = PackageJob.Build(kit, input.Item1, input.Item2, text => worker.ReportProgress(0, text), input.Item3);
        };
        worker.ProgressChanged += (sender, e) => status.Text = (string)e.UserState;
        worker.RunWorkerCompleted += Finish;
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
        Put(new Label(), label, 102, y - 39, 555, 36).Font = heading;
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
    }

    private void ResetResult()
    {
        product = null;
        SetWorking(false);
        status.Text = String.IsNullOrWhiteSpace(game.Text) ? "请选择或拖入 Steam 游戏文件夹。" : "同名文件会自动编号，保留已有成品。";
    }

    private void SetWorking(bool busy)
    {
        foreach (Control control in Controls)
            if (control is TextBox || control is Button) control.Enabled = !busy;
        reveal.Visible = product != null;
        progress.Visible = busy;
        version.Visible = !busy && product == null;
        build.Text = busy ? "正在打包…" : product != null ? "再次生成" : desktop ? "生成桌面版" : "生成完整 IPA";
        build.Glyph = product == null ? null : images["check"];
        build.Invalidate();
    }

    private void Begin(object sender, EventArgs e)
    {
        if (worker.IsBusy) return;
        product = null;
        SetWorking(true);
        status.Text = "正在检查文件夹…";
        worker.RunWorkerAsync(Tuple.Create(game.Text, target.Text, desktop));
    }

    private void Finish(object sender, RunWorkerCompletedEventArgs e)
    {
        if (e.Error != null)
        {
            SetWorking(false);
            status.Text = "未完成，请检查提示后重试。";
            MessageBox.Show(this, e.Error.Message, "打包未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        product = (string)e.Result;
        status.Text = "已生成  " + Path.GetFileName(product);
        SetWorking(false);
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
        PaintTile(g, images["farm"], ClientRectangle, Color.FromArgb(233, 188, 111));
        if (images["farm"] == null)
            TextRenderer.DrawText(g, "StarDuo", action, Box(0, 48, 720, 38), Ink, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, "打包助手", heading, Box(0, 85, 720, 32), Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        PaintTile(g, images["panel"], Box(28, 150, 664, 424), Paper);
        PaintTile(g, images["folder"], Box(56, 272, 40, 40), Color.Transparent);
        PaintTile(g, images["chest"], Box(56, 364, 40, 40), Color.Transparent);
        using (var rule = new SolidBrush(Color.FromArgb(210, 140, 65)))
        using (var frame = new SolidBrush(Ink))
        using (var field = new SolidBrush(Field))
        {
            g.FillRectangle(rule, Box(56, 266, 608, 2));
            g.FillRectangle(rule, Box(56, 464, 608, 2));
            foreach (int y in new[] { 312, 404 })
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
            worker.Dispose();
            foreach (Image image in images.Values) if (image != null) image.Dispose();
            if (body != null) body.Dispose();
            if (heading != null) heading.Dispose();
            if (action != null) action.Dispose();
        }
        base.Dispose(disposing);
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
