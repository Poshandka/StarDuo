using Foundation;
using StarDuo.ModLibrary;
using UIKit;
using UniformTypeIdentifiers;

namespace StarDuo.ModManagement;

/// <summary>Preview one immutable report. Only a tap on Share creates a file.</summary>
public sealed class StartupReportController : UIViewController
{
    private readonly UITextView preview = new()
    {
        AccessibilityIdentifier = "StarDuoStartupReportText",
        TranslatesAutoresizingMaskIntoConstraints = false,
        Editable = false, Selectable = true, DataDetectorTypes = UIDataDetectorType.None,
        Font = UIFont.GetMonospacedSystemFont(14, UIFontWeight.Regular),
        Text = "正在生成报告…"
    };
    private readonly UIBarButtonItem share;
    private readonly UIBarButtonItem? systemLog;
    private string? report, original;

    internal static void Open(UIViewController owner, ModDiagnostics diagnostics, string? startupError = null)
    {
        if (owner.NavigationController is not { } navigation || navigation.TopViewController != owner ||
            owner.PresentedViewController is not null) return;
        var page = new StartupReportController();
        navigation.PushViewController(page, true);
        _ = page.Generate(diagnostics, startupError);
    }

    public static UINavigationController Feedback(ModDiagnostics diagnostics, Action close)
    {
        var page = new StartupReportController(close);
        var navigation = new UINavigationController(page);
        _ = page.Generate(diagnostics, null);
        return navigation;
    }

    private readonly bool feedback;

