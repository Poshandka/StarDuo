using Foundation;
using UIKit;
using StarDuo.ModLibrary;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

/// <summary>Works before the game or its textures are available.</summary>
public sealed class ModRecoveryController : UITableViewController
{
    private readonly Library? library;
    private readonly ModDiagnostics diagnostics;
    private readonly Action<bool> start;
    private readonly bool restartRequired;
    private readonly string? startupError;
    private readonly Action? earlier;
    private readonly Action<StartupTrial>? tryStart;
    private StartupTrial? trial;
    private bool scheduled;
    private ModState[] rows = [];
    private ModPackage? candidate;
    private ModPackage[] undo = [];
    private int ActionCount => earlier is null ? 3 : 4;
    private int TrialRow => ActionCount + (candidate is null ? 0 : 1);
    private int UndoRow => TrialRow + (trial is null ? 0 : 1);

    public ModRecoveryController(Library? library, ModDiagnostics diagnostics, Action<bool> start,
        bool restartRequired = false, string? startupError = null, Action? earlier = null, Action<StartupTrial>? tryStart = null) : base(UITableViewStyle.InsetGrouped)
    {
        this.tryStart = tryStart;
        this.library = library; this.diagnostics = diagnostics; this.start = start;
        this.restartRequired = restartRequired; this.startupError = startupError; this.earlier = earlier;
        Title = "模组诊断与恢复";
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        TableView.AccessibilityIdentifier = "StarDuoRecovery";
        TableView.RowHeight = UITableView.AutomaticDimension; TableView.EstimatedRowHeight = 90;
        NavigationItem.RightBarButtonItem = new UIBarButtonItem("导出报告", UIBarButtonItemStyle.Plain,
            (_, _) => StartupReportController.Open(this, diagnostics, startupError))
            { AccessibilityIdentifier = "StarDuoRecoveryExport" };
        TableView.Source = new Source(this); Reload();
    }

    private ModLaunchRecord? Record => diagnostics.Current ?? diagnostics.Previous;
    private void Reload()
    {
        rows = library?.GetStates().OrderByDescending(row => ModDiagnosticView.Describe(row.Package, Record).IsError)
            .ThenBy(row => row.Package.Name).ToArray() ?? [];
        candidate = Library.RecoveryCandidate(Record, rows);
        trial = !restartRequired && tryStart is not null && diagnostics.PreviousIncomplete
            ? library?.PreviewStartupTrial(Record) : null;
        undo = library?.PreviewRecoveryUndo() ?? [];
        TableView.ReloadData();
    }

    private string Status()
    {
        if (scheduled) return "已安排仅本次无模组启动。\n请从最近使用的应用中关闭 Stardew，再重新打开。";
        var record = Record;
        string title = startupError is not null || record?.Phase == "failed" ? "启动失败"
            : diagnostics.PreviousIncomplete ? "上次启动未完成" : "启动诊断";
        string detail = startupError ?? record?.Error ?? diagnostics.ReadError ?? "";
        if (detail.Length == 0 && diagnostics.PreviousIncomplete)
            detail = ModDiagnostics.InterruptedSummary(record);
        if (detail.Length == 0 && !diagnostics.PreviousIncomplete) detail = diagnostics.FailureSummary();
        if (record?.CurrentMod is { Length: > 0 } id)
        {
            detail += "\n最后正在初始化：" + id + "\n这条记录不能单独证明它导致了中断。";
            var mod = record.Mods.FirstOrDefault(value => value.UniqueID == id);
            if (mod?.LastError is { Length: > 0 } message) detail += "\n最后错误记录：\n" + message;
        }
        return title + (detail.Length > 0 ? "\n" + detail : "\n可查看上次结果，或仅本次跳过用户模组启动。");
    }

