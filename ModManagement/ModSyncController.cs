using Foundation;
using StarDuo.ModLibrary;
using System.Globalization;
using System.Runtime.ExceptionServices;
using UIKit;
using UniformTypeIdentifiers;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

public sealed class ModSyncController : UITableViewController
{
    private const string FolderKey = "StarDuo.SyncFolder";
    private const string ModsKey = "StarDuo.SyncMods";
    private const string SettingsKey = "StarDuo.SyncSettings";
    private readonly Func<Library> open;
    private readonly Action close;
    private readonly UISwitch mods = new(), settings = new();
    private NSUrl? folder;
    private string[] snapshots = [];
    private ModSyncPreview? preview;
    private CancellationTokenSource? running;
    private string message = "在两台设备上选择同一个 iCloud 云盘文件夹，先发送，再在另一端比较并接收。";
    private ModSyncScope Scope => (mods.On ? ModSyncScope.Mods : 0) | (settings.On ? ModSyncScope.Settings : 0);
    private static NSUserDefaults Defaults => NSUserDefaults.StandardUserDefaults;

    public ModSyncController(Func<Library> open, Action close) : base(UITableViewStyle.InsetGrouped)
    {
        this.open = open;
        this.close = close;
        Title = "Mod 与配置同步";
        mods.On = Defaults.BoolForKey(ModsKey);
        settings.On = Defaults.BoolForKey(SettingsKey);
        mods.ValueChanged += (_, _) => SetOptions();
        settings.ValueChanged += (_, _) => SetOptions();
        mods.AccessibilityLabel = "同步 Mod 文件";
        settings.AccessibilityLabel = "同步配置和启用状态";
        NavigationItem.LeftBarButtonItem = new UIBarButtonItem("完成", UIBarButtonItemStyle.Done, (_, _) =>
        {
            if (running != null) running.Cancel();
            else close();
        });
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        if (Defaults.DataForKey(FolderKey) is not { } bookmark) return;
        try
        {
            folder = NSUrl.FromBookmarkData(bookmark, NSUrlBookmarkResolutionOptions.WithoutUI, null, out var stale, out var error);
            if (folder == null || error != null || stale) throw new IOException();
            Refresh();
        }
        catch { folder = null; message = "请重新选择同步文件夹。"; }
    }

    private void SetOptions()
    {
        Defaults.SetBool(mods.On, ModsKey);
        Defaults.SetBool(settings.On, SettingsKey);
        preview = null;
        message = Scope == 0 ? "同步已关闭。已有文件保留在原处。" : "仅在点击发送或确认接收时传输所选项目。";
        TableView.ReloadData();
    }

    private void Draw()
    {
        NavigationItem.LeftBarButtonItem!.Title = running == null ? "完成" : "取消";
        mods.Enabled = settings.Enabled = running == null;
        TableView.ReloadData();
    }

    private async void Run(string status, Func<NSUrl, CancellationToken, Action> work)
    {
        if (folder is not { } url || running != null) return;
        using var stop = new CancellationTokenSource();
        running = stop;
        message = status;
        Draw();
        try
        {
            Action result = await Task.Run(() =>
            {
                using var pool = new NSAutoreleasePool();
                bool granted = url.StartAccessingSecurityScopedResource();
                try { return work(url, stop.Token); }
                finally { if (granted) url.StopAccessingSecurityScopedResource(); }
            });
            result();
        }
        catch (OperationCanceledException) { message = "已取消。"; }
        catch (InvalidDataException e) { message = e.Message; preview = null; }
        catch (System.Text.Json.JsonException) { message = "清单或配置无法解析，未接收。"; preview = null; }
        catch (Exception) { message = "操作未完成，请确认云盘已下载、文件夹可访问且空间足够，再刷新重试。"; preview = null; }
        finally { running = null; Draw(); }
    }