    private StartupReportController(Action? close = null)
    {
        feedback = close != null;
        Title = feedback ? "日志与反馈" : "启动报告预览";
        if (close != null)
            NavigationItem.LeftBarButtonItem = new UIBarButtonItem("完成", UIBarButtonItemStyle.Plain,
                (_, _) => close()) { AccessibilityIdentifier = "StarDuoFeedbackClose" };
        share = new UIBarButtonItem("分享", UIBarButtonItemStyle.Plain, (_, _) => Share())
        {
            AccessibilityIdentifier = "StarDuoStartupReportShare",
            Enabled = false
        };
        if (feedback)
        {
            systemLog = new UIBarButtonItem("系统日志", UIBarButtonItemStyle.Plain, (_, _) => ChooseSystemLog())
            { AccessibilityIdentifier = "StarDuoFeedbackSystemLog", Enabled = false };
            NavigationItem.RightBarButtonItems = [share, systemLog];
        }
        else NavigationItem.RightBarButtonItem = share;
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;
        var notice = new UILabel
        {
            TranslatesAutoresizingMaskIntoConstraints = false,
            Font = UIFont.PreferredFootnote ?? UIFont.SystemFontOfSize(13), TextColor = UIColor.SecondaryLabel, Lines = 0,
            Text = feedback
                ? "分享只生成一份 TXT，不会自动上传。闪退时可从「设置 → 隐私与安全性 → 分析与改进 → 分析数据」将对应的 JetsamEvent 或 PcCoreHost 存到「文件」，再点「系统日志」选取，仅添加本应用的摘要。"
                : "含设备型号、系统版本和 Mod 清单，请先核对。不会自动上传。点「分享」可发送或存储到文件。"
        };
        View.AddSubviews(notice, preview);
        var safe = View.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints([
            notice.TopAnchor.ConstraintEqualTo(safe.TopAnchor, 12),
            notice.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 16),
            notice.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -16),
            preview.TopAnchor.ConstraintEqualTo(notice.BottomAnchor, 8),
            preview.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 12),
            preview.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -12),
            preview.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor)
        ]);
    }

    private async Task Generate(ModDiagnostics diagnostics, string? startupError)
    {
        try
        {
            var bundle = NSBundle.MainBundle;
            string version = bundle.ObjectForInfoDictionary("CFBundleShortVersionString")?.ToString() ?? "";
            string build = bundle.ObjectForInfoDictionary("CFBundleVersion")?.ToString() ?? "";
            string system = UIDevice.CurrentDevice.SystemVersion;
            string model = UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Pad ? "iPad" : "iPhone";
            string text = await Task.Run(() => diagnostics.ExportStartupReport(version, build, system, model, startupError));
            if (NavigationController?.TopViewController != this) return;
            preview.Text = report = original = text;
            if (systemLog != null) systemLog.Enabled = true;
            share.Enabled = true;
        }
        catch
        {
            preview.Text = "无法生成启动报告，请返回后重试。";
        }
    }

    private bool CanPresent => NavigationController?.TopViewController == this &&
        ViewIfLoaded?.Window is not null && PresentedViewController is null && !IsMovingFromParentViewController;

    private async void ChooseSystemLog()
    {
        if (!CanPresent || systemLog?.Enabled != true || original is not { } text) return;
        if (report != original)
        {
            preview.Text = report = original;
            systemLog.Title = "系统日志";
            return;
        }
        share.Enabled = systemLog.Enabled = false;
        try
        {
            var result = new TaskCompletionSource<NSUrl?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var picker = new UIDocumentPickerViewController([UTTypes.Data], asCopy: false)
                { AllowsMultipleSelection = false, ShouldShowFileExtensions = true };
            picker.WasCancelled += (_, _) => result.TrySetResult(null);
            picker.DidPickDocumentAtUrls += (_, args) => result.TrySetResult(args.Urls.FirstOrDefault());
            PresentViewController(picker, true, null);
            var url = await result.Task;
            await ModGroupPicker.DismissFiles(picker);
            if (url == null || !CanPresent) return;
            systemLog.Title = "读取中…";
            string combined = await Task.Run(() => ModFileAccess.Read(new ModInput(url), CancellationToken.None, (path, _) =>
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.LinkTarget != null || file.Length > AppleDiagnostic.MaxBytes)
                    throw new InvalidDataException();
                using var input = file.OpenRead();
                return AppleDiagnostic.Include(text, input);
            }));
            if (!CanPresent) return;
            preview.Text = report = combined;
            preview.ScrollRangeToVisible(new NSRange(0, 0));
        }
        catch
        {
            if (!CanPresent) return;
            var alert = UIAlertController.Create("没有添加系统日志",
                "请选含 StarDuo 或 PcCoreHost 的完整 iOS 分析记录（不超过 8 MiB）。原反馈仍可分享。", UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
            PresentViewController(alert, true, null);
        }
        finally
        {
            systemLog.Title = report == original ? "系统日志" : "移除摘要";
            share.Enabled = systemLog.Enabled = true;
        }
    }

    private async void Share()
    {
        if (!CanPresent || !share.Enabled || report is not { } text) return;
        share.Enabled = false;
        if (systemLog != null) systemLog.Enabled = false;
        string? file = null;
        try
        {
            file = await Task.Run(() => WriteReport(text, feedback));
            if (!CanPresent) return;
            using var url = NSUrl.FromFilename(file);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sheet = new UIActivityViewController([url], null);
            if (sheet.PopoverPresentationController is { } popover) popover.SourceItem = share;
            sheet.CompletionWithItemsHandler = (_, _, _, error) => done.TrySetResult(error is null);
            PresentViewController(sheet, true, null);
            // UIKit may defer presentation. PresentingViewController can still
            // be null here for a successful share, including after relaunch.
            // Both completion and cancellation release the URL via the handler.
            if (!await done.Task) ShowShareError();
        }
        catch { ShowShareError(); }
        finally
        {
            if (file is not null) await Task.Run(() => DeleteReport(file));
            if (systemLog != null) systemLog.Enabled = true;
            share.Enabled = true;
        }
    }

    private void ShowShareError()
    {
        if (!CanPresent) return;
        var alert = UIAlertController.Create("无法导出报告", "请检查可用存储空间或稍后重试。", UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("好", UIAlertActionStyle.Default, null));
        PresentViewController(alert, true, null);
    }

    private static string WriteReport(string text, bool feedback)
    {
        string folder = Directory.CreateTempSubdirectory("StarDuo-").FullName;
        string file = Path.Combine(folder, feedback ? "StarDuo-反馈报告.txt" : "StarDuo-启动报告.txt");
        try
        {
            File.WriteAllText(file, text, new System.Text.UTF8Encoding(false, true));
            return file;
        }
        catch { DeleteReport(file); throw; }
    }

    private static void DeleteReport(string file)
    {
        try
        {
            File.Delete(file);
            Directory.Delete(Path.GetDirectoryName(file)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
