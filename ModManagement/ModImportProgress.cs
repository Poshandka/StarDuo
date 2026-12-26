using System.Diagnostics;
using Foundation;
using UIKit;

namespace StarDuo.ModManagement;

// The system owns Files. Cover only our own window after Files returns its URLs.
internal sealed class ModImportProgress : IDisposable
{
    private readonly UIView cover;
    private readonly NSTimer timer;

    internal ModImportProgress(UIWindow window, ModImportBatch batch, CancellationTokenSource stop)
    {
        cover = new UIView(window.Bounds)
        {
            AutoresizingMask = UIViewAutoresizing.FlexibleDimensions,
            BackgroundColor = UIColor.Black.ColorWithAlpha(0.32f),
            AccessibilityViewIsModal = true
        };
        var title = new UILabel { Font = UIFont.PreferredHeadline ?? UIFont.SystemFontOfSize(15)!, TextAlignment = UITextAlignment.Center };
        var name = new UILabel
        {
            Font = UIFont.PreferredSubheadline ?? UIFont.SystemFontOfSize(15)!, TextAlignment = UITextAlignment.Center, Lines = 2,
            LineBreakMode = UILineBreakMode.MiddleTruncation, AccessibilityIdentifier = "StarDuoModImportName"
        };
        var bar = new UIProgressView(UIProgressViewStyle.Default) { AccessibilityIdentifier = "StarDuoModImportProgress" };
        var status = new UILabel
        {
            Font = UIFont.PreferredFootnote ?? UIFont.SystemFontOfSize(15)!, TextAlignment = UITextAlignment.Center,
            TextColor = UIColor.SecondaryLabel, Lines = 2, AccessibilityIdentifier = "StarDuoModImportStatus"
        };
        var cancel = UIButton.FromType(UIButtonType.System);
        cancel.SetTitle("取消导入", UIControlState.Normal);
        cancel.AccessibilityIdentifier = "StarDuoModImportCancel";
        cancel.HeightAnchor.ConstraintGreaterThanOrEqualTo(44).Active = true;
        cancel.TouchUpInside += (_, _) =>
        {
            cancel.Enabled = false;
            cancel.SetTitle("正在取消…", UIControlState.Normal);
            _ = stop.CancelAsync();
        };
        var card = new UIStackView([title, name, bar, status, cancel])
        {
            TranslatesAutoresizingMaskIntoConstraints = false, Axis = UILayoutConstraintAxis.Vertical,
            BackgroundColor = UIColor.SecondarySystemGroupedBackground, Spacing = 12,
            LayoutMarginsRelativeArrangement = true, LayoutMargins = new UIEdgeInsets(20, 20, 6, 20)
        };
        card.Layer.CornerRadius = 18;
        cover.AddSubview(card);
        window.AddSubview(cover);
        var width = card.WidthAnchor.ConstraintEqualTo(356);
        width.Priority = 999;
        NSLayoutConstraint.ActivateConstraints([width,
            card.LeadingAnchor.ConstraintGreaterThanOrEqualTo(cover.SafeAreaLayoutGuide.LeadingAnchor, 14),
            card.TrailingAnchor.ConstraintLessThanOrEqualTo(cover.SafeAreaLayoutGuide.TrailingAnchor, -14),
            card.CenterXAnchor.ConstraintEqualTo(cover.CenterXAnchor), card.CenterYAnchor.ConstraintEqualTo(cover.CenterYAnchor)]);
        void Refresh()
        {
            var p = batch.Current;
            title.Text = p.Stage;
            name.Text = p.Name;
            bar.Progress = (float)p.Done / Math.Max(1, p.Total);
            int seconds = (int)Stopwatch.GetElapsedTime(p.Started).TotalSeconds;
            string wait = seconds >= 2 ? $" · 已用 {seconds} 秒" : "";
            if (seconds >= 5 && p.Stage.StartsWith("读取", StringComparison.Ordinal))
                wait += $"\n连续 {ModFileAccess.IdleSeconds} 秒无进度会跳过，可稍后重试";
            status.Text = $"已处理 {p.Done} / {p.Total} · 失败 {p.Failed}{wait}";
            cancel.Enabled = !stop.IsCancellationRequested && p.Stage != "刷新模组列表";
        }
        Refresh();
        timer = NSTimer.CreateRepeatingScheduledTimer(0.1, _ => Refresh());
    }

    public void Dispose()
    {
        timer.Invalidate();
        timer.Dispose();
        cover.RemoveFromSuperview();
        cover.Dispose();
    }
}
