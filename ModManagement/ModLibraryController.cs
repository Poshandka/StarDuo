using Foundation;
using StarDuo.ModLibrary;
using UIKit;
using CoreGraphics;
using System.Runtime.InteropServices;
using UniformTypeIdentifiers;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

/// <summary>Edits next-launch selections. Loaded mod assemblies are never hot-unloaded.</summary>
public sealed class ModLibraryController : UITableViewController
{
    private readonly Library library;
    private readonly Action start;
    private readonly bool gameRunning;
    private readonly ModDiagnostics? diagnostics;
    private readonly Action? diagnose;
    private ModState[] rows = [];
    private string? expanded;
    private UIImage? expandedPreview;
    [DllImport("__Internal",EntryPoint="starduo_create_mod_preview")]
    private static extern IntPtr CreatePreview(string path,int crop);
    private UIBarButtonItem? importButton, startButton;
    private bool busy;
    private UIDocumentPickerViewController? picker;

    public ModLibraryController(Library library, Action start, bool gameRunning = false,
        ModDiagnostics? diagnostics = null, Action? diagnose = null) : base(UITableViewStyle.InsetGrouped)
    {
        this.library = library;
        this.start = start;
        this.gameRunning = gameRunning;
        this.diagnostics = diagnostics; this.diagnose = diagnose;
        Title = "Mod 管理";
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        TableView.Source = new Source(this);
        TableView.AccessibilityIdentifier = "StarDuoModLibrary";
        TableView.RowHeight = UITableView.AutomaticDimension;
        TableView.EstimatedRowHeight = 76;
        importButton = new UIBarButtonItem("导入 ZIP", UIBarButtonItemStyle.Plain, (_, _) => PickArchives());
        startButton = new UIBarButtonItem(gameRunning ? "完成" : "开始游戏", UIBarButtonItemStyle.Done, async (_, _) =>
        {
            if (gameRunning) start();
            else await Start();
        });
        startButton.AccessibilityIdentifier = "StarDuoModLibraryDone";
        NavigationItem.LeftBarButtonItem = importButton;
        if (diagnose is null) NavigationItem.RightBarButtonItem = startButton;
        else
        {
            var diagnosis = new UIBarButtonItem("启动诊断", UIBarButtonItemStyle.Plain, (_, _) => diagnose());
            diagnosis.AccessibilityIdentifier = "StarDuoModStartupDiagnostics";
            NavigationItem.RightBarButtonItems = [startButton, diagnosis];
        }
        Reload();
    }

