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
    private LoadingControls? controls;
    private StartupTrail? trail;
    private Dictionary<string, string>? names;
    internal string Theme => scene is null ? "plain" : pond ? "pond" : "sky";

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = pond ? UIColor.FromRGB(119, 216, 225) : UIColor.FromRGB(17, 18, 53);
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        scene?.Layout(View!.Bounds);
        controls?.Layout(View!, scene?.CaptionBottom);
    }

    // The same controller may back the native launcher before "play".
    // Don't load artwork until the user starts the game.
    internal void BeginLaunch()
    {
        if (trail != null) return;
        trail = new StartupTrail(pond);
        var view = View!;
        scene = LoadingScene.Open(view.Layer, pond);
        scene?.Layout(view.Bounds);
        controls?.Layout(view, scene?.CaptionBottom);
    }

    public override void DidReceiveMemoryWarning()
    {
        base.DidReceiveMemoryWarning();
        ReleaseArtwork();
        controls?.Layout(View!, null);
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
        if (trail == null || id.Length == 0 || string.IsNullOrWhiteSpace(name)) return;
        names ??= new(StringComparer.OrdinalIgnoreCase);
        names[id] = name[..Math.Min(100, name.Length)].Replace('\n', ' ').Replace('\r', ' ');
    }

    internal void BeginItem(LaunchWork work, ModLaunchRecord record)
    {
        if (trail == null) return;
        string label = names?.GetValueOrDefault(work.Id) ?? work.Id;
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
        if (trail == null) return;
        trail.End(work.Stage);
        Show(work.Stage == "launched" ? "正在准备游戏画面…" : "正在准备模组…");
    }

    public void Show(string text, double? fraction = null, string? detail = null)
    {
        if (fraction.HasValue && detail == null) trail?.Files(fraction.Value);
        Move();
        var view = View!;
        controls ??= new LoadingControls(view, pond, scene?.CaptionBottom);
        controls.Show(view, text, fraction, detail);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        Stop();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        controls?.RestartClock();
    }

    internal void Stop()
    {
        names = null;
        trail = null;
        ReleaseArtwork();
        var previous = controls;
        controls = null;
        previous?.Dispose();
    }
}

// The launcher can keep its controller for the lifetime of the game.
// Only the visible loading page needs the label hierarchy and clock animations.
internal sealed class LoadingControls : IDisposable
{
    private readonly UIView details = new();
    private readonly UILabel message = Label(15, UIFontWeight.Semibold);
    private readonly UILabel phase = Label(13, UIFontWeight.Medium);
    private readonly UILabel hint = Label(14, UIFontWeight.Regular);
    private readonly UIProgressView progress = new(UIProgressViewStyle.Default);
    private readonly UIView clock = new();
    private readonly List<(UIView strip, CAKeyFrameAnimation animation)> digits = [];
    private bool copying, illustrated;
    private double started;

    private static UILabel Label(int size, UIFontWeight weight) => new() {
        TextAlignment = UITextAlignment.Center,
        Font = UIFont.SystemFontOfSize(size, weight) ?? UIFont.PreferredBody!, AdjustsFontSizeToFitWidth = true, MinimumScaleFactor = .7f
    };

    internal LoadingControls(UIView view, bool pond, double? captionBottom)
    {
        using var ink = pond ? UIColor.FromRGB(16, 60, 80) : UIColor.FromRGB(237, 236, 255);
        details.AccessibilityIdentifier = "StarDuoLoadingDetails";
        details.BackgroundColor = pond ? UIColor.FromRGBA(232, 255, 247, 225) : UIColor.FromRGBA(20, 20, 54, 214);
        details.Layer.CornerRadius = 10;
        message.AccessibilityIdentifier = "StarDuoLoadingMessage";
        message.TextColor = pond ? ink : UIColor.FromRGB(255, 241, 203);
        phase.TextColor = ink;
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
        progress.ProgressTintColor = pond ? UIColor.FromRGB(35, 127, 123) : UIColor.FromRGB(255, 217, 136);
        progress.TrackTintColor = pond ? UIColor.FromRGB(168, 217, 212) : UIColor.FromRGB(80, 76, 120);
        progress.Hidden = true;
        details.AddSubviews(message, phase, progress, clock);
        view.AddSubviews(details, hint);
        clock.ClipsToBounds = true;
        clock.AccessibilityElementsHidden = true;
        using var separator = Label(15, UIFontWeight.Semibold);
        separator.Frame = new CGRect(24, 0, 8, 22);
        separator.Text = ":";
        separator.TextColor = ink;
        clock.AddSubview(separator);
        AddDigit(ink, 0, 10, 600);
        AddDigit(ink, 12, 10, 60);
        AddDigit(ink, 32, 6, 10);
        AddDigit(ink, 44, 10, 1);
        Layout(view, captionBottom);
    }

