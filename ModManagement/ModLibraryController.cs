using Foundation;
using StarDuo.ModLibrary;
using UIKit;
using CoreGraphics;
using System.Text.Json;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

/// <summary>Edits next-launch selections. Loaded mod assemblies are never hot-unloaded.</summary>
public sealed class ModLibraryController : UITableViewController
{
    private readonly Func<Library> openLibrary;
    private readonly Action start;
    private readonly bool gameRunning;
    private readonly bool allowUpdates;
    private string ImportTitle => allowUpdates ? "导入/更新" : ModImportPicker.Title;
    private readonly ModDiagnostics? diagnostics;
    private readonly Source source;
    private ModCatalogEntry[] rows = [];
    private ModCatalogEntry[] visibleRows = [];
    private int expandedIndex = -1, detailRequest;
    private string? expandedKey;
    private ModPresentation? expandedPresentation;
    private UIImage? expandedThumbnail;
    private bool detailReadFailed;
    private string[] searchWords = [];
    private ModListFilter filter;
    private string? readError, importStatus, importDetails, bundleNotice;
    private UIBarButtonItem? importButton, startButton;
    private UILabel selectionCount = null!;
    private UIButton batchButton = null!;
    private UIButton? exportButton;
    private bool busy;
    private readonly SemaphoreSlim catalogWork = new(1, 1);
    private bool choosingMods;
    private readonly ModImportPicker importer = new();
    private NSObject? activeObserver;
    private bool CanEdit => !busy && !choosingMods && readError is null;
    private int DetailIndex => expandedIndex < 0 ? -1 : expandedIndex + 1;
    private int ListIndex(int tableIndex) => DetailIndex >= 0 && tableIndex > DetailIndex ? tableIndex - 1 : tableIndex;

    public ModLibraryController(Library library, Action start, bool gameRunning = false,
        ModDiagnostics? diagnostics = null)
        : this(() => library, start, gameRunning, diagnostics, allowUpdates: !gameRunning) { }

