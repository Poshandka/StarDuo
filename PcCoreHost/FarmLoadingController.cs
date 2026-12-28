using CoreAnimation;
using CoreGraphics;
using UIKit;

// Only shown during actual new-farm work. No textures, timers, screenshots
// or nested event loops on the game thread. Progress comes from game hooks.
internal sealed class FarmLoadingController : UIViewController
{
    private readonly CAGradientLayer sky = new();
    private readonly UIActivityIndicatorView activity = new(UIActivityIndicatorViewStyle.Medium);
    private readonly UILabel title = Label(24, UIFontWeight.Bold);
    private readonly UILabel note = Label(15, UIFontWeight.Regular);
    private readonly UILabel[] steps = [Label(14), Label(14), Label(14), Label(14)];
    private readonly UIView[] tracks = [new(), new(), new(), new()];

    private static UILabel Label(int size, UIFontWeight weight = UIFontWeight.Semibold) => new() {
        TextAlignment = UITextAlignment.Center, Font = UIFont.SystemFontOfSize(size, weight) ?? UIFont.PreferredBody,
        AdjustsFontSizeToFitWidth = true, MinimumScaleFactor = .75f
    };

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        sky.Colors = [UIColor.FromRGB(19, 37, 70).CGColor, UIColor.FromRGB(32, 77, 91).CGColor];
        View!.Layer.AddSublayer(sky);
        title.TextColor = UIColor.FromRGB(255, 239, 192);
        title.AccessibilityIdentifier = "StarDuoFarmStage";
        note.TextColor = UIColor.FromRGB(209, 230, 227);
        note.Lines = 2;
        activity.Color = title.TextColor;
        steps[0].Text = "创建地图";
        steps[1].Text = "准备第一天";
        steps[2].Text = "首次保存";
        steps[3].Text = "进入农舍";
        View.AddSubviews(activity, title, note);
        for (int i = 0; i < tracks.Length; i++)
        {
            tracks[i].Layer.CornerRadius = 3;
            View.AddSubviews(steps[i], tracks[i]);
        }
        activity.StartAnimating();
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var area = View!.SafeAreaLayoutGuide.LayoutFrame;
        nfloat width = (nfloat)Math.Min(426, Math.Max(0, (double)area.Width - 26));
        var x = area.GetMidX() - width / 2;
        var y = area.GetMidY();
        sky.Frame = View.Bounds;
        title.Frame = new CGRect(x, y - 88, width, 36);
        for (int i = 0; i < steps.Length; i++)
        {
            var left = x + width * i / steps.Length;
            tracks[i].Frame = new CGRect(left + 4, y - 23, width / steps.Length - 8, 6);
            steps[i].Frame = new CGRect(left, y - 8, width / steps.Length, 25);
        }
        activity.Center = new CGPoint(area.GetMidX(), y + 50);
        note.Frame = new CGRect(x, y + 64, width, 48);
    }

    internal void ShowStage(int phase)
    {
        _ = View;
        title.Text = phase switch { 1 => "正在创建农场", 2 => "正在准备第一天", 4 => "正在准备进入农舍", _ => "正在保存新角色" };
        note.Text = phase switch {
            1 => "正在载入地点和地图。大型地图首次加载需要一些时间。",
            2 => "正在初始化农场和村民，请稍候。",
            4 => "已完成首次保存，正在更新地图和季节贴图。",
            _ => "首次保存需要一些时间，请保持游戏在前台。"
        };
        for (int i = 0; i < steps.Length; i++)
        {
            bool active = phase == i + 1;
            steps[i].TextColor = active ? title.TextColor : note.TextColor;
            tracks[i].BackgroundColor = active ? UIColor.FromRGB(255, 202, 106) :
                phase > i + 1 ? UIColor.FromRGB(114, 215, 165) : UIColor.FromRGB(77, 111, 135);
        }
        View!.LayoutIfNeeded();
        CATransaction.Flush();
    }
}