    private void ConfirmTrial(StartupTrial preview)
    {
        if (tryStart is null || PresentedViewController is not null) return;
        var names = string.Join("、", preview.Affected.Take(6).Select(p => p.Name));
        if (preview.Affected.Length > 6) names += $"等 {preview.Affected.Length} 项";
        var alert = UIAlertController.Create("仅本次排查启动？",
            $"将跳过 {names}。上次停在 {preview.Root.Name} 初始化，原因尚未确定。\n\n保留原勾选，不自动续玩。请只验证能否进入标题页，避免在缺少内容包时保存游戏。下次正常启动恢复原选择。",
            UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, null));
        alert.AddAction(UIAlertAction.Create("仅本次跳过", UIAlertActionStyle.Default, _ => tryStart(preview)));
        PresentViewController(alert, true, null);
    }

    private void SafeStart()
    {
        try
        {
            if (!restartRequired) { start(true); return; }
            diagnostics.RequestRecovery(); scheduled = true; Reload();
        }
        catch (Exception failure)
        {
            var alert = UIAlertController.Create("无法保存恢复选择", failure.Message, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            PresentViewController(alert, true, null);
        }
    }

    private void Manage()
    {
        if (library is null || NavigationController is not { } navigation) return;
        navigation.PushViewController(new ModLibraryController(library, () =>
        {
            navigation.PopViewController(true); Reload();
        }, gameRunning: true, diagnostics: diagnostics), true);
    }

    private void OfferDisable(UIViewController detail, ModPackage package)
    {
        if (library is null || package.PendingDelete || !package.Enabled) return;
        detail.NavigationItem.RightBarButtonItem = new UIBarButtonItem("停用", UIBarButtonItemStyle.Plain,
            (_, _) => ConfirmRecovery(detail, package)) { AccessibilityIdentifier = "StarDuoRecoveryDisable" };
    }

    private void ConfirmRecovery(UIViewController presenter, ModPackage? package)
    {
        if (library is null || presenter.PresentedViewController is not null) return;
        bool restoring = package is null;
        void Failed(Exception error)
        {
            Reload();
            var failed = UIAlertController.Create("未更改勾选", error.Message, UIAlertControllerStyle.Alert);
            failed.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            presenter.PresentViewController(failed, true, null);
        }
        try
        {
            var preview = package is null ? undo : library.PreviewDisable(package.UniqueID);
            if (preview.Length == 0 || package is not null && !preview.Contains(package))
                throw new InvalidOperationException("模组或勾选已变化，请重新核对。");
            string title = package is null ? "撤销上次停用？" : "停用 " + package.Name + "？";
            string explanation = package is null
                ? "恢复以下模组的勾选，之前的启动错误可能再次出现。"
                : "只调整下次正常启动的勾选，保留文件和存档。可在恢复页撤销上次停用。测试时请使用存档副本。";
            var names = preview.Where(p => p.Key != package?.Key).Select(p => p.Name + " · " + p.UniqueID).ToArray();
            if (names.Length != 0)
                explanation += (restoring ? "\n" : $"\n另有 {names.Length} 项将同时停用\n") + string.Join("\n", names);
            var alert = UIAlertController.Create(title, explanation, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, null));
            alert.AddAction(UIAlertAction.Create(restoring ? "恢复勾选" : "确认停用",
                restoring ? UIAlertActionStyle.Default : UIAlertActionStyle.Destructive, _ =>
            {
                try
                {
                    if (package is null) library.UndoRecovery(preview);
                    else library.DisableForRecovery(package.UniqueID, preview);
                    Reload();
                    if (presenter != this) NavigationController?.PopViewController(true);
                }
                catch (Exception error) { BeginInvokeOnMainThread(() => Failed(error)); }
            }));
            presenter.PresentViewController(alert, true, null);
        }
        catch (Exception error) { Failed(error); }
    }

    private sealed class Source(ModRecoveryController owner) : UITableViewSource
    {
        public override nint NumberOfSections(UITableView tableView) => 3;
        public override nint RowsInSection(UITableView tableView, nint section) => section switch
        { 0 => 1, 1 => owner.UndoRow + (owner.undo.Length == 0 ? 0 : 1), _ => owner.rows.Length };
        public override string? TitleForHeader(UITableView tableView, nint section) => section == 2 ? "本次或上次的真实加载结果" : null;
        public override string? TitleForFooter(UITableView tableView, nint section) => section == 1
            ? "恢复启动不加载用户模组，也不自动续玩；原勾选、资源和存档保留。先检查诊断并调整模组，再重新启动正常游戏。" : null;
        public override UITableViewCell GetCell(UITableView tableView, NSIndexPath path)
        {
            var cell = new UITableViewCell(UITableViewCellStyle.Subtitle, null);
            var content = UIListContentConfiguration.SubtitleCellConfiguration;
            content.TextProperties.NumberOfLines = 0; content.SecondaryTextProperties.NumberOfLines = 4;
            if (path.Section == 0)
            {
                content.Text = owner.Status(); cell.AccessibilityIdentifier = "StarDuoRecoveryStatus";
                cell.SelectionStyle = UITableViewCellSelectionStyle.None;
            }
            else if (path.Section == 1 && path.Row >= owner.ActionCount)
            {
                if (path.Row == owner.UndoRow)
                {
                    content.Text = $"撤销上次停用（{owner.undo.Length} 项）";
                    content.SecondaryText = "核对清单后恢复勾选，保留其他选择";
                    cell.AccessibilityIdentifier = "StarDuoRecoveryUndo";
                }
                else if (path.Row == owner.TrialRow && owner.trial is { } preview)
                {
                    content.Text = "仅本次跳过 " + preview.Root.Name;
                    content.SecondaryText = $"本次共跳过 {preview.Affected.Length} 项，含依赖它的模组。不自动续玩，保留原勾选。";
                    cell.AccessibilityIdentifier = "StarDuoRecoveryTrial";
                }
                else if (owner.candidate is { } failed)
                {
                    var view = ModDiagnosticView.Describe(failed, owner.Record);
                    content.Text = "检查并停用 " + failed.Name;
                    content.SecondaryText = $"{failed.UniqueID} · {failed.Version} · {view.Label}\n该项有明确报错，仍需确认是否与中断有关。";
                    cell.AccessibilityIdentifier = "StarDuoRecoveryCandidate";
                }
                content.TextProperties.Color = UIColor.SystemBlue;
            }
            else if (path.Section == 1)
            {
                content.Text = path.Row switch
                {
                    0 => owner.restartRequired ? "准备下次无模组启动" : "恢复启动（仅本次无模组）",
                    1 => "管理模组",
                    3 => "恢复上一份可用进度",
                    _ => owner.restartRequired ? "按当前勾选，重开后正常启动" : "按当前勾选正常启动"
                };
                cell.AccessibilityIdentifier = path.Row switch
                { 0 => "StarDuoRecoverySafeStart", 1 => "StarDuoRecoveryManage", 3 => "launcher.resume.previous", _ => "StarDuoRecoveryNormalStart" };
                content.TextProperties.Color = UIColor.SystemBlue;
                if (path.Row == 1 && owner.library is null) content.SecondaryText = "模组清单无法读取；仍可使用无模组恢复启动";
            }
            else
            {
                var package = owner.rows[path.Row].Package;
                var view = ModDiagnosticView.Describe(package, owner.Record);
                content.Text = package.Name + " · " + view.Label + (package.Enabled ? "" : " · 已取消勾选");
                content.SecondaryText = view.Reason + (view.Details.Length > 0 ? "\n" + view.Details : "");
                cell.Accessory = UITableViewCellAccessory.DisclosureIndicator;
            }
            cell.ContentConfiguration = content; return cell;
        }
        public override void RowSelected(UITableView tableView, NSIndexPath path)
        {
            tableView.DeselectRow(path, true);
            if (path.Section == 1)
            {
                if (path.Row == owner.TrialRow && owner.trial is { } trial) owner.ConfirmTrial(trial);
                else if (path.Row == owner.UndoRow) owner.ConfirmRecovery(owner, null);
                else if (path.Row == owner.ActionCount && owner.candidate is { } failed) owner.ConfirmRecovery(owner, failed);
                else if (path.Row == 0) owner.SafeStart();
                else if (path.Row == 1) owner.Manage();
                else if (path.Row == 3) owner.earlier?.Invoke();
                else if (!owner.restartRequired) owner.start(false);
                else
                {
                    owner.diagnostics.CancelRecoveryRequest(); owner.scheduled = false;
                    var alert = UIAlertController.Create("当前勾选已保留", "请关闭并重新打开 StarDuo，再选择正常启动。", UIAlertControllerStyle.Alert);
                    alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
                    owner.PresentViewController(alert, true, null);
                }
            }
            else if (path.Section == 2)
            {
                var package = owner.rows[path.Row].Package; var view = ModDiagnosticView.Describe(package, owner.Record);
                var detail = new UIViewController { Title = package.Name };
                detail.View = new UITextView { Editable = false, Selectable = true, BackgroundColor = UIColor.SystemBackground,
                    Font = UIFont.GetMonospacedSystemFont(14, UIFontWeight.Regular),
                    Text = package.UniqueID + "\n" + view.Label + "\n\n" + view.Reason + "\n\n" + view.Details };
                owner.OfferDisable(detail, package);
                owner.NavigationController?.PushViewController(detail, true);
            }
        }
    }
}
