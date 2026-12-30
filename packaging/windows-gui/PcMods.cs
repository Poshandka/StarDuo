// Same scanner and archive format as the Mac assistant. No Mod code runs here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Forms;

[DataContract]
internal sealed class PcMod
{
    [DataMember] public string key { get; set; }
    [DataMember] public string id { get; set; }
    [DataMember] public string name { get; set; }
    [DataMember] public string version { get; set; }
    [DataMember] public string path { get; set; }
    [DataMember] public string note { get; set; }
    [DataMember] public bool blocked { get; set; }
    [DataMember] public bool config { get; set; }
    [DataMember] public string[] needs { get; set; }
}

internal static class PcMods
{
    internal static string Call(string kit, string action, string input, bool desktop, string keys,
        string work = null, string[] choices = null)
    {
        var tool = Path.Combine(kit, "desktop", "python", "python.exe");
        var script = Path.Combine(kit, "tools", "pc_mods.py");
        if (!File.Exists(tool) || !File.Exists(script))
            throw new IOException("请完整解压包含 PC Mod 扫描工具的新版助手。");
        var args = "-I -B -X utf8 " + PackageJob.Quote(script) + " " + action + " " +
            PackageJob.Quote(input) + (desktop ? " windows " : " ipa ") + keys;
        if (work != null) args += " " + PackageJob.Quote(work);
        if (action == "attach" && choices != null) args += " --verify-selected";
        var start = new ProcessStartInfo(tool, args) {
            WorkingDirectory = kit, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using (var process = Process.Start(start))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using (var inputStream = process.StandardInput.BaseStream)
                if (choices != null) new DataContractJsonSerializer(typeof(string[])).WriteObject(inputStream, choices);
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException(error.Result.Trim());
            return stdout.Result;
        }
    }

    internal static PcMod[] Scan(string kit, string game, bool desktop, string keys)
    {
        if (String.IsNullOrWhiteSpace(game)) return new PcMod[0];
        var root = Path.Combine(PackageJob.Folder(game), "Mods");
        if (!PackageJob.HasGame(Path.GetDirectoryName(root))) return new PcMod[0];
        var json = Call(kit, "scan", root, desktop, keys);
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return (PcMod[])new DataContractJsonSerializer(typeof(PcMod[])).ReadObject(input);
    }

    internal static void Reconcile(PcMod[] previous, PcMod[] rows, HashSet<string> picked,
        Dictionary<string, string> unavailable)
    {
        var valid = new HashSet<string>(rows.Where(r => !r.blocked).Select(r => r.key));
        foreach (var row in previous)
            if (picked.Contains(row.key) && !valid.Contains(row.key)) unavailable[row.key] = row.id;
        picked.IntersectWith(valid);
        foreach (var key in unavailable.Keys.Where(valid.Contains).ToArray())
        {
            picked.Add(key);
            unavailable.Remove(key);
        }
        foreach (var row in rows.Where(r => !r.blocked && picked.Contains(r.key)))
            picked.UnionWith(row.needs);
    }

