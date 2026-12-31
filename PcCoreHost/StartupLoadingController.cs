using CoreAnimation;
using CoreGraphics;
using Foundation;
using StarDuo.ModLibrary;
using UIKit;

// Core Animation owns the artwork and digit strips while synchronous SMAPI
// code owns the main thread. Only actual loader notifications move the bar.
internal sealed class StartupLoadingController : UIViewController
{
    private readonly bool pond = Random.Shared.Next(2) == 1;
    private LoadingScene? scene;
    private readonly UILabel message = Label(18, UIFontWeight.Bold);
    private readonly UILabel phase = Label(15, UIFontWeight.Medium);
    private readonly UILabel hint = Label(14, UIFontWeight.Regular);
    private readonly UIProgressView progress = new(UIProgressViewStyle.Default);
    private readonly UIView clock = new();
    private readonly List<(UIView strip, CAKeyFrameAnimation animation)> digits = [];
    private readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    private StartupTrail? trail;
    private bool copying;
    internal string Theme => scene is null ? "plain" : pond ? "pond" : "sky";
    private UIColor Ink => pond ? UIColor.FromRGB(16, 60, 80) : UIColor.FromRGB(237, 236, 255);

    private static UILabel Label(int size, UIFontWeight weight) => new() {
        TextAlignment = UITextAlignment.Center, TextColor = UIColor.FromRGB(194, 225, 222),
        Font = UIFont.SystemFontOfSize(size, weight) ?? UIFont.PreferredBody!, AdjustsFontSizeToFitWidth = true, MinimumScaleFactor = .7f
    };

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = pond ? UIColor.FromRGB(119, 216, 225) : UIColor.FromRGB(17, 18, 53);
        message.AccessibilityIdentifier = "StarDuoLoadingMessage";
        message.TextColor = pond ? Ink : UIColor.FromRGB(255, 241, 203);
        phase.TextColor = Ink;
        message.Lines = 2;
        phase.AccessibilityIdentifier = "StarDuoLoadingPhase";
        hint.AccessibilityIdentifier = "StarDuoLoadingWait";
        hint.TextColor = UIColor.FromRGB(255, 225, 167);
        hint.BackgroundColor = UIColor.FromRGBA(19, 27, 53, 230);
        hint.Layer.CornerRadius = 8;
        hint.ClipsToBounds = true;
        hint.Lines = 2;
        hint.Text = $"这一步已等待 {ModDiagnostics.StartupWaitSeconds} 秒，可以继续等候。\n若一直无进展，重开后在「日志与反馈」导出报告。";
        hint.Alpha = 0;
        progress.ProgressTintColor = UIColor.FromRGB(142, 229, 167);
        progress.TrackTintColor = UIColor.FromRGB(55, 95, 111);
        progress.Hidden = true;
        View.AddSubviews(message, phase, progress, clock, hint);
        clock.ClipsToBounds = true;
        clock.AccessibilityElementsHidden = true;
        var separator = Label(15, UIFontWeight.Semibold);
        separator.Frame = new CGRect(24, 0, 8, 22);
        separator.Text = ":";
        separator.TextColor = Ink;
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
            digit.TextColor = Ink;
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
        scene?.Layout(View.Bounds);
        double width = Math.Max(0, Math.Min(480, area.Width - 24d));
        double center = area.GetMidX();
        double x = center - width / 2;
        double gap = Math.Clamp(Math.Min(area.Height * .09, area.Width * .11), 24, 86);
        double y = Math.Min(area.GetMaxY() - 126d, View.Bounds.GetMidY() + gap);
        message.Frame = new CGRect(x, y, width, 44);
        LayoutPhase();
        progress.Frame = new CGRect(x + width * .15, y + 71, width * .7, 3);
        hint.Frame = new CGRect(x, y + 80, width, 44);
    }

    private void LayoutPhase()
    {
        var row = message.Frame;
        double label = Math.Min(Math.Max(0, row.Width - 70d), Math.Ceiling(phase.IntrinsicContentSize.Width) + 2);
        double left = row.GetMidX() - (label + 70) / 2;
        phase.Frame = new CGRect(left, row.GetMaxY(), label, 22);
        clock.Frame = new CGRect(left + label + 14, row.GetMaxY(), 56, 22);
    }

    // The same controller may back the native launcher before "play".
    // Don't load artwork until the user starts the game.
    internal void BeginLaunch()
    {
        if (trail != null) return;
        trail = new StartupTrail(pond);
        scene = LoadingScene.Open(View!.Layer, pond);
        scene?.Layout(View.Bounds);
        copying = false;
    }

    public override void DidReceiveMemoryWarning()
    {
        base.DidReceiveMemoryWarning();
        ReleaseArtwork();
    }

    private void ReleaseArtwork()
    {
        scene?.Dispose();
        scene = null;
    }

    internal void Activated() { trail?.Activated(); Move(); }
    internal void Verified() { trail?.Verified(); Move(); }
    internal void CoreLoaded(bool withMods) { trail?.CoreLoaded(withMods); Move(); }
    internal void Initialized() { trail?.Initialized(); Move(); }
    internal void FirstDraw()
    {
        if (trail == null) return;
        trail.FirstDraw();
        // The game can dismiss the window in this very frame.
        scene?.Advance(trail.Position, animated: false);
    }

    private void Move()
    {
        if (trail != null) scene?.Advance(trail.Position);
    }

    internal void Remember(string id, string name)
    {
        if (id.Length > 0 && !string.IsNullOrWhiteSpace(name))
            names[id] = name[..Math.Min(100, name.Length)].Replace('\n', ' ').Replace('\r', ' ');
    }

    internal void BeginItem(LaunchWork work, ModLaunchRecord record)
    {
        if (trail == null) return;
        string label = names.GetValueOrDefault(work.Id, work.Id);
        trail.Begin(work.Stage, record.Mods);
        if (work.Stage == "launched")
        {
            Show(label, null, $"正在执行启动回调  ·  第 {trail.Count + 1} 项");
            return;
        }
        string action = work.Stage == "assembly" ? "正在加载" : "正在初始化";
        if (trail.Count < trail.Total)
            Show(label, (double)trail.Count / trail.Total, $"{action}  ·  {trail.Count + 1} / {trail.Total}");
        else Show(label, null, action);
    }

    internal void EndItem(LaunchWork work)
    {
        trail?.End(work.Stage);
        Show(work.Stage == "launched" ? "正在准备游戏画面…" : "正在准备模组…");
    }

    public void Show(string text, double? fraction = null, string? detail = null)
    {
        _ = View;
        bool files = fraction.HasValue && detail == null;
        bool update = files && copying && message.Text == text;
        copying = files;
        if (files) trail?.Files(fraction!.Value);
        Move();
        progress.Hidden = fraction is null;
        if (fraction.HasValue)
        {
            progress.Progress = (float)Math.Clamp(fraction.Value, 0, 1);
            if (files) detail = $"资源文件  ·  {(int)(100 * progress.Progress)}%";
        }
        phase.Text = detail ?? "已等待";
        LayoutPhase();
        if (update) return; // A burst of file copies must not reset the timer.
        message.Text = text;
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
        ReleaseArtwork();
        trail = null;
        copying = false;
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
