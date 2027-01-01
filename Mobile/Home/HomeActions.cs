using CoreGraphics;
using Foundation;
using SteamLab.Farm;
using UIKit;

public sealed partial class MobileHome
{
    internal string CheckpointDocuments { get; init; } = Docs;
    private HomeCheckpoint? displayed;

    private void RefreshHomeActions()
    {
        bool ready = previous != null && FailedLaunchSettings == null;
        displayed = ready ? HomeCheckpoint.Read(CheckpointDocuments) : null;
        play.Hidden = displayed != null;
        resume.Hidden = mainMenu.Hidden = displayed == null;
        open.Paired = files.Paired = ready;
        if (ready) play.AccessibilityHint = "进入游戏主菜单";
        if (displayed != null) resume.Bind(displayed);
        View!.SetNeedsLayout();
    }

    private void LayoutHomeActions(double left, double top, double width, double height)
    {
        var layout = new HomeLayout(width, height, displayed != null);
        double center = left + width / 2;
        double x = center - layout.Width / 2;
        double half = (layout.Width - layout.ColumnGap) / 2;
        double logo = layout.LogoWidth, logoY = top + layout.LogoY;
        titleArt.Frame = Frame(center - logo / 2, logoY, logo, logo / 3);
        double signWidth = layout.SignHeight * 3.7;
        sign.Frame = Frame(center - signWidth / 2, logoY + logo * .29, signWidth, layout.SignHeight);
        LayoutSparks(center, logoY, logo, logo / 330);

        var primaryFrame = Frame(x, top + layout.PrimaryY, layout.Width, layout.PrimaryHeight);
        if (displayed != null)
        {
            resume.Frame = primaryFrame;
            mainMenu.Frame = Frame(x, top + layout.MenuY, layout.Width, layout.MenuHeight);
        }
        else play.Frame = primaryFrame;
        open.Frame = Frame(x, top + layout.PairY, half, layout.PairHeight);
        files.Frame = Frame(x + half + layout.ColumnGap, top + layout.PairY, half, layout.PairHeight);
        LayoutFooter(left, width, top + layout.FooterY, layout.FooterHeight, layout.FooterInset);
    }

    private void LayoutSparks(double center, double y, double width, double scale)
    {
        ReadOnlySpan<(double X, double Y, double Size)> positions =
            [(-.467, .88, 16), (-.365, .072, 10), (.368, .158, 14), (.514, .41, 10)];
        for (int i = 0; i < sparks.Length; i++)
        {
            var point = positions[i];
            double side = Math.Ceiling(point.Size * scale);
            sparks[i].Frame = Frame(center + width * point.X - side / 2, y + width / 3 * point.Y - side / 2, side, side);
        }
    }
}

internal sealed class ResumeButton : UIButton
{
    private readonly Surface board = new(SurfaceKind.Resume);
    private readonly UIImageView picture = Art.Glyph(Sprite.Sprout);
    private readonly UIImageView arrow = Art.Glyph(Sprite.Arrow);
    private readonly UILabel title = Art.Caption("继续游戏");
    private readonly UILabel farm = Art.Caption("", color: Art.Muted);
    private readonly UILabel time = Art.Caption("", color: Art.Muted);
    private string? artwork;

    internal ResumeButton()
    {
        AddSubviews(board, picture, title, farm, time, arrow);
        IsAccessibilityElement = true;
        AccessibilityIdentifier = "StarDuo.Home.Resume";
        AccessibilityTraits = UIAccessibilityTrait.Button;
        picture.Layer.CornerRadius = 3;
        picture.Layer.MasksToBounds = true;
        picture.Layer.BorderWidth = 1;
        picture.Layer.BorderColor = Art.Color(Art.Muted).CGColor;
        title.ShadowColor = Art.Color(0xffeeac);
        title.ShadowOffset = new CGSize(0, 1.5);
        farm.AdjustsFontSizeToFitWidth = false;
        farm.LineBreakMode = UILineBreakMode.MiddleTruncation;
    }

    internal void Bind(HomeCheckpoint checkpoint)
    {
        if (artwork != checkpoint.Artwork)
        {
            artwork = checkpoint.Artwork;
            picture.Image = UIImage.FromFile(Path.Combine(NSBundle.MainBundle.BundlePath, artwork + ".png"))
                ?? Art.Icon(Sprite.Sprout);
        }
        string saved = checkpoint.SavedTime(DateTime.Now);
        farm.Text = checkpoint.Farm;
        time.Text = saved.Length == 0 ? "" : " · " + saved;
        AccessibilityLabel = saved.Length == 0 ? $"继续游戏，{checkpoint.Farm}" : $"继续游戏，{checkpoint.Farm}，保存于{saved}";
        SetNeedsLayout();
    }

    public override bool Highlighted
    {
        get => base.Highlighted;
        set { base.Highlighted = value; board?.Press(value); SetNeedsLayout(); }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        board.Frame = Bounds;
        double w = Bounds.Width, h = Bounds.Height;
        double y = h / 2 + (Highlighted ? 0 : -2.5);
        double inset = Math.Round(h * .23), side = Math.Round(h * .55);
        double left = inset + side + 9, right = w - inset - Math.Round(h * .24);
        double available = Math.Max(0, right - left);
        picture.Frame = new CGRect(inset, y - side / 2, side, side);
        arrow.Frame = new CGRect(w - inset - h * .13, y - h * .105, h * .13, h * .21);
        title.Font = Art.Face((int)Math.Round(h * .30));
        title.Frame = new CGRect(left, y - h * .33, available, h * .39);
        farm.Font = time.Font = Art.Face(Math.Max(14, (int)Math.Round(h * .17)));
        // Reserve room for the actual timestamp even when the farm has a long name.
        double timeWidth = string.IsNullOrEmpty(time.Text) ? 0 :
            Math.Min(Math.Ceiling(time.IntrinsicContentSize.Width), available * .74);
        double farmWidth = Math.Min(Math.Ceiling(farm.IntrinsicContentSize.Width), available - timeWidth);
        double start = left + (available - farmWidth - timeWidth) / 2;
        farm.Frame = new CGRect(start, y + h * .07, farmWidth, h * .27);
        time.Frame = new CGRect(start + farmWidth, y + h * .07, timeWidth, h * .27);
    }
}