    private static T Coordinate<T>(NSUrl url, bool write, CancellationToken token, Func<string, T> operation)
    {
        using var coordinator = new NSFileCoordinator();
        using var registration = token.Register(coordinator.Cancel);
        T result = default!;
        bool completed = false;
        ExceptionDispatchInfo? failure = null;
        void Access(NSUrl item)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                result = operation(item.Path ?? throw new IOException());
                completed = true;
            }
            catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
        }
        if (write) coordinator.CoordinateWrite(url, 0, out _, Access);
        else coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out _, Access);
        failure?.Throw();
        if (!completed) { token.ThrowIfCancellationRequested(); throw new IOException(); }
        return result;
    }

    private static string[] ListFiles(string path) => Directory.EnumerateFiles(path, "StarDuo-*.sdsync")
        .Select(p => Path.GetFileName(p)).OrderDescending(StringComparer.Ordinal).ToArray();

    private void Refresh() => Run("正在检查同步文件夹…", (url, token) =>
    {
        var items = Coordinate(url, false, token, ListFiles);
        return () =>
        {
            snapshots = items;
            preview = null;
            message = items.Length == 0 ? "没有找到快照。可从另一端发送，或在「文件」中下载后刷新。" : "请选择一份来自可信设备的快照，比较后再确认。";
        };
    });

    private void PickFolder()
    {
        var picker = new UIDocumentPickerViewController([UTTypes.Folder], asCopy: false);
        picker.DidPickDocumentAtUrls += (sender, args) =>
        {
            if (args.Urls.FirstOrDefault() is not { } url) return;
            folder = url;
            snapshots = [];
            preview = null;
            Defaults.RemoveObject(FolderKey);
            bool granted = url.StartAccessingSecurityScopedResource();
            try
            {
                if (url.CreateBookmarkData(NSUrlBookmarkCreationOptions.MinimalBookmark, null, null, out _) is { } data)
                    Defaults.SetValueForKey(data, new NSString(FolderKey));
            }
            catch { /* The current grant still works for this visit. */ }
            finally { if (granted) url.StopAccessingSecurityScopedResource(); }
            Refresh();
        };
        PresentViewController(picker, true, null);
    }

    private void Confirm(string title, string detail, string label, Action action)
    {
        var alert = UIAlertController.Create(title, detail, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, null));
        alert.AddAction(UIAlertAction.Create(label, UIAlertActionStyle.Default, _ => action()));
        PresentViewController(alert, true, null);
    }

    private void Send()
    {
        var scope = Scope;
        Confirm("发送到「" + folder?.LastPathComponent + "」？",
            Caption(scope) + "。模组目录和配置可能包含个人数据或密钥，请仅使用自己的私有文件夹。已有快照不会被覆盖。", "发送", () =>
            Run("正在生成并校验快照…", (url, token) =>
            {
                var library = open();
                var name = Coordinate(url, true, token, dir => Path.GetFileName(library.SendSnapshot(dir, scope, token)));
                return () =>
                {
                    snapshots = [name, .. snapshots];
                    preview = null;
                    message = "已写入文件夹。请等云盘上传完成，再到另一端刷新并接收。";
                };
            }));
    }

    private void Compare(string name)
    {
        var scope = Scope;
        Run("正在比较模组和配置…", (url, token) =>
        {
            var library = open();
            using var child = url.Append(name, false) ?? throw new IOException();
            var plan = Coordinate(child, false, token, path => library.CompareSnapshot(path, scope, token));
            return () =>
            {
                preview = plan;
                message = $"{plan.Changes.Length} 项变化，其中 {plan.Replacements} 项已安装。{plan.Unchanged} 项相同，{plan.Skipped.Length} 项跳过。";
                TableView.SetContentOffset(new CoreGraphics.CGPoint(0, -TableView.AdjustedContentInset.Top), false);
            };
        });
    }

    private void Receive(ModSyncPreview plan)
    {
        Confirm($"接收 {plan.Changes.Length} 项变化？",
            Caption(Scope) + "。仅接收可信来源，模组可包含可执行代码。已安装的受影响项会先备份到「文件 → Stardew → Mod同步备份」。",
            "确认接收", () => Run("正在重新核对、备份并接收…", (url, token) =>
            {
                var library = open();
                using var child = url.Append(Path.GetFileName(plan.Source), false) ?? throw new IOException();
                Coordinate(child, false, token, path =>
                {
                    if (plan.Source != path) throw new IOException();
                    library.ReceiveSnapshot(plan, token);
                    return true;
                });
                return () =>
                {
                    preview = null;
                    message = $"已接收 {plan.Changes.Length} 项。请在 Mod 管理核对依赖，并确认已打开「启用模组」。下次启动游戏生效。";
                };
            }));
    }

    private static string Caption(ModSyncScope scope) => scope switch
    {
        ModSyncScope.Mods => "仅 Mod 文件",
        ModSyncScope.Settings => "配置和启用状态",
        ModSyncScope.Both => "Mod 文件、配置和启用状态",
        _ => "未知项目"
    };

    private static string SnapshotLabel(string name)
    {
        var parts = name.Split('-');
        return parts.Length == 6 && DateTime.TryParseExact(string.Join("-", parts[1..4]), "yyyyMMdd-HHmmss-fff",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) &&
            int.TryParse(parts[4], out int scope) ? $"{date:yyyy-MM-dd HH:mm:ss} · {Caption((ModSyncScope)scope)}" : "无法识别的快照";
    }

    public override nint NumberOfSections(UITableView tableView) => 3;
    public override nint RowsInSection(UITableView tableView, nint section) => section switch
    {
        0 => 2, 1 => preview == null ? 3 : 2, _ => preview is { } plan ? plan.Changes.Length + plan.Skipped.Length : snapshots.Length
    };
    public override string? TitleForHeader(UITableView tableView, nint section) => section switch
    {
        0 => "同步项目", 1 => folder?.LastPathComponent ?? "同步文件夹",
        _ => preview != null ? "本机将发生的变化" : "从文件夹接收 · 最新在前"
    };
    public override string? TitleForFooter(UITableView tableView, nint section) => section switch
    {
        0 => "只收 Mod 时保留已有配置，新装项默认停用。只收配置时按相同标识和版本匹配 config.json 和勾选状态。",
        1 => message, _ => "不会删除本机独有的模组。请在「文件」中管理旧快照，避免云盘空间不足。"
    };

    private (string Label, string Icon, Action? Tap) Row(int section, int row)
    {
        bool ready = folder != null && Scope != 0;
        if (section == 0) return row == 0 ? ("Mod 文件", "puzzlepiece.extension", null) : ("配置和启用状态", "switch.2", null);
        if (preview is { } plan)
        {
            if (section == 1) return row == 0
                ? ("确认接收", "arrow.down.doc", plan.Changes.Length == 0 ? null : () => Receive(plan))
                : ("返回快照列表", "arrow.uturn.backward", () => { preview = null; Refresh(); });
            return row < plan.Changes.Length ? (plan.Changes[row], "arrow.right", null) :
                (plan.Skipped[row - plan.Changes.Length], "minus.circle", null);
        }
        if (section == 1) return row switch
        {
            0 => ("选择同步文件夹", "folder", PickFolder),
            1 => ("发送本机快照", "arrow.up.doc", ready ? Send : null),
            _ => ("刷新快照列表", "arrow.clockwise", folder != null ? Refresh : null)
        };
        return (SnapshotLabel(snapshots[row]), "doc.zipper", ready ? () => Compare(snapshots[row]) : null);
    }

    public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = tableView.DequeueReusableCell("Sync") ?? new UITableViewCell(UITableViewCellStyle.Default, "Sync");
        int section = indexPath.Section, row = indexPath.Row;
        var info = Row(section, row);
        var content = cell.DefaultContentConfiguration;
        content.Text = info.Label;
        content.TextProperties.NumberOfLines = 0;
        content.Image = UIImage.GetSystemImage(info.Icon);
        bool active = info.Tap != null && running == null;
        content.TextProperties.Color = active ? UIColor.SystemBlue :
            section == 0 || section == 2 && preview != null ? UIColor.Label : UIColor.SecondaryLabel;
        cell.AccessoryView = section == 0 ? row == 0 ? mods : settings : null;
        cell.SelectionStyle = active ? UITableViewCellSelectionStyle.Default : UITableViewCellSelectionStyle.None;
        cell.ContentConfiguration = content;
        return cell;
    }

    public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        tableView.DeselectRow(indexPath, true);
        if (running == null) Row(indexPath.Section, indexPath.Row).Tap?.Invoke();
    }
}
