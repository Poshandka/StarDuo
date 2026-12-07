using Foundation;
using UIKit;

namespace StarDuo.ModManagement;

internal sealed class ModGroupPicker : UITableViewController
{
    private readonly (string Name, FileAttributes Attributes)[] items;
    private readonly HashSet<int> checkedRows = [];
    private readonly TaskCompletionSource<int[]?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly UIBarButtonItem confirm, selectAll;
    private int[]? result;
    private bool closing;

    private ModGroupPicker(string? folder, (string Name, FileAttributes Attributes)[] items) : base(UITableViewStyle.InsetGrouped)
    {
        this.items = items;
        Title = "选择要导入的 Mod";
        NavigationItem.Prompt = folder;
        NavigationItem.LeftBarButtonItem = new UIBarButtonItem("取消", UIBarButtonItemStyle.Plain, (_, _) => Close(null));
        confirm = new UIBarButtonItem("导入", UIBarButtonItemStyle.Done, (_, _) => Close(checkedRows.Order().ToArray()))
            { Enabled = false, AccessibilityIdentifier = "StarDuoModGroupConfirm" };
        selectAll = new UIBarButtonItem("全选", UIBarButtonItemStyle.Plain, (_, _) =>
        {
            if (checkedRows.Count == items.Length) checkedRows.Clear();
            else checkedRows.UnionWith(Enumerable.Range(0, items.Length));
            UpdateButtons();
            TableView.ReloadData();
        }) { AccessibilityIdentifier = "StarDuoModGroupSelectAll" };
        NavigationItem.RightBarButtonItems = [confirm, selectAll];
    }

    internal static async Task<int[]?> Choose(UIViewController owner, UIDocumentPickerViewController files,
        string? folder, (string Name, FileAttributes Attributes)[] items)
    {
        if (files.PresentingViewController is not null)
        {
            if (files.IsBeingDismissed && files.GetTransitionCoordinator() is { } transition)
            {
                var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (transition.AnimateAlongsideTransition(null, _ => dismissed.TrySetResult())) await dismissed.Task;
            }
            if (files.PresentingViewController is not null) await files.DismissViewControllerAsync(false);
        }
        if (owner.ViewIfLoaded?.Window is null) return null;
        var list = new ModGroupPicker(folder, items);
        var navigation = new UINavigationController(list) { ModalPresentationStyle = UIModalPresentationStyle.FormSheet };
        owner.PresentViewController(navigation, true, null);
        return await list.completion.Task;
    }

    public override nint RowsInSection(UITableView tableView, nint section) => items.Length;

    public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = tableView.DequeueReusableCell("ModSource") ?? new UITableViewCell(UITableViewCellStyle.Default, "ModSource");
        var item = items[indexPath.Row];
        bool folder = item.Attributes.HasFlag(FileAttributes.Directory);
        var content = cell.DefaultContentConfiguration;
        content.Text = item.Name;
        content.TextProperties.NumberOfLines = 2;
        content.Image = UIImage.GetSystemImage(folder ? "folder" : "doc.zipper");
        cell.ContentConfiguration = content;
        cell.AccessibilityLabel = item.Name;
        cell.AccessibilityValue = folder ? "文件夹" : "ZIP";
        cell.Accessory = checkedRows.Contains(indexPath.Row) ? UITableViewCellAccessory.Checkmark : UITableViewCellAccessory.None;
        cell.AccessibilityTraits = checkedRows.Contains(indexPath.Row) ? UIAccessibilityTrait.Button | UIAccessibilityTrait.Selected : UIAccessibilityTrait.Button;
        return cell;
    }

    public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        tableView.DeselectRow(indexPath, false);
        if (!checkedRows.Add(indexPath.Row)) checkedRows.Remove(indexPath.Row);
        UpdateButtons();
        tableView.ReloadRows([indexPath], UITableViewRowAnimation.None);
    }

    private void UpdateButtons()
    {
        confirm.Enabled = checkedRows.Count > 0;
        confirm.Title = checkedRows.Count == 0 ? "导入" : $"导入（{checkedRows.Count}）";
        selectAll.Title = checkedRows.Count == items.Length ? "取消全选" : "全选";
    }

    private void Close(int[]? selection)
    {
        if (closing) return;
        closing = true;
        result = selection;
        DismissViewController(true, () => completion.TrySetResult(result));
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        // A swipe dismisses the sheet without invoking either navigation button.
        if (!closing && (NavigationController?.IsBeingDismissed == true || NavigationController?.PresentingViewController is null))
            completion.TrySetResult(null);
    }
}
