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
    private bool scheduled;
    private ModState[] rows = [];

    public ModRecoveryController(Library? library, ModDiagnostics diagnostics, Action<bool> start,
        bool restartRequired = false, string? startupError = null, Action? earlier = null) : base(UITableViewStyle.InsetGrouped)
    {
        this.library = library; this.diagnostics = diagnostics; this.start = start;
        this.restartRequired = restartRequired; this.startupError = startupError; this.earlier = earlier;
        Title = "Mod 诊断与恢复";
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        TableView.AccessibilityIdentifier = "StarDuoRecovery";
        TableView.RowHeight = UITableView.AutomaticDimension; TableView.EstimatedRowHeight = 90;
        TableView.Source = new Source(this); Reload();
    }

    private ModLaunchRecord? Record => diagnostics.Current ?? diagnostics.Previous;
    private void Reload()
    {
        rows = library?.GetStates().OrderByDescending(row => ModDiagnosticView.Describe(row.Package, Record).IsError)
            .ThenBy(row => row.Package.Name).ToArray() ?? [];
        TableView.ReloadData();
    }

    private string Status()
    {
        if (scheduled) return "已安排仅本次无 Mod 启动。\n请从最近使用的 App 中关闭 StarDuo，再重新打开。";
        var record = Record;
        string title = startupError is not null || record?.Phase == "failed" ? "启动失败"
            : diagnostics.PreviousIncomplete ? "上次启动未完成" : "启动诊断";
        string detail = startupError ?? record?.Error ?? diagnostics.ReadError ?? "";
        if (detail.Length == 0 && diagnostics.PreviousIncomplete)
            detail = "上次启动中断，未能确认具体原因。";
        if (detail.Length == 0 && !diagnostics.PreviousIncomplete) detail = diagnostics.FailureSummary();
        if (record?.CurrentMod is { Length: > 0 } id)
        {
            detail += "\n最后正在初始化：" + id + "\n这条记录不能单独证明它导致了中断。";
            var mod = record.Mods.FirstOrDefault(value => value.UniqueID == id);
            if (mod?.LastError is { Length: > 0 } message) detail += "\n最后错误记录：\n" + message;
        }
        return title + (detail.Length > 0 ? "\n" + detail : "\n可查看上次结果，或仅本次跳过用户 Mod 启动。");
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

    private sealed class Source(ModRecoveryController owner) : UITableViewSource
    {
        public override nint NumberOfSections(UITableView tableView) => 3;
        public override nint RowsInSection(UITableView tableView, nint section) => section switch
        { 0 => 1, 1 => owner.earlier is null ? 3 : 4, _ => owner.rows.Length };
        public override string? TitleForHeader(UITableView tableView, nint section) => section == 2 ? "本次或上次的真实加载结果" : null;
        public override string? TitleForFooter(UITableView tableView, nint section) => section == 1
            ? "恢复启动不加载用户 Mod，也不自动续玩；原勾选、资源和存档保留。先检查诊断并调整 Mod，再重新启动正常游戏。" : null;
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
            else if (path.Section == 1)
            {
                content.Text = path.Row switch
                {
                    0 => owner.restartRequired ? "准备下次无 Mod 启动" : "恢复启动（仅本次无 Mod）",
                    1 => "管理 Mod",
                    3 => "恢复上一份可用进度",
                    _ => owner.restartRequired ? "保留原选择，重开后正常启动" : "按原选择正常启动"
                };
                cell.AccessibilityIdentifier = path.Row switch
                { 0 => "StarDuoRecoverySafeStart", 1 => "StarDuoRecoveryManage", 3 => "launcher.resume.previous", _ => "StarDuoRecoveryNormalStart" };
                content.TextProperties.Color = UIColor.SystemBlue;
                if (path.Row == 1 && owner.library is null) content.SecondaryText = "Mod 清单无法读取；仍可使用无 Mod 恢复启动";
            }
            else
            {
                var package = owner.rows[path.Row].Package;
                var view = ModDiagnosticView.Describe(package, owner.Record);
                content.Text = package.Name + " · " + view.Label;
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
                if (path.Row == 0) owner.SafeStart();
                else if (path.Row == 1) owner.Manage();
                else if (path.Row == 3) owner.earlier?.Invoke();
                else if (!owner.restartRequired) owner.start(false);
                else
                {
                    owner.diagnostics.CancelRecoveryRequest(); owner.scheduled = false;
                    var alert = UIAlertController.Create("原选择已保留", "请关闭并重新打开 StarDuo，再选择正常启动。", UIAlertControllerStyle.Alert);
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
                owner.NavigationController?.PushViewController(detail, true);
            }
        }
    }
}