    internal static string Build(string kit, string game, string folder, Action<string> status, bool desktop,
        string keys, string[] choices, bool customContent = false)
    {
        if (choices.Length == 0) return PackageJob.Build(kit, game, folder, status, desktop, keys, customContent);
        var root = PackageJob.Folder(game);
        if (String.IsNullOrWhiteSpace(folder)) throw new IOException("请选择保存位置。");
        var target = Path.GetFullPath(folder.Trim().Trim('"'));
        var stage = Path.Combine(target, ".StarDuo-" + Guid.NewGuid().ToString("N"));
        foreach (var protect in new[] { root, Path.Combine(kit, "desktop") })
            if (stage.StartsWith(protect.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在游戏和工具目录之外保存成品。");
        var mods = Path.Combine(stage, "selected");
        Directory.CreateDirectory(stage);
        try
        {
            status("正在核验所选 Mod 与前置…");
            Call(kit, "stage", Path.Combine(root, "Mods"), desktop, keys, mods, choices);
            var temp = PackageJob.Build(kit, game, stage, status, desktop, keys, customContent);
            status("正在写入并核对 " + choices.Length + " 个 Mod…");
            Call(kit, "attach", temp, desktop, keys, mods, choices);
            var dest = PackageJob.NextOutput(target, File.ReadAllText(Path.Combine(kit, "VERSION")).Trim(), desktop);
            File.Move(temp, dest); // Same-volume, no overwrite. Never edit an existing product.
            return dest;
        }
        finally
        {
            try { Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

internal sealed partial class Packager
{
    private readonly PixelButton pcButton = new PixelButton();
    private PcMod[] localRows = new PcMod[0];
    private HashSet<string> picked = new HashSet<string>();
    // Keep the original fingerprint through a transient failed rescan. An
    // updated manifest needs fresh consent, even if the ID is unchanged.
    private readonly Dictionary<string, string> unavailable = new Dictionary<string, string>();
    private string scanFailure = "";
    private int modGeneration;
    private bool modScanning;

    private void SetPcButton()
    {
        pcButton.Text = modScanning ? "正在扫描…" : scanFailure.Length > 0 || unavailable.Count > 0 ? "PC Mod · 检查" :
            "PC Mod  " + picked.Count + "/" + localRows.Length;
        pcButton.Enabled = !worker.IsBusy && !modScanning && frameworkState != null && damaged.Length == 0;
        tips.SetToolTip(pcButton, "选择游戏目录 Mods 中的 ZIP 或文件夹，查看兼容性与配置");
    }

    private async void ScanMods(bool changedFolder)
    {
        int token = ++modGeneration;
        if (changedFolder) { unavailable.Clear(); picked.Clear(); localRows = new PcMod[0]; }
        if (!initialized || worker.IsBusy || frameworkState == null || damaged.Length != 0)
        {
            modScanning = false;
            return;
        }
        string path = game.Text, keys = SelectedKeys();
        bool win = desktop;
        modScanning = true;
        scanFailure = "";
        UpdateControls();
        try
        {
            await System.Threading.Tasks.Task.Delay(255);
            if (token != modGeneration || IsDisposed) return;
            var rows = await System.Threading.Tasks.Task.Run(() => PcMods.Scan(kit, path, win, keys));
            if (token != modGeneration || IsDisposed) return;
            PcMods.Reconcile(localRows, rows, picked, unavailable);
            localRows = rows;
            if (unavailable.Count > 0) status.Text = "有 " + unavailable.Count + " 项无法带入，请点 PC Mod 复核。";
        }
        catch (Exception ex)
        {
            if (token == modGeneration) { scanFailure = ex.Message; PcMods.Reconcile(localRows, new PcMod[0], picked, unavailable); localRows = new PcMod[0]; }
        }
        finally
        {
            if (token == modGeneration && !IsDisposed) { modScanning = false; UpdateControls(); }
        }
    }

    private string UnavailableMessage()
    {
        return "此前选中的 " + unavailable.Count + " 项已变化、缺失或不可用：" +
            String.Join("、", unavailable.Values.Take(6)) + (unavailable.Count > 6 ? "…" : "") +
            "。请检查版本和前置，可修复后重新扫描。";
    }

    private void ChoosePcMods()
    {
        var chosen = new HashSet<string>(picked);
        using (var dialog = new Form {
            Text = "电脑上的 Mod", BackColor = Paper, ForeColor = Ink, Font = body,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.None, ClientSize = new System.Drawing.Size(Px(704), Px(528))
        })
        {
            var title = new Label { Bounds = Box(20, 12, 664, 34), Font = heading };
            var search = new TextBox { Bounds = Box(68, 55, 237, 30), AccessibleName = "搜索 Mod" };
            var list = new ListView { Bounds = Box(20, 96, 664, 256), CheckBoxes = true,
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                BackColor = Field, ForeColor = Ink, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            list.Columns.Add("名称", Px(216)); list.Columns.Add("版本", Px(80));
            list.Columns.Add("配置", Px(54)); list.Columns.Add("检查结果", Px(286));
            var detail = new TextBox { Bounds = Box(22, 360, 660, 53), ReadOnly = true, Multiline = true,
                ScrollBars = ScrollBars.Vertical, BackColor = Paper, ForeColor = Ink, BorderStyle = BorderStyle.None };
            var hint = new Label { Bounds = Box(20, 416, 670, 46),
                Text = "自动勾选必需前置。静态检查不能保证运行。配置随新 Mod 导入，已有同 ID 不覆盖。\r\n安装后在游戏「Mod 管理」中启用。成品可能含个人配置，请勿公开。" };
            var all = new Button { Text = "全选可用", Bounds = Box(318, 48, 112, 37) };
            var none = new Button { Text = "清空", Bounds = Box(438, 48, 92, 37) };
            var again = new Button { Text = "重新扫描", Bounds = Box(544, 48, 140, 37), DialogResult = DialogResult.Retry };
            var cancel = new Button { Text = "取消", Bounds = Box(428, 472, 112, 38), DialogResult = DialogResult.Cancel };
            var done = new Button { Text = "确定", Bounds = Box(552, 472, 132, 38), DialogResult = DialogResult.OK };
            dialog.Controls.AddRange(new Control[] { title, new Label { Text = "搜索", Bounds = Box(20, 55, 48, 30) },
                search, list, detail, hint, all, none, again, cancel, done });
            dialog.CancelButton = cancel;
            bool rendering = false;
            Action count = () => title.Text = "PC Mod    已选 " + chosen.Count + " / " + localRows.Length +
                "      需处理 " + localRows.Count(r => r.blocked) + " 项";
            Action render = () => {
                rendering = true;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var row in localRows)
                {
                    var info = row.id + "  ·  " + row.path + "\r\n" + row.note;
                    if ((row.name + " " + info).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var item = new ListViewItem(new[] { row.name, row.version, row.config ? "有" : "—",
                        (row.blocked ? "需处理 · " : "") + row.note }) {
                        Tag = row, ToolTipText = info, Checked = !row.blocked && chosen.Contains(row.key),
                        ForeColor = row.blocked ? System.Drawing.Color.DarkRed : Ink };
                    list.Items.Add(item);
                }
                detail.Text = scanFailure.Length > 0 ? scanFailure : unavailable.Count > 0 ? UnavailableMessage() : localRows.Length == 0 ?
                    "请将 Mod 的 ZIP 或解压文件夹放进游戏目录的 Mods 文件夹，再点重新扫描。" :
                    "点选一行可查看路径和检查原因。";
                list.EndUpdate();
                rendering = false;
                count();
            };
            list.SelectedIndexChanged += (s, e) => {
                if (list.SelectedItems.Count > 0) detail.Text = list.SelectedItems[0].ToolTipText;
            };
            list.ItemCheck += (s, e) => {
                if (rendering) return;
                var row = (PcMod)list.Items[e.Index].Tag;
                detail.Text = list.Items[e.Index].ToolTipText;
                if (row.blocked) { e.NewValue = CheckState.Unchecked; return; }
                if (e.NewValue == CheckState.Checked) { chosen.Add(row.key); chosen.UnionWith(row.needs); }
                else
                {
                    chosen.Remove(row.key);
                    foreach (var r in localRows) if (r.needs.Contains(row.key)) chosen.Remove(r.key);
                }
                rendering = true;
                foreach (ListViewItem item in list.Items)
                    if (item.Index != e.Index) item.Checked = chosen.Contains(((PcMod)item.Tag).key);
                rendering = false;
                count();
            };
            all.Click += (s, e) => { chosen = new HashSet<string>(localRows.Where(r => !r.blocked).Select(r => r.key)); render(); };
            none.Click += (s, e) => { chosen.Clear(); render(); };
            search.TextChanged += (s, e) => render();
            render();
            var result = dialog.ShowDialog(this);
            if (result == DialogResult.Retry)
            {
                picked = chosen;
                ResetResult();
                ScanMods(false);
            }
            if (result == DialogResult.OK)
            {
                if (unavailable.Count > 0 && MessageBox.Show(this,
                    UnavailableMessage() + "\r\n\r\n确定仅保留当前选择的 " + chosen.Count + " 项？",
                    "确认 PC Mod 清单", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes) return;
                unavailable.Clear();
                picked = chosen;
                ResetResult();
            }
        }
    }
}