    private void Reload()
    {
        rows = library.GetStates().OrderBy(row => row.Package.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        TableView.ReloadData();
    }

    private void PickArchives()
    {
        picker = new UIDocumentPickerViewController([UTTypes.Zip], asCopy: true) { AllowsMultipleSelection = true };
        picker.DidPickDocumentAtUrls += async (_, args) =>
        {
            await Perform(async () =>
            {
                foreach (var url in args.Urls)
                {
                    bool access = url.StartAccessingSecurityScopedResource();
                    try
                    {
                        await Task.Run(() =>
                        {
                            using var file = File.OpenRead(url.Path ?? throw new IOException("The selected file has no local path."));
                            library.ImportZip(file);
                        });
                    }
                    finally { if (access) url.StopAccessingSecurityScopedResource(); }
                }
            });
        };
        PresentViewController(picker, true, null);
    }

    private Task Start()
    {
        // The host owns activation and its durable launch guard, so failures
        // reach the recovery screen instead of an isolated import alert.
        if (!busy) start();
        return Task.CompletedTask;
    }

    private async Task Perform(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        if (importButton is not null) importButton.Enabled = false;
        if (startButton is not null) startButton.Enabled = false;
        TableView.UserInteractionEnabled = false;
        try { await work(); }
        catch (Exception error)
        {
            var alert = UIAlertController.Create("无法完成 Mod 操作", error.Message, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            PresentViewController(alert, true, null);
        }
        finally
        {
            busy = false;
            if (importButton is not null) importButton.Enabled = true;
            if (startButton is not null) startButton.Enabled = true;
            TableView.UserInteractionEnabled = true;
            Reload();
        }
    }

    private sealed class Source(ModLibraryController owner) : UITableViewSource
    {
        public override nint RowsInSection(UITableView tableView, nint section) => owner.rows.Length;
        public override string TitleForHeader(UITableView tableView, nint section) => owner.rows.Length == 0 ? "尚未导入 Mod" : "已导入的 Mod";
        public override string TitleForFooter(UITableView tableView, nint section) =>
            "导入作者发布的 Mod ZIP。开关和删除在下次启动游戏时生效，依赖项会一起调整。勾选表示选择加载，实际兼容情况以游戏内加载结果为准。待删除项目可点按撤销。";
        public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
        {
            var state = owner.rows[indexPath.Row];
            var package = state.Package;
            var cell = new UITableViewCell(UITableViewCellStyle.Subtitle, null);
            var content = UIListContentConfiguration.SubtitleCellConfiguration;
            content.Text = package.Name + "  " + package.Version;
            content.SecondaryText = package.PendingDelete ? "待删除 · 重启后移除，点按可撤销"
                : owner.gameRunning && state.RequiresRestart ? package.Enabled ? "待启用 · 重启游戏后生效" : "待停用 · 重启游戏后生效"
                : package.Enabled ? owner.gameRunning ? "本次启动已选用" : "已勾选 · 启动游戏时加载" : "已停用";
            if ((owner.diagnostics?.Current ?? owner.diagnostics?.Previous) is { } launch)
            {
                var actual = ModDiagnosticView.Describe(package, launch);
                content.SecondaryText += "\n" + (owner.diagnostics?.Current is null ? "上次：" : "本次：") + actual.Label;
                if (actual.IsError) content.SecondaryText += "\n" + actual.Reason;
            }
            var info=owner.library.GetPresentation(package);
            if(info.Description.Length>0)content.SecondaryText=info.Description+"\n"+content.SecondaryText;
            if(owner.expanded==package.Key&&owner.expandedPreview!=null){
                content.Image=owner.expandedPreview;
                content.ImageProperties.MaximumSize=new CGSize(96,84);
                content.SecondaryText+="\n"+info.Preview?.Caption;
            }
            content.SecondaryTextProperties.NumberOfLines = 0;
            cell.ContentConfiguration = content;
            cell.SelectionStyle = package.PendingDelete||info.Preview!=null ? UITableViewCellSelectionStyle.Default : UITableViewCellSelectionStyle.None;
            var toggle = new UISwitch { On = package.Enabled && !package.PendingDelete, Enabled = !package.PendingDelete };
            toggle.AccessibilityLabel = package.Name + " 启用";
            toggle.AccessibilityIdentifier = "StarDuoModToggle." + package.UniqueID;
            cell.AccessibilityIdentifier = "StarDuoModRow." + package.UniqueID;
            toggle.ValueChanged += async (_, _) => await owner.Perform(() =>
            {
                owner.library.SetEnabled(package.UniqueID, toggle.On);
                return Task.CompletedTask;
            });
            cell.AccessoryView = toggle;
            return cell;
        }
        public override bool CanEditRow(UITableView tableView, NSIndexPath indexPath) => !owner.rows[indexPath.Row].Package.PendingDelete;
        public override void CommitEditingStyle(UITableView tableView, UITableViewCellEditingStyle editingStyle, NSIndexPath indexPath)
        {
            if (editingStyle != UITableViewCellEditingStyle.Delete) return;
            string id = owner.rows[indexPath.Row].Package.UniqueID;
            _ = owner.Perform(() => { owner.library.Remove(id); return Task.CompletedTask; });
        }
        public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
        {
            var package = owner.rows[indexPath.Row].Package;
            if (package.PendingDelete)
                _ = owner.Perform(() => { owner.library.UndoRemove(package.UniqueID); return Task.CompletedTask; });
            else if(owner.library.GetPresentation(package).Preview is {} art){
                owner.expandedPreview?.Dispose();owner.expandedPreview=null;
                owner.expanded=owner.expanded==package.Key?null:package.Key;
                if(owner.expanded!=null&&CreatePreview(art.File,art.Crop) is var handle&&handle!=IntPtr.Zero){
                    using var image=ObjCRuntime.Runtime.GetINativeObject<CGImage>(handle,true);
                    if(image!=null)owner.expandedPreview=UIImage.FromImage(image);
                }
                tableView.ReloadData();
            }
        }
    }
}