    public ModLibraryController(Func<Library> openLibrary, Action start, bool gameRunning = false,
        ModDiagnostics? diagnostics = null, bool allowUpdates = false) : base(UITableViewStyle.InsetGrouped)
    {
        this.openLibrary = openLibrary;
        this.start = start;
        this.gameRunning = gameRunning;
        this.allowUpdates = allowUpdates;
        this.diagnostics = diagnostics;
        source = new Source(this);
        Title = "Mod管理";
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        TableView.Source = source;
        TableView.AccessibilityIdentifier = "StarDuoModLibrary";
        TableView.RowHeight = UITableView.AutomaticDimension;
        TableView.EstimatedRowHeight = 76;
        TableView.KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag;
        var header = new UIView(new CGRect(0, 0, TableView.Bounds.Width, diagnostics is null ? 130 : 174));
        var search = new UISearchBar
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
            SearchBarStyle = UISearchBarStyle.Minimal,
            Placeholder = "搜索名称、模组标识 或 N 网尾号",
            AutocapitalizationType = UITextAutocapitalizationType.None,
            AutocorrectionType = UITextAutocorrectionType.No,
            AccessibilityIdentifier = "StarDuoModSearch"
        };
        search.TextChanged += (_, args) =>
        {
            if (!choosingMods) importStatus = importDetails = null;
            searchWords = (args.SearchText ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            FilterRows();
        };
        search.SearchButtonClicked += (_, _) => search.ResignFirstResponder();
        var filters = new UISegmentedControl(new[] { "全部", "已勾选", "已停用", "有问题", "可更新" })
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
            SelectedSegment = 0,
            AccessibilityIdentifier = "StarDuoModFilters"
        };
        filters.ValueChanged += (_, _) =>
        {
            if (!choosingMods) importStatus = importDetails = null;
            filter = (ModListFilter)(int)filters.SelectedSegment;
            search.ResignFirstResponder();
            FilterRows();
        };
        selectionCount = new UILabel
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
            Font = UIFont.PreferredSubheadline,
            TextColor = UIColor.SecondaryLabel,
            Lines = 2,
            AdjustsFontSizeToFitWidth = true,
            AccessibilityIdentifier = "StarDuoModSelectionCount"
        };
        batchButton = UIButton.FromType(UIButtonType.System);
        batchButton.TranslatesAutoresizingMaskIntoConstraints = false;
        batchButton.SetTitle("批量操作 ▾", UIControlState.Normal);
        batchButton.ShowsMenuAsPrimaryAction = true;
        batchButton.AccessibilityIdentifier = "StarDuoModBatch";
        header.AddSubviews(search, filters, selectionCount, batchButton);
        var bounds = header.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints([
            search.LeadingAnchor.ConstraintEqualTo(bounds.LeadingAnchor, 8),
            search.TrailingAnchor.ConstraintEqualTo(bounds.TrailingAnchor, -8),
            search.TopAnchor.ConstraintEqualTo(header.TopAnchor),
            search.HeightAnchor.ConstraintEqualTo(48),
            filters.LeadingAnchor.ConstraintEqualTo(bounds.LeadingAnchor, 16),
            filters.TrailingAnchor.ConstraintEqualTo(bounds.TrailingAnchor, -16),
            filters.TopAnchor.ConstraintEqualTo(search.BottomAnchor, 1),
            filters.HeightAnchor.ConstraintEqualTo(33),
            batchButton.TrailingAnchor.ConstraintEqualTo(bounds.TrailingAnchor, -16),
            batchButton.TopAnchor.ConstraintEqualTo(filters.BottomAnchor, 3),
            batchButton.WidthAnchor.ConstraintEqualTo(88),
            batchButton.HeightAnchor.ConstraintEqualTo(42),
            selectionCount.LeadingAnchor.ConstraintEqualTo(bounds.LeadingAnchor, 16),
            selectionCount.TrailingAnchor.ConstraintEqualTo(batchButton.LeadingAnchor, -8),
            selectionCount.CenterYAnchor.ConstraintEqualTo(batchButton.CenterYAnchor)
        ]);
        if (diagnostics is { } history)
        {
            exportButton = UIButton.FromType(UIButtonType.System);
            exportButton.TranslatesAutoresizingMaskIntoConstraints = false;
            exportButton.SetTitle("导出启动报告", UIControlState.Normal);
            exportButton.AccessibilityIdentifier = "StarDuoModExport";
            exportButton.TouchUpInside += (_, _) =>
            {
                search.ResignFirstResponder();
                StartupReportController.Open(this, history);
            };
            header.AddSubview(exportButton);
            NSLayoutConstraint.ActivateConstraints([
                exportButton.LeadingAnchor.ConstraintEqualTo(bounds.LeadingAnchor, 16),
                exportButton.TopAnchor.ConstraintEqualTo(batchButton.BottomAnchor),
                exportButton.HeightAnchor.ConstraintEqualTo(44)
            ]);
        }
        TableView.TableHeaderView = header;
        importButton = new UIBarButtonItem(ImportTitle, UIBarButtonItemStyle.Plain, (_, _) =>
        {
            if (readError is not null) _ = Refresh();
            else PickMods(allowUpdates);
        });
        importButton.AccessibilityIdentifier = "StarDuoModImport";
        startButton = new UIBarButtonItem(gameRunning ? "完成" : "开始游戏", UIBarButtonItemStyle.Done, (_, _) => start());
        startButton.AccessibilityIdentifier = "StarDuoModLibraryDone";
        NavigationItem.LeftBarButtonItem = importButton;
        NavigationItem.RightBarButtonItem = startButton;
        _ = Refresh();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        activeObserver ??= NSNotificationCenter.DefaultCenter.AddObserver(UIApplication.DidBecomeActiveNotification, notification =>
        {
            if (!choosingMods && PresentedViewController is null) _ = Refresh();
        });
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (activeObserver is null) return;
        NSNotificationCenter.DefaultCenter.RemoveObserver(activeObserver);
        activeObserver.Dispose();
        activeObserver = null;
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        if (TableView.TableHeaderView is not { } header || header.Frame.Width == TableView.Bounds.Width) return;
        header.Frame = new CGRect(0, 0, TableView.Bounds.Width, header.Frame.Height);
        TableView.TableHeaderView = header;
    }

    private async void PickMods(bool updateExisting, bool retry = false)
    {
        if (busy || choosingMods || PresentedViewController is not null) return;
        choosingMods = true;
        if (exportButton is not null) exportButton.Enabled = false;
        startButton!.Enabled = false;
        SetImportStatus(retry ? "正在准备重试…" : "正在等待「文件」返回所选模组…");
        try
        {
            var notice = await importer.Run(this, updateExisting, retry, batch =>
            {
                SetImportStatus("正在导入模组…");
                return Refresh(batch.Import, "模组导入结果", isImport: true);
            });
            if (notice != null && readError == null)
            {
                int issues = rows.Count(entry => entry.NeedsAttention);
                if (issues > 0 && notice.Contains('\n')) notice += $"\n已选中有 {issues} 项需检查。";
                SetImportStatus(notice);
            }
        }
        catch (Exception error) { SetImportStatus("模组导入失败。" + error.Message, true); }
        finally
        {
            choosingMods = false;
            startButton.Enabled = gameRunning || readError is null;
            NavigationItem.LeftBarButtonItems = importer.PendingCount == 0 ? [importButton!] :
                [importButton!, new UIBarButtonItem($"重试({importer.PendingCount})", UIBarButtonItemStyle.Plain,
                    (_, _) => PickMods(allowUpdates, retry: true)) { AccessibilityIdentifier = "StarDuoModImportRetry" }];
            UpdateBatchMenu();
            UpdateEditControls();
        }
    }

    private void SetImportStatus(string notice, bool failed = false)
    {
        // Keep the two-line counter legible. Version changes and per-file
        // failures belong in the self-sizing section header.
        int split = notice.IndexOf('\n');
        importDetails = failed ? notice : split < 0 ? null : notice[(split + 1)..];
        selectionCount.Text = importStatus = failed ? "模组导入结果" : split < 0 ? notice : notice[..split];
        TableView.ReloadData();
        TableView.SetContentOffset(new CGPoint(0, -TableView.AdjustedContentInset.Top), false);
    }

    private async Task Refresh(Action<Library>? edit = null, string errorTitle = "无法完成模组操作", bool isImport = false)
    {
        // A confirmed selection must survive an in-flight foreground refresh.
        if (isImport) await catalogWork.WaitAsync();
        else if (!catalogWork.Wait(0)) return;
        try { await RefreshCatalog(edit, errorTitle, isImport); }
        finally { catalogWork.Release(); }
    }

    private async Task RefreshCatalog(Action<Library>? edit, string errorTitle, bool isImport)
    {
        busy = true;
        if (!isImport && edit is not null) importStatus = importDetails = null;
        readError = null;
        importButton!.Enabled = false;
        startButton!.Enabled = gameRunning && edit is null;
        if (edit is not null && NavigationController is { } nav) nav.ModalInPresentation = true;
        UpdateEditControls();
        if (rows.Length == 0)
        {
            var spinner = new UIActivityIndicatorView(UIActivityIndicatorViewStyle.Medium);
            spinner.StartAnimating();
            TableView.BackgroundView = spinner;
            TableView.ReloadData();
        }
        string? editError = null;
        try
        {
            string? notice = null;
            rows = await Task.Run(() =>
            {
                var library = openLibrary();
                // Refresh the catalog even if only part of a batch was imported.
                try { edit?.Invoke(library); }
                catch (Exception error) { editError = error.Message; }
                var invalid = library.InvalidBundleIds;
                if (invalid.Length > 0)
                    notice = $"随包导入失败 {invalid.Length} 项，其他项已继续处理。请检查 ZIP 和清单，修复后重新打包。\n" +
                        string.Join("、", invalid.Take(6)) + (invalid.Length > 6 ? "…" : "");
                else if (library.AddedFromBundle > 0)
                    notice = $"本次从安装包新增 {library.AddedFromBundle} 项。新 Mod 请勾选启用，原有版本与配置保留。";
                return ModCatalogEntry.Build(library.GetManagementStates(), diagnostics?.Current ?? diagnostics?.Previous);
            });
            bundleNotice = notice;
        }
        catch (Exception error) { readError = error.Message; }
        finally
        {
            busy = false;
            if (edit is not null && NavigationController is { } navAfter) navAfter.ModalInPresentation = false;
            importButton.Title = readError is null ? ImportTitle : "重新读取";
            importButton.Enabled = true;
            startButton.Enabled = gameRunning || readError is null;
            TableView.BackgroundView = null;
            FilterRows();
            UpdateEditControls();
        }
        if (isImport && (editError ?? readError) is { } errorMessage)
            SetImportStatus(errorMessage, failed: true);
        if (!isImport && editError is not null && ViewIfLoaded?.Window is not null)
        {
            var alert = UIAlertController.Create(errorTitle, editError, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            PresentViewController(alert, true, null);
        }
    }

    private void FilterRows()
    {
        var previous = visibleRows;
        int previousDetail = DetailIndex;
        visibleRows = rows.Where(entry => entry.Matches(filter, searchWords)).ToArray();
        if (expandedKey is not null)
        {
            expandedIndex = Array.FindIndex(visibleRows, entry => entry.Package.Key == expandedKey && !entry.Package.PendingDelete);
            if (expandedIndex < 0) ClearDetails();
        }
        UpdateBatchMenu();
        if (readError is not null || previousDetail != DetailIndex || previous.Length == 0 || visibleRows.Length != previous.Length ||
            !previous.Select(row => row.Package.Key).SequenceEqual(visibleRows.Select(row => row.Package.Key)))
        {
            TableView.ReloadData();
            return;
        }
        RefreshRows(index => previous[index] != visibleRows[index]);
    }

    private void UpdateEditControls()
    {
        // A catalog read error must not lock the user out of diagnostics.
        if (exportButton is not null) exportButton.Enabled = !busy && !choosingMods;
        batchButton.Enabled = CanEdit && rows.Any(entry => !entry.Package.PendingDelete);
        foreach (var cell in TableView.VisibleCells.OfType<ModCell>()) cell.UpdateEditability();
        foreach (var detail in TableView.VisibleCells.OfType<ModDetailsRow>()) detail.UpdateEditability(CanEdit);
    }

    private void SetPerspective(ModPackage package, bool enabled)
    {
        if (!CanEdit) return;
        try { ShaderPerspectiveControl.Set(openLibrary(), package, enabled); }
        catch (Exception failure)
        {
            if (DetailIndex >= 0) TableView.ReloadRows([NSIndexPath.FromRowSection(DetailIndex, 0)], UITableViewRowAnimation.None);
            var alert = UIAlertController.Create("无法保存三维透视设置", failure.GetBaseException().Message, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            PresentViewController(alert, true, null);
        }
        _ = Refresh();
    }

    private void UpdateBatchMenu()
    {
        var installed = rows.Where(entry => !entry.Package.PendingDelete).ToArray();
        selectionCount.Text = importStatus ?? $"已勾选 {installed.Count(entry => entry.Selected)} / {installed.Length}";
        UIAction Action(string title, bool enable, bool available, string[]? scope = null)
        {
            var item = UIAction.Create(title, null, null, action => { _ = Refresh(library => library.SetSelection(enable, scope)); });
            if (!available) item.Attributes = UIMenuElementAttributes.Disabled;
            return item;
        }
        var actions = new List<UIMenuElement>
        {
            Action("全选", true, installed.Any(entry => !entry.Selected)),
            Action("取消全选", false, installed.Any(entry => entry.Selected)),
        };
        if (filter != ModListFilter.All || searchWords.Length != 0)
        {
            var matches = visibleRows.Where(entry => !entry.Package.PendingDelete).ToArray();
            var scope = matches.Select(entry => entry.Package.UniqueID).ToArray();
            actions.Add(Action("全选当前结果", true, matches.Any(entry => !entry.Selected), scope));
            actions.Add(Action("停用当前结果", false, matches.Any(entry => entry.Selected), scope));
        }
        if (allowUpdates)
            actions.Add(UIAction.Create("仅导入未安装的 Mod", null, null, _ => PickMods(false)));
        batchButton.Menu = UIMenu.Create(actions.ToArray());
    }

    private void RefreshRows(Func<int,bool> changed)
    {
        var paths = Enumerable.Range(0, visibleRows.Length).Where(changed)
            .Select(index => NSIndexPath.FromRowSection(DetailIndex >= 0 && index > expandedIndex ? index + 1 : index, 0)).ToList();
        if (expandedIndex >= 0 && changed(expandedIndex)) paths.Add(NSIndexPath.FromRowSection(DetailIndex, 0));
        if (paths.Count != 0) TableView.ReloadRows(paths.ToArray(), UITableViewRowAnimation.None);
    }

    private void ClearDetails()
    {
        expandedIndex = -1;
        expandedKey = null;
        detailRequest++;
        expandedPresentation = null;
        expandedThumbnail?.Dispose();
        expandedThumbnail = null;
        detailReadFailed = false;
    }

    private void ToggleDetails(ModCatalogEntry entry)
    {
        int previous = DetailIndex;
        string key = entry.Package.Key;
        int next = key == expandedKey ? -1 : Array.FindIndex(visibleRows,
            row => row.Package.Key == key && !row.Package.PendingDelete);
        if (previous < 0 && next < 0) return;

        TableView.BeginUpdates();
        ClearDetails();
        if (previous >= 0)
            TableView.DeleteRows([NSIndexPath.FromRowSection(previous, 0)], UITableViewRowAnimation.Fade);
        if (next >= 0)
        {
            expandedKey = key;
            expandedIndex = next;
            TableView.InsertRows([NSIndexPath.FromRowSection(DetailIndex, 0)], UITableViewRowAnimation.Fade);
        }
        TableView.EndUpdates();
        foreach (var cell in TableView.VisibleCells.OfType<ModCell>()) cell.UpdateDetailToggle();
        if (next >= 0) _ = LoadDetails(entry.Package, detailRequest);
    }

    private async Task LoadDetails(ModPackage package, int request)
    {
        try
        {
            var (presentation, bitmap) = await Task.Run(() => ModDetailsRow.Read(openLibrary(), package));
            using (bitmap)
            {
                if (request != detailRequest) return;
                expandedPresentation = presentation;
                if (bitmap is not null) expandedThumbnail = UIImage.FromImage(bitmap);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            if (request != detailRequest) return;
            detailReadFailed = true;
        }
        if (DetailIndex >= 0)
            TableView.ReloadRows([NSIndexPath.FromRowSection(DetailIndex, 0)], UITableViewRowAnimation.None);
    }

    private sealed class ModCell : UITableViewCell
    {
        internal const string Reuse = "StarDuoModRow";
        private readonly ModLibraryController owner;
        private readonly UILabel title = new() { Font = UIFont.PreferredBody, Lines = 0, AdjustsFontForContentSizeCategory = true };
        private readonly UILabel status = new() { Font = UIFont.PreferredSubheadline, Lines = 0, TextColor = UIColor.SecondaryLabel, AdjustsFontForContentSizeCategory = true };
        private readonly UISwitch toggle = new();
        private readonly UIButton details = UIButton.FromType(UIButtonType.System);
        private ModCatalogEntry? entry;

        public ModCell(ModLibraryController owner) : base(UITableViewCellStyle.Default, Reuse)
        {
            this.owner = owner;
            var labels = new UIStackView([title, status])
            {
                Axis = UILayoutConstraintAxis.Vertical, Spacing = 2, TranslatesAutoresizingMaskIntoConstraints = false
            };
            ContentView.AddSubview(labels);
            var margins = ContentView.LayoutMarginsGuide;
            NSLayoutConstraint.ActivateConstraints([
                labels.LeadingAnchor.ConstraintEqualTo(margins.LeadingAnchor),
                labels.TrailingAnchor.ConstraintEqualTo(margins.TrailingAnchor),
                labels.TopAnchor.ConstraintEqualTo(margins.TopAnchor),
                labels.BottomAnchor.ConstraintEqualTo(margins.BottomAnchor)
            ]);
            details.SetTitle("详情", UIControlState.Normal);
            details.TouchUpInside += (_, _) =>
            {
                if (entry is { Package.PendingDelete: false } current) owner.ToggleDetails(current);
            };
            AccessoryView = new UIStackView([details, toggle])
            {
                Frame = new CGRect(0, 0, 112, 44),
                Axis = UILayoutConstraintAxis.Horizontal,
                Alignment = UIStackViewAlignment.Center,
                Spacing = 8
            };
            toggle.ValueChanged += (_, _) =>
            {
                if (entry?.Package is not { PendingDelete: false } current || !owner.CanEdit) return;
                bool enabled = toggle.On;
                _ = owner.Refresh(library => library.SetEnabled(current.UniqueID, enabled));
            };
        }

        public void SetEntry(ModCatalogEntry nextEntry)
        {
            entry = nextEntry;
            var next = nextEntry.Package;
            title.Text = entry.Title + "  " + entry.VersionLabel;
            string detail = next.PendingDelete ? "待删除 · 重启后移除，点按可撤销"
                : next.ReplacedKeys is { Length: > 0 } ? next.Enabled ? "已更新 · 下次启动加载" : "已更新 · 已停用"
                : owner.gameRunning && entry.State.RequiresRestart ? next.Enabled ? "待启用 · 重启游戏后生效" : "待停用 · 重启游戏后生效"
                : next.Enabled ? owner.gameRunning ? "本次启动已选用" : "已勾选 · 启动游戏时加载" : "已停用";
            if (entry.Runtime.Code != "not-started" && (entry.Selected || entry.State.Activated))
                detail += " · " + (owner.diagnostics?.Current is null ? "上次：" : "本次：") + entry.Runtime.Label;
            if (entry.Selected && entry.DependencyWarning.Length > 0) detail += "\n" + entry.DependencyWarning;
            status.Text = detail;
            toggle.On = next.Enabled && !next.PendingDelete;
            toggle.AccessibilityLabel = next.Name + " 启用";
            toggle.AccessibilityIdentifier = "StarDuoModToggle." + next.UniqueID;
            details.AccessibilityIdentifier = "StarDuoModDetails." + next.UniqueID;
            details.Hidden = next.PendingDelete;
            AccessibilityIdentifier = "StarDuoModRow." + next.UniqueID;
            UpdateEditability();
            UpdateDetailToggle();
        }

        public void UpdateDetailToggle()
        {
            if (entry is null) return;
            bool open = owner.expandedKey == entry.Package.Key;
            details.SetTitle(open ? "收起" : "详情", UIControlState.Normal);
            details.AccessibilityLabel = entry.Title + " 详情";
            details.AccessibilityValue = open ? "已展开" : "已收起";
        }

        public void UpdateEditability()
        {
            var package = entry?.Package;
            toggle.Enabled = owner.CanEdit && package is { PendingDelete: false };
            if (owner.CanEdit && package is not null) toggle.On = package.Enabled && !package.PendingDelete;
        }
    }

    private sealed class Source(ModLibraryController owner) : UITableViewSource
    {
        public override nint RowsInSection(UITableView tableView, nint section) =>
            owner.visibleRows.Length + (owner.DetailIndex >= 0 ? 1 : 0);
        public override string? TitleForHeader(UITableView tableView, nint section)
        {
            if (owner.readError is { } error) return "无法读取模组：" + error;
            if (owner.importDetails is { } detail) return detail;
            if (owner.filter == ModListFilter.All && owner.searchWords.Length == 0 && owner.bundleNotice is { } notice)
                return notice;
            if (owner.rows.Length == 0) return owner.busy ? "正在读取模组…" : "尚未导入模组";
            if (owner.filter == ModListFilter.Updates && owner.searchWords.Length == 0)
                return owner.visibleRows.Length == 0
                    ? "暂无更新提示。只显示 SMAPI 已检查并报告的新版，未加载或离线时可能没有结果。"
                    : "来自 SMAPI 的更新提示。点开详情可查看作者下载页。";
            if (owner.visibleRows.Length == 0)
                return owner.filter == ModListFilter.Issues && owner.searchWords.Length == 0
                    ? "已勾选的模组中没有发现问题" : "没有匹配的模组";
            return null;
        }
        public override string TitleForFooter(UITableView tableView, nint section) =>
            (owner.allowUpdates ? "点「导入/更新」选新版 ZIP 或文件夹。相同标识只更新更高的正式版，保留勾选和配置。\n" : "") +
            "开关和删除在下次启动游戏时生效，所需依赖一起调整。已适配的 DynamicShader 和 SDV-Radiance 程序集可同时勾选。待删除项目可点按撤销。";
        public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
        {
            if (indexPath.Row == owner.DetailIndex)
            {
                var row = tableView.DequeueReusableCell(ModDetailsRow.Reuse) as ModDetailsRow ?? new ModDetailsRow(owner.SetPerspective);
                row.SetEntry(owner.visibleRows[owner.expandedIndex], owner.expandedPresentation, owner.expandedThumbnail,
                    owner.detailReadFailed, owner.diagnostics?.Current is not null, owner.CanEdit);
                return row;
            }
            var entry = owner.visibleRows[owner.ListIndex(indexPath.Row)];
            var package = entry.Package;
            var cell = tableView.DequeueReusableCell(ModCell.Reuse) as ModCell ?? new ModCell(owner);
            cell.SelectionStyle = UITableViewCellSelectionStyle.Default;
            cell.AccessibilityHint = package.PendingDelete ? "点按撤销删除" : "点按查看详情";
            cell.SetEntry(entry);
            return cell;
        }
        public override bool CanEditRow(UITableView tableView, NSIndexPath indexPath) =>
            owner.CanEdit && indexPath.Row != owner.DetailIndex &&
            !owner.visibleRows[owner.ListIndex(indexPath.Row)].Package.PendingDelete;
        public override void CommitEditingStyle(UITableView tableView, UITableViewCellEditingStyle editingStyle, NSIndexPath indexPath)
        {
            if (editingStyle != UITableViewCellEditingStyle.Delete || !CanEditRow(tableView, indexPath)) return;
            string id = owner.visibleRows[owner.ListIndex(indexPath.Row)].Package.UniqueID;
            _ = owner.Refresh(library => library.Remove(id));
        }
        public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
        {
            tableView.DeselectRow(indexPath, true);
            if (!owner.CanEdit || indexPath.Row == owner.DetailIndex) return;
            var entry = owner.visibleRows[owner.ListIndex(indexPath.Row)];
            if (entry.Package.PendingDelete)
                _ = owner.Refresh(library => library.UndoRemove(entry.Package.UniqueID));
            else
                owner.ToggleDetails(entry);
        }
    }
}
