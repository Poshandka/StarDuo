using CoreAnimation;
using CoreGraphics;
using Foundation;
using StarDuo.ModLibrary;
using UIKit;

// Core Animation owns the artwork and digit strips while synchronous SMAPI
// code owns the main thread. Only actual loader notifications move the bar.
internal sealed class StartupLoadingController : UIViewController
{
    private readonly CAGradientLayer sky = new();
    private readonly SproutScene scene = new();
    private readonly UILabel message = Label(22, UIFontWeight.Bold);
    private readonly UILabel phase = Label(15, UIFontWeight.Medium);
    private readonly UILabel hint = Label(14, UIFontWeight.Regular);
    private readonly UIProgressView progress = new(UIProgressViewStyle.Default);
    private readonly UIView clock = new();
    private readonly List<(UIView strip, CAKeyFrameAnimation animation)> digits = [];
    private readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    private int entries, callbacks;

    private static UILabel Label(int size, UIFontWeight weight) => new() {
        TextAlignment = UITextAlignment.Center, TextColor = UIColor.FromRGB(194, 225, 222),
        Font = UIFont.SystemFontOfSize(size, weight) ?? UIFont.PreferredBody, AdjustsFontSizeToFitWidth = true, MinimumScaleFactor = .7f
    };

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        sky.Colors = [UIColor.FromRGB(13, 23, 55).CGColor, UIColor.FromRGB(26, 70, 86).CGColor];
        View!.Layer.AddSublayer(sky);
        message.AccessibilityIdentifier = "StarDuoLoadingMessage";
        message.TextColor = UIColor.FromRGB(255, 241, 203);
        message.Lines = 2;
        phase.AccessibilityIdentifier = "StarDuoLoadingPhase";
        hint.AccessibilityIdentifier = "StarDuoLoadingWait";
        hint.TextColor = UIColor.FromRGB(255, 214, 147);
        hint.Lines = 2;
        hint.Text = $"这一步已等待 {ModDiagnostics.StartupWaitSeconds} 秒，可以继续等候。\n若一直无进展，重开后在「日志与反馈」导出报告。";
        hint.Alpha = 0;
        progress.ProgressTintColor = UIColor.FromRGB(142, 229, 167);
        progress.TrackTintColor = UIColor.FromRGB(55, 95, 111);
        progress.Hidden = true;
        View.AddSubviews(scene, message, phase, progress, clock, hint);
        clock.ClipsToBounds = true;
        clock.AccessibilityElementsHidden = true;
        var separator = Label(15, UIFontWeight.Semibold);
        separator.Frame = new CGRect(24, 0, 8, 22);
        separator.Text = ":";
        clock.AddSubview(separator);
        AddDigit(0, 10, 600);
        AddDigit(12, 10, 60);
        AddDigit(32, 6, 10);
        AddDigit(44, 10, 1);
    }

    private void AddDigit(int x, int count, int seconds)
    {
        var strip = new UIView(new CGRect(x, 0, 12, count * 22));
        for (int i = 0; i < count; ++i)
        {
            var digit = Label(15, UIFontWeight.Semibold);
            digit.Text = i.ToString();
            digit.Frame = new CGRect(0, i * 22, 12, 22);
            strip.AddSubview(digit);
        }
        var animation = CAKeyFrameAnimation.FromKeyPath("transform.translation.y");
        animation.Values = Enumerable.Range(0, count).Select(i => (NSObject)NSNumber.FromInt32(-22 * i)).ToArray();
        animation.CalculationMode = CAAnimation.AnimationDiscrete;
        animation.Duration = seconds * count;
        animation.RepeatCount = float.PositiveInfinity;
        clock.AddSubview(strip);
        digits.Add((strip, animation));
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var area = View!.SafeAreaLayoutGuide.LayoutFrame;
        var width = (System.Runtime.InteropServices.NFloat)Math.Min(440, Math.Max(0, (double)area.Width - 24));
        var x = area.GetMidX() - width / 2;
        var y = area.GetMidY();
        sky.Frame = View.Bounds;
        scene.Center = new CGPoint(area.GetMidX(), y - 79);
        message.Frame = new CGRect(x, y - 20, width, 54);
        phase.Frame = new CGRect(x, y + 38, width, 22);
        progress.Frame = new CGRect(x + width * .12f, y + 72, width * .76f, 4);
        clock.Frame = new CGRect(area.GetMidX() - 28, y + 82, 56, 22);
        hint.Frame = new CGRect(x, y + 108, width, 44);
    }

    internal void Remember(string id, string name)
    {
        if (id.Length > 0 && !string.IsNullOrWhiteSpace(name))
            names[id] = name[..Math.Min(100, name.Length)].Replace('\n', ' ').Replace('\r', ' ');
    }

    internal void BeginItem(LaunchWork work, ModLaunchRecord record)
    {
        string label = names.GetValueOrDefault(work.Id, work.Id);
        var mods = record.Mods;
        if (work.Stage == "launched")
        {
            Show(label, null, $"正在执行启动回调  ·  第 {++callbacks} 项");
            return;
        }
        bool assembly = work.Stage == "assembly";
        if (!assembly && entries == 0) entries = mods.Count(m => m.State == "assembly-loaded");
        int total = assembly ? mods.Count(m => m.State is "found" or "assembly-loaded" or "content-pack") : entries;
        int left = mods.Count(m => m.State == (assembly ? "found" : "assembly-loaded"));
        string action = assembly ? "正在加载" : "正在初始化";
        if (left > 0 && left <= total)
            Show(label, (double)(total - left) / total, $"{action}  ·  {total - left + 1} / {total}");
        else Show(label, null, action);
    }

    public void Show(string text, double? fraction = null, string? detail = null)
    {
        _ = View;
        // Resource-copy callbacks can arrive in bursts on the main queue.
        // The bar changes, but the phase and elapsed clock are identical.
        if (fraction.HasValue && detail == null && message.Text == text && !progress.Hidden)
        {
            progress.Progress = (float)Math.Clamp(fraction.Value, 0, 1);
            return;
        }
        message.Text = text;
        phase.Text = detail ?? "";
        progress.Hidden = fraction is null;
        if (fraction.HasValue) progress.Progress = (float)Math.Clamp(fraction.Value, 0, 1);
        if (View!.Window != null)
        {
            RestartClock();
            View.LayoutIfNeeded();
            message.Layer.DisplayIfNeeded();
            phase.Layer.DisplayIfNeeded();
            CATransaction.Flush();
        }
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        Stop();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        RestartClock();
    }

    internal void Stop()
    {
        names.Clear();
        foreach (var (strip, _) in digits) strip.Layer.RemoveAnimation("elapsed");
        hint.Layer.RemoveAnimation("slow");
        scene.Pause();
    }

    private void RestartClock()
    {
        double start = CAAnimation.CurrentMediaTime();
        foreach (var (strip, animation) in digits)
        {
            animation.BeginTime = start;
            strip.Layer.AddAnimation(animation, "elapsed");
        }
        using var warn = CABasicAnimation.FromKeyPath("opacity");
        warn.BeginTime = start + ModDiagnostics.StartupWaitSeconds;
        warn.Duration = .2;
        warn.From = NSNumber.FromInt32(0);
        warn.To = NSNumber.FromInt32(1);
        warn.FillMode = CAFillMode.Forwards;
        warn.RemovedOnCompletion = false;
        hint.Layer.AddAnimation(warn, "slow");
    }
}
