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
    [DataMember] public string review { get; set; }
    [DataMember] public bool blocked { get; set; }
    [DataMember] public bool skipped { get; set; }
    [DataMember] public bool waiting { get; set; }
    [DataMember] public bool retry { get; set; }
    [DataMember] public bool config { get; set; }
    [DataMember] public string[] frameworks { get; set; }
    [DataMember] public string[] needs { get; set; }
}

[DataContract]
internal sealed class PcIssue
{
    [DataMember] public string review { get; set; }
    [DataMember] public string kind { get; set; }
    [DataMember] public string title { get; set; }
    [DataMember] public string detail { get; set; }
    [DataMember] public int nexus { get; set; }
    public string Label { get { return kind == "missing" ? "缺少前置" : kind == "skip" ? "自动跳过" :
        kind == "review" ? "疑似示例" : kind == "bundle" ? "已自动拆分" : "需检查"; } }
}

[DataContract]
internal sealed class PcInventory
{
    internal bool gameFound;
    [DataMember] public PcMod[] mods { get; set; }
    [DataMember] public PcIssue[] issues { get; set; }
}

internal static class PcMods
{
    internal static string Call(string kit, string action, string input, bool desktop, string keys,
        string work = null, string[] choices = null, bool saves = false)
    {
        var tool = Path.Combine(kit, "desktop", "python", "python.exe");
        var script = Path.Combine(kit, "tools", saves ? "pc_saves.py" : "pc_mods.py");
        if (!File.Exists(tool) || !File.Exists(script))
            throw new IOException("请完整解压包含存档和 PC Mod 扫描工具的新版助手。");
        var args = "-I -B -X utf8 " + PackageJob.Quote(script) + " " + action + " " +
            PackageJob.Quote(input) + (desktop ? " windows " : " ipa ") + keys;
        if (work != null) args += " " + PackageJob.Quote(work);
        if (action == "inventory" && choices != null) args += " --confirmed";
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

    internal static PcInventory Inventory(string kit, string game, bool desktop, string keys, string[] approvals)
    {
        if (String.IsNullOrWhiteSpace(game) || !PackageJob.HasGame(PackageJob.Folder(game)))
            return new PcInventory { mods = new PcMod[0], issues = new PcIssue[0] };
        var json = Call(kit, "inventory", Path.Combine(PackageJob.Folder(game), "Mods"), desktop, keys, choices: approvals);
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
        {
            var inventory = (PcInventory)new DataContractJsonSerializer(typeof(PcInventory)).ReadObject(input);
            inventory.gameFound = true;
            return inventory;
        }
    }

    internal static PcMod[] ScanSaves(string kit, string game, bool desktop, string keys, string saves)
    {
        if (String.IsNullOrWhiteSpace(game) || !PackageJob.HasGame(PackageJob.Folder(game))) return new PcMod[0];
        var json = Call(kit, "scan", saves, desktop, keys, saves: true);
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return (PcMod[])new DataContractJsonSerializer(typeof(PcMod[])).ReadObject(input);
    }

    internal static void RestoreDependencies(PcMod[] previous, PcMod[] rows, HashSet<string> picked,
        HashSet<string> deselected)
    {
        var pending = new HashSet<string>(previous.Where(r => r.retry).Select(r => r.key));
        var excluded = new HashSet<string>(previous.Where(r => !r.blocked && !picked.Contains(r.key)).Select(r => r.key));
        excluded.UnionWith(deselected);
        foreach (var row in rows.Where(r => !r.blocked && pending.Contains(r.key)
            && !excluded.Contains(r.key) && !excluded.Overlaps(r.needs)))
        {
            picked.Add(row.key);
            picked.UnionWith(row.needs);
        }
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
        string keys, string[] choices, string saveRoot, string[] saves)
    {
        var root = PackageJob.Folder(game);
        if (String.IsNullOrWhiteSpace(folder)) throw new IOException("请选择保存位置。");
        var target = Path.GetFullPath(folder.Trim().Trim('"'));
        var stage = Path.Combine(target, ".StarDuo-" + Guid.NewGuid().ToString("N"));
        foreach (var protect in new[] { root, Path.Combine(kit, "desktop"), saveRoot })
            if (stage.StartsWith(protect.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在游戏、存档和工具目录之外保存成品。");
        if (choices.Length == 0 && saves.Length == 0)
            return PackageJob.Build(kit, game, folder, status, desktop, keys);
        var mods = Path.Combine(stage, "selected");
        var farms = Path.Combine(stage, "farms");
        Directory.CreateDirectory(stage);
        try
        {
            if (saves.Length != 0)
            {
                status("正在核对所选存档…");
                Call(kit, "stage", saveRoot, desktop, keys, farms, saves, true);
            }
            if (choices.Length != 0)
            {
                status("正在核验所选 Mod 与前置…");
                Call(kit, "stage", Path.Combine(root, "Mods"), desktop, keys, mods, choices);
            }
            var temp = PackageJob.Build(kit, game, stage, status, desktop, keys);
            if (choices.Length != 0)
            {
                status("正在写入并核对 " + choices.Length + " 个 Mod…");
                Call(kit, "attach", temp, desktop, keys, mods, choices);
            }
            if (saves.Length != 0)
            {
                status("正在写入并核对 " + saves.Length + " 个存档…");
                Call(kit, "attach", temp, desktop, keys, farms, saves, true);
            }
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
    private readonly PixelButton saveButton = new PixelButton();
    private string saveRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StardewValley", "Saves");
    private PcMod[] farms = new PcMod[0];
    private HashSet<string> saveSelection = new HashSet<string>();
    private readonly Dictionary<string, string> missingFarms = new Dictionary<string, string>();
    private bool allMods = true, allSaves = true;
    private bool Scanned { get { return !modScanning && unavailable.Count == 0 && missingFarms.Count == 0 && scanFailure.Length == 0; } }

    private readonly PixelButton pcButton = new PixelButton();
    private PcMod[] localRows = new PcMod[0];
    private PcIssue[] issues = new PcIssue[0];
    private HashSet<string> picked = new HashSet<string>();
    private readonly HashSet<string> deselectedMods = new HashSet<string>();
    // Keep the original fingerprint through a transient failed rescan. An
    // updated manifest needs fresh consent, even if the ID is unchanged.
    private readonly Dictionary<string, string> unavailable = new Dictionary<string, string>();
    private string scanFailure = "";
    private int modGeneration;
    private bool modScanning, gameFound;

    private void SetPcButton()
    {
        bool checking = modScanning || (worker.IsBusy && current == Work.Check);
        string pending = checking ? "正在检查…" : scanFailure.Length > 0 ? "扫描失败，请重新扫描" :
            !gameFound ? "等待选择游戏目录" : "";
        modCount.Text = pending.Length != 0 ? pending : "已选 " + picked.Count + " 个";
        saveCount.Text = pending.Length != 0 ? pending : "已选 " + saveSelection.Count + " 个";
        int blocked = localRows.Count(r => r.blocked && !r.skipped);
        modWarning.Text = pending.Length != 0 ? "" : unavailable.Count > 0 ? "请复核选择" :
            blocked == 0 ? "" : blocked + " 个需处理";
        saveWarning.Text = pending.Length == 0 && (missingFarms.Count > 0 || farms.Any(r => r.blocked)) ? "有存档需检查" : "";
        tips.SetToolTip(saveButton, "默认带入完整的过夜存档，已有进度不覆盖。可更改 Saves 目录。");
        saveButton.Enabled = pcButton.Enabled = (gameFound || scanFailure.Length > 0) && !worker.IsBusy && !modScanning && frameworkState != null && damaged.Length == 0;
        tips.SetToolTip(pcButton, "选择游戏目录 Mods 中的 ZIP 或文件夹，查看兼容性与配置");
    }

    private async void ScanMods(bool changedFolder, bool afterRepair = false, bool restore = false)
    {
        int token = ++modGeneration;
        if (changedFolder) { gameFound = false; allMods = true; unavailable.Clear(); picked.Clear(); deselectedMods.Clear(); localRows = new PcMod[0]; issues = new PcIssue[0]; }
        if (!initialized || worker.IsBusy || frameworkState == null || damaged.Length != 0)
        {
            modScanning = false;
            return;
        }
        string path = game.Text, keys = automaticFrameworks ? "auto" : SelectedKeys(), saves = saveRoot;
        bool win = desktop;
        modScanning = true;
        scanFailure = "";
        UpdateControls();
        try
        {
            await System.Threading.Tasks.Task.Delay(255);
            if (token != modGeneration || IsDisposed) return;
            var approvals = picked.Where(k => k.Contains(":")).ToArray();
            var inventory = await System.Threading.Tasks.Task.Run(() => PcMods.Inventory(kit, path, win, keys, approvals));
            if (token != modGeneration || IsDisposed) return;
            var rows = inventory.mods;
            var slots = await System.Threading.Tasks.Task.Run(() => PcMods.ScanSaves(kit, path, win, keys, saves));
            if (token != modGeneration || IsDisposed) return;
            PcMods.Reconcile(localRows, rows, picked, unavailable);
            gameFound = inventory.gameFound;
            if (afterRepair || restore) PcMods.RestoreDependencies(localRows, rows, picked, deselectedMods);
            PcMods.Reconcile(farms, slots, saveSelection, missingFarms);
            localRows = rows;
            issues = inventory.issues;
            farms = slots;
            if (allMods) picked.UnionWith(rows.Where(r => !r.blocked).Select(r => r.key));
            if (allSaves) saveSelection.UnionWith(slots.Where(r => !r.blocked).Select(r => r.key));
            if (unavailable.Count + missingFarms.Count > 0)
                status.Text = "此前选择有变化，请检查存档和 PC Mod。";
        }
        catch (Exception ex)
        {
            if (token == modGeneration)
            {
                scanFailure = ex.Message;
                status.Text = "无法扫描存档或 Mod，请检查目录权限后重新扫描。";
            }
        }
        finally
        {
            if (token == modGeneration && !IsDisposed) { modScanning = false; UpdateControls(); }
        }
        if (afterRepair && token == modGeneration && !IsDisposed && scanFailure.Length == 0)
            ChooseLocal(false, issues.Length > 0);
    }

    private string UnavailableMessage(Dictionary<string, string> unavailable)
    {
        return "此前选中的 " + unavailable.Count + " 项已变化、缺失或不可用：" +
            String.Join("、", unavailable.Values.Take(6)) + (unavailable.Count > 6 ? "…" : "") +
            "。请检查版本和前置，可修复后重新扫描。";
    }

    private void ApplyMods(HashSet<string> chosen)
    {
        deselectedMods.UnionWith(localRows.Where(r => !r.blocked).Select(r => r.key));
        deselectedMods.ExceptWith(chosen);
        picked = chosen;
        allMods = false;
    }

    private void ChooseLocal(bool saves, bool assisting = false)
    {
        var rows = saves ? farms : localRows;
        var missing = saves ? missingFarms : unavailable;
        var chosen = new HashSet<string>(saves ? saveSelection : picked);
        using (var dialog = new Form {
            Text = saves ? "随包带入存档" : "Mod 管理", BackColor = Paper, ForeColor = Ink, Font = body,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.None, ClientSize = new System.Drawing.Size(Px(704), Px(528))
        })
        {
            var title = new Label { Bounds = Box(20, 12, 664, 34), Font = heading };
            var searchLabel = new Label { Text = "搜索", Bounds = Box(20, 55, 48, 30) };
            var search = new TextBox { Bounds = Box(68, 55, 237, 30), AccessibleName = saves ? "搜索存档" : "搜索 Mod" };
            var list = new ListView { Bounds = Box(20, saves ? 96 : 136, 664, saves ? 256 : 216), CheckBoxes = true,
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                BackColor = Field, ForeColor = Ink, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            list.Columns.Add("名称", Px(saves ? 216 : 354));
            list.Columns.Add("版本", Px(saves ? 80 : 122));
            if (saves) list.Columns.Add("附加", Px(54));
            list.Columns.Add(saves ? "检查结果" : "状态", Px(saves ? 286 : 156));
            var detail = new TextBox { Bounds = Box(22, 360, 660, 53), ReadOnly = true, Multiline = true,
                ScrollBars = ScrollBars.Vertical, BackColor = Paper, ForeColor = Ink, BorderStyle = BorderStyle.None };
            var hint = new Label { Bounds = Box(20, 416, 670, 46),
                Text = saves ? "默认带入全部完整的过夜存档，启动时只导入本机没有的农场，已有进度不覆盖。\r\n成品含个人存档，请勿分发。"
                        : "自动勾选必需前置。已有配置不覆盖。请在游戏「Mod 管理」中启用并验证。" };
            var all = new Button { Text = "全选可用", Bounds = Box(318, 48, 112, 37) };
            var none = new Button { Text = "清空", Bounds = Box(438, 48, 92, 37) };
            var again = new Button { Text = "重新扫描", Bounds = Box(544, 48, 140, 37), DialogResult = DialogResult.Retry };
            var cancel = new Button { Text = "取消", Bounds = Box(428, 472, 112, 38), DialogResult = DialogResult.Cancel };
            var done = new Button { Text = "确定", Bounds = Box(552, 472, 132, 38), DialogResult = DialogResult.OK };
            dialog.Controls.AddRange(new Control[] { title, searchLabel,
                search, list, detail, hint, all, none, again, cancel, done });
            if (saves)
            {
                var browse = new Button { Text = "更改存档目录", Bounds = Box(20, 472, 148, 38) };
                browse.Click += (sender, e) => {
                    using (var picker = new FolderBrowserDialog { Description = "选择包含各角色文件夹的 Saves 目录",
                        SelectedPath = saveRoot, ShowNewFolderButton = false })
                    {
                        if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                        saveRoot = Path.GetFullPath(picker.SelectedPath);
                        allSaves = true;
                        saveSelection.Clear();
                        missingFarms.Clear();
                        farms = new PcMod[0];
                        dialog.DialogResult = DialogResult.Retry;
                    }
                };
                dialog.Controls.Add(browse);
            }
            dialog.CancelButton = cancel;
            done.Enabled = scanFailure.Length == 0;
            bool rendering = false;
            bool recordsOnly = !saves && scanFailure.Length == 0 && missing.Count == 0 && issues.Length > 0 &&
                issues.All(i => i.kind == "bundle" || i.kind == "skip");
            int reviews = issues.Count(i => i.kind == "review");
            int pending = rows.Count(r => r.blocked && !r.skipped);
            int filter = 0;
            var filters = new Button[saves ? 0 : 3];
            for (int i = 0; i < filters.Length; i++)
            {
                filters[i] = new Button { Bounds = Box(20 + i * 222, 94, 220, 33),
                    FlatStyle = FlatStyle.Flat, TabStop = true };
                filters[i].FlatAppearance.BorderColor = System.Drawing.Color.Peru;
                dialog.Controls.Add(filters[i]);
            }
            Action count = () => {
                title.Text = (saves ? "存档" : assisting ? (recordsOnly ? "处理记录" : "处理结果") : "Mod 管理") +
                    "    已选 " + chosen.Count + " 个" + (pending > 0 ? "    需处理 " + pending + " 个" : "");
                if (saves) return;
                filters[0].Text = "全部 " + rows.Count(r => !r.skipped);
                filters[1].Text = "已选择 " + chosen.Count;
                filters[2].Text = "需处理 " + pending;
                for (int i = 0; i < filters.Length; i++)
                {
                    filters[i].BackColor = i == filter ? System.Drawing.Color.FromArgb(255, 201, 99) : Field;
                    filters[i].Font = i == filter ? heading : body;
                }
            };
            Action render = () => {
                rendering = true;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var row in rows)
                {
                    if (row.skipped || (filter == 1 && !chosen.Contains(row.key)) || (filter == 2 && !row.blocked)) continue;
                    var info = row.id + "  ·  " + row.path + "\r\n" + row.note;
                    if (!saves && row.config) info += " · 含配置";
                    if (row.frameworks != null)
                        info += " · 自动匹配 " + String.Join("、", frameworkNames.Where((n, i) => row.frameworks.Contains(PackageJob.Keys[i])));
                    if ((row.name + " " + info).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string state = row.review != null || row.waiting ? "待确认" : row.retry ? "缺少前置" : row.blocked ? "需检查" : "";
                    var item = new ListViewItem(saves ?
                        new[] { row.name, row.version, row.config ? "有" : "—", row.note } :
                        new[] { row.name, row.version, state }) {
                        Tag = row, ToolTipText = info, Checked = !row.blocked && chosen.Contains(row.key),
                        ForeColor = row.skipped ? System.Drawing.Color.DimGray : row.retry ?
                            System.Drawing.Color.SaddleBrown : row.blocked ? System.Drawing.Color.DarkRed : Ink };
                    list.Items.Add(item);
                }
                detail.Text = scanFailure.Length > 0 ? scanFailure : missing.Count > 0 ? UnavailableMessage(missing) : saves ? saveRoot + (rows.Length == 0 ? "\r\n未找到过夜存档，请选择包含角色文件夹的 Saves 目录。" : "") : rows.All(r => r.skipped) ?
                    "请将 Mod 的 ZIP 或解压文件夹放进游戏目录的 Mods 文件夹，再点重新扫描。" :
                    list.Items.Count == 0 ? (filter == 2 && pending == 0 ? "没有需要处理的 Mod。" : "没有匹配项。") :
                    "点选一行可查看路径、配置和检查结果。";
                list.EndUpdate();
                rendering = false;
                count();
            };
            for (int i = 0; i < filters.Length; i++)
            {
                int index = i;
                filters[i].Click += (s, e) => { filter = index; render(); };
            }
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
                    foreach (var r in rows) if (r.needs.Contains(row.key)) chosen.Remove(r.key);
                }
                rendering = true;
                foreach (ListViewItem item in list.Items)
                    if (item.Index != e.Index) item.Checked = chosen.Contains(((PcMod)item.Tag).key);
                rendering = false;
                count();
                if (filter == 1)
                    list.BeginInvoke(new Action(() => { if (!dialog.IsDisposed && !list.IsDisposed) render(); }));
            };
            all.Click += (s, e) => { chosen = new HashSet<string>(rows.Where(r => !r.blocked).Select(r => r.key)); render(); };
            none.Click += (s, e) => { chosen.Clear(); render(); };
            search.TextChanged += (s, e) => render();
            if (!saves && issues.Length > 0)
            {
                var assist = new Button { Text = "一键处理", Bounds = Box(20, 472, 127, 38), Enabled = scanFailure.Length == 0 };
                var download = new Button { Text = "前往下载 ↗", Bounds = Box(403, 48, 130, 37), Visible = false };
                var confirm = new Button { Text = "确认跳过示例", Bounds = Box(379, 48, 154, 37), Visible = false };
                var summary = new Label { Text = "已保留原有勾选，未修改电脑文件。", Bounds = Box(20, 55, 376, 30) };
                var report = new ListView { Bounds = Box(20, 96, 664, 200), View = View.Details,
                    FullRowSelect = true, MultiSelect = false, HideSelection = false, BackColor = Field, ForeColor = Ink,
                    ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
                report.Columns.Add("处理结果", Px(122));
                report.Columns.Add("名称或原因", Px(508));
                foreach (var issue in issues)
                {
                    report.Items.Add(new ListViewItem(new[] { issue.Label, issue.title }) {
                        Tag = issue, ToolTipText = issue.detail, ForeColor = issue.kind == "error" ?
                            System.Drawing.Color.DarkRed : issue.kind == "bundle" ? System.Drawing.Color.DarkGreen : Ink });
                }
                dialog.Controls.AddRange(new Control[] { assist, download, confirm, summary, report });
                var originalHint = hint.Text;
                Func<PcIssue> current = () => report.SelectedItems.Count == 0 ? null : (PcIssue)report.SelectedItems[0].Tag;
                Action showIssue = () => {
                    var issue = current();
                    download.Visible = assisting && issue != null && issue.nexus > 0;
                    confirm.Visible = assisting && issue != null && issue.kind == "review" && issue.review != null;
                    detail.Text = issue == null ? "没有待处理问题。" : issue.detail.Replace("\n", "\r\n");
                };
                report.SelectedIndexChanged += (s, e) => { if (assisting) showIssue(); };
                confirm.Click += (s, e) => {
                    var issue = current();
                    if (!assisting || issue == null || issue.kind != "review" || issue.review == null ||
                        !rows.Any(r => r.blocked && r.review == issue.review)) return;
                    chosen.Add(issue.review);
                    dialog.DialogResult = DialogResult.Retry;
                };
                download.Click += (s, e) => {
                    var issue = current();
                    if (issue == null || issue.nexus <= 0) return;
                    var page = "https://www.nexusmods.com/stardewvalley/mods/" + issue.nexus + "?tab=files";
                    try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
                    catch (Exception) { detail.Text = "请用浏览器打开 " + page; }
                };
                Action showMode = () => {
                    searchLabel.Visible = search.Visible = all.Visible = none.Visible = list.Visible = !assisting;
                    foreach (var button in filters) button.Visible = !assisting;
                    summary.Visible = report.Visible = assisting;
                    detail.Bounds = assisting ? Box(22, 305, 660, 105) : Box(22, 360, 660, 53);
                    assist.Text = assisting ? "返回列表" : recordsOnly ? "处理记录" : "一键处理";
                    again.Visible = !assisting || !recordsOnly;
                    again.Text = assisting ? "补齐后重扫" : "重新扫描";
                    done.Text = assisting && !recordsOnly ? "带入已选项" : "确定";
                    hint.Text = recordsOnly ?
                        "已自动处理，无需逐项确认。原文件保持不变，按当前勾选打包。\r\n代码 Mod 仍需在游戏中验证。" :
                        assisting && reviews > 0 ?
                        "逐项核对疑似示例。确认后会重新扫描并勾选主包及所需前置。\r\n未经确认的主包不会带入。" :
                        assisting ? "重扫会勾选补齐后可用的项目和所需前置。也可只带入已选项。\r\n若存档依赖缺失的 Mod，请补齐后再读档。" : originalHint;
                    if (assisting)
                    {
                        if (report.Items.Count > 0) report.Items[0].Selected = true;
                        showIssue();
                        count();
                    }
                    else { confirm.Visible = download.Visible = false; render(); }
                };
                assist.Click += (s, e) => {
                    if (assisting || recordsOnly) { assisting = !assisting; showMode(); }
                    else { assisting = true; dialog.DialogResult = DialogResult.Retry; }
                };
                dialog.Shown += (s, e) => showMode();
            }
            // Populating a checked list before its handle exists can re-enter ItemCheck on creation.
            else dialog.Shown += (s, e) => render();
            var result = dialog.ShowDialog(this);
            if (result == DialogResult.Retry)
            {
                if (saves && rows == farms && !chosen.SetEquals(saveSelection)) { saveSelection = chosen; allSaves = false; }
                if (!saves && !chosen.SetEquals(picked)) ApplyMods(chosen);
                ResetResult();
                ScanMods(false, assisting);
            }
            if (result == DialogResult.OK)
            {
                if (missing.Count > 0 && MessageBox.Show(this,
                    UnavailableMessage(missing) + "\r\n\r\n确定仅保留当前选择的 " + chosen.Count + " 项？",
                    saves ? "确认存档清单" : "确认 PC Mod 清单", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                    != DialogResult.Yes) return;
                missing.Clear();
                if (saves) { saveSelection = chosen; allSaves = false; }
                else ApplyMods(chosen);
                ResetResult();
            }
        }
    }
}