    private void AddDigit(UIColor ink, int x, int count, int seconds)
    {
        var strip = new UIView(new CGRect(x, 0, 12, count * 22));
        for (int i = 0; i < count; ++i)
        {
            using var digit = Label(15, UIFontWeight.Semibold);
            digit.Text = i.ToString();
            digit.TextColor = ink;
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

    internal void Layout(UIView view, double? captionBottom)
    {
        var area = view.SafeAreaLayoutGuide.LayoutFrame;
        double width = Math.Max(0, Math.Min(352, area.Width - 24d));
        double x = area.GetMidX() - width / 2;
        double bottom = area.GetMaxY() - 4d;
        double y = captionBottom + 10 ?? area.GetMidY() - 34d;
        double height = Math.Clamp(bottom - y, 52, 68);
        y = Math.Min(y, bottom - height);
        details.Frame = new CGRect(x, y, width, height);
        message.Frame = new CGRect(10, 3, Math.Max(0, width - 20), height - 32);
        LayoutPhase();
        progress.Frame = new CGRect(width * .15, height - 7, width * .7, 3);
        // Short landscape phones have room for the warning above the logo.
        double warningY = y + height + 50 <= bottom ? y + height + 6 : area.GetMinY() + 4d;
        hint.Frame = new CGRect(x, warningY, width, 44);
        if (illustrated == captionBottom.HasValue) return;
        illustrated = captionBottom.HasValue;
        ScheduleDetails();
    }

    private void LayoutPhase()
    {
        var row = message.Frame;
        double label = Math.Min(Math.Max(0, row.Width - 70d), Math.Ceiling(phase.IntrinsicContentSize.Width) + 2);
        double left = row.GetMidX() - (label + 70) / 2;
        phase.Frame = new CGRect(left, row.GetMaxY(), label, 22);
        clock.Frame = new CGRect(left + label + 14, row.GetMaxY(), 56, 22);
    }

    internal void Show(UIView view, string text, double? fraction, string? detail)
    {
        bool files = fraction.HasValue && detail == null;
        bool update = files && copying && message.Text == text;
        copying = files;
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
        if (view.Window != null)
        {
            RestartClock();
            view.LayoutIfNeeded();
            message.Layer.DisplayIfNeeded();
            phase.Layer.DisplayIfNeeded();
            CATransaction.Flush();
        }
    }

    internal void RestartClock()
    {
        started = CAAnimation.CurrentMediaTime();
        ScheduleDetails();
        foreach (var (strip, animation) in digits)
        {
            animation.BeginTime = started;
            strip.Layer.AddAnimation(animation, "elapsed");
        }
        using var warn = CABasicAnimation.FromKeyPath("opacity");
        warn.BeginTime = started + ModDiagnostics.StartupWaitSeconds;
        warn.Duration = .2;
        warn.From = NSNumber.FromInt32(0);
        warn.To = NSNumber.FromInt32(1);
        warn.FillMode = CAFillMode.Forwards;
        warn.RemovedOnCompletion = false;
        hint.Layer.AddAnimation(warn, "slow");
    }

    // Keep the model visible for accessibility. The presentation alone waits,
    // even if the current mod blocks the main thread. A new step replaces it.
    private void ScheduleDetails()
    {
        if (!illustrated || UIAccessibility.IsVoiceOverRunning)
        {
            details.Layer.RemoveAnimation("delay");
            return;
        }
        using var fade = CABasicAnimation.FromKeyPath("opacity");
        fade.BeginTime = (started == 0 ? CAAnimation.CurrentMediaTime() : started) + 1.8;
        fade.Duration = .2;
        fade.From = NSNumber.FromInt32(0);
        fade.To = NSNumber.FromInt32(1);
        fade.FillMode = CAFillMode.Backwards;
        details.Layer.AddAnimation(fade, "delay");
    }

    public void Dispose()
    {
        foreach (var (strip, animation) in digits)
        {
            strip.Layer.RemoveAnimation("elapsed");
            animation.Dispose();
            strip.Dispose();
        }
        hint.Layer.RemoveAnimation("slow");
        details.Layer.RemoveAnimation("delay");
        Remove(message);
        Remove(phase);
        Remove(hint);
        Remove(progress);
        Remove(clock);
        Remove(details);

        static void Remove(UIView view)
        {
            view.RemoveFromSuperview();
            view.Dispose();
        }
    }
}
