using CoreGraphics;
using Foundation;
using SteamLab.Farm;
using UIKit;

public sealed partial class MobileHome
{
    internal string CheckpointDocuments { get; init; } = Docs;
    private HomeCheckpoint? displayed;
    private bool Preparing => previous == null && FailedLaunchSettings == null;

    private void RefreshHomeActions()
    {
        bool ready = previous != null && FailedLaunchSettings == null;
        displayed = ready ? HomeCheckpoint.Read(CheckpointDocuments) : null;
        play.Hidden = displayed != null;
        resume.Hidden = mainMenu.Hidden = displayed == null;
        setup.Hidden = internet.Hidden = !Preparing;
        toolBar.Hidden = Preparing;
        files.Hidden = history.Hidden = previous == null;
        cloud.Hidden = !ready;
        open.Caption = Preparing ? "导入本地文件" : "设置与模组";
        open.SetGlyph(Preparing ? Sprite.Folder : Sprite.Gear);
        open.AccessibilityIdentifier = Preparing ? "StarDuo.Home.Import" : "StarDuo.Home.Settings";
        if (ready) play.AccessibilityHint = "进入游戏主菜单";
        if (displayed != null) resume.Bind(displayed);
        View!.SetNeedsLayout();
    }

    private void LayoutHomeActions(double left, double top, double width, double height)
    {
        var layout = new HomeLayout(width, height, displayed != null, Preparing);
        CGRect Place(HomeBox r) => Frame(left + r.X, top + r.Y, r.Width, r.Height);
        titleArt.Frame = Place(layout.Logo);
        sign.Frame = Place(layout.Sign);
        LayoutSparks(left + layout.Logo.X + layout.Logo.Width / 2, top + layout.Logo.Y, layout.Logo.Width, layout.Logo.Width / 330);
        help.Frame = Place(layout.Help);
        history.IconOnly = layout.Receipt.Width <= layout.Receipt.Height;
        history.Frame = Place(layout.Receipt);
        authorPlate.Hang(layout.Pendants);
        github.Hang(layout.Pendants);
        redBook.Hang(layout.Pendants);
        github.Frame = Place(layout.Github);
        redBook.Frame = Place(layout.RedBook);
        authorCredit.Frame = Place(layout.Credit);
        authorCredit.Font = UIFont.SystemFontOfSize((nfloat)(layout.Pendants ? 15 :
            Math.Clamp(layout.Credit.Width * .116, 13, 20)), UIFontWeight.Bold)!;
        authorPlate.Frame = layout.Pendants
            ? Frame(left + layout.Github.X, 0, layout.RedBook.Right - layout.Github.X, top + layout.Github.Y + 6)
            : Frame(left + layout.Credit.X, top + layout.Credit.Y - 8, layout.Credit.Width,
                layout.RedBook.Bottom - layout.Credit.Y + 8 + Math.Min(43, layout.Dock.Y - layout.RedBook.Bottom - 2));

        open.DockMode(!Preparing, layout.VerticalDock);
        if (Preparing)
        {
            setup.Frame = Place(layout.Setup);
            (play.Frame, open.Frame) = setup.Choices;
            internet.Frame = Place(layout.Network);
            return;
        }

        if (displayed != null)
        {
            resume.Stacked = layout.Stacked;
            resume.Frame = Place(layout.Card);
            mainMenu.Frame = Place(layout.Title);
        }
        else play.Frame = Place(layout.Title);
        int count = files.Hidden ? 1 : cloud.Hidden ? 2 : 3;
        toolBar.Sections = count;
        toolBar.Frame = Place(layout.Dock);
        files.DockMode(true, layout.VerticalDock);
        cloud.DockMode(true, layout.VerticalDock);
        open.Frame = Place(layout.Tool(0, count));
        if (!files.Hidden) files.Frame = Place(layout.Tool(1, count));
        if (!cloud.Hidden) cloud.Frame = Place(layout.Tool(2, count));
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

// The two real buttons remain siblings. This parchment never intercepts a tap.
internal sealed class SetupPanel : UIView
{
    private readonly Surface paper = new(SurfaceKind.Paper);
    private readonly UIImageView leaves = Art.Glyph(Sprite.Leaves);
    private readonly UILabel heading = Art.Caption("准备游戏");
    private readonly UILabel account = Art.Caption("使用已购买游戏的账号");
    private readonly UILabel verify = Art.Caption("选择已有文件并校验");
    private readonly UIImageView wheat = Art.Glyph(Sprite.Wheat), mirror = Art.Glyph(Sprite.Wheat);

    internal SetupPanel()
    {
        UserInteractionEnabled = false;
        mirror.Transform = CGAffineTransform.MakeScale(-1, 1);
        AddSubviews(paper, heading, wheat, mirror, account, verify, leaves);
    }

    internal (CGRect Steam, CGRect Local) Choices
    {
        get
        {
            double w = Frame.Width, h = Frame.Height;
            double inset = Math.Min(w * .092, h * .14);
            double button = Math.Max(44, h * .239);
            CGRect Row(double y) => new(Frame.X + inset, Frame.Y + h * y, w - inset * 2, button);
            return (Row(.25), Row(.598));
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        paper.Frame = Bounds;
        double w = Bounds.Width, h = Bounds.Height;
        leaves.Frame = Art.LeafFrame(w, h);
        heading.Frame = new CGRect(w * .24, h * .065, w * .52, h * .164);
        heading.Font = Art.HomeFace(Math.Min(w * .107, h * .119));
        double size = h * .102;
        wheat.Bounds = mirror.Bounds = new CGRect(0, 0, size, size);
        wheat.Center = new CGPoint(w * .244, h * .15);
        mirror.Center = new CGPoint(w * .756, h * .15);
        account.Font = verify.Font = UIFont.SystemFontOfSize((nfloat)Math.Clamp(h * .062, 12, 21), UIFontWeight.Medium)!;
        account.Frame = new CGRect(14, h * .481, w - 28, h * .093);
        verify.Frame = new CGRect(14, h * .829, w - 28, h * .093);
    }
}

internal sealed class ResumeButton : UIButton
{
    private readonly Surface board = new(SurfaceKind.Paper);
    private readonly Surface action = new(SurfaceKind.Moss);
    private readonly UIImageView picture = Art.Glyph(Sprite.Sprout);
    private readonly UIImageView arrow = Art.Glyph(Sprite.Arrow), sun = Art.Glyph(Sprite.Sun);
    private readonly UIImageView leaves = Art.Glyph(Sprite.Leaves), star = Art.Glyph(Sprite.Star);
    private readonly UIImageView frond = Art.Glyph(Sprite.Frond), mirror = Art.Glyph(Sprite.Frond);
    private readonly UILabel title = Art.Caption("继续游戏", color: 0xfffbd6);
    private readonly UILabel farm = Art.Caption(""), time = Art.Caption("");
    private string? artwork;
    internal bool Stacked { get; set; }

    internal ResumeButton()
    {
        mirror.Transform = CGAffineTransform.MakeScale(-1, 1);
        AddSubviews(board, picture, action, title, farm, sun, time, arrow, leaves, star, frond, mirror);
        IsAccessibilityElement = true;
        AccessibilityIdentifier = "StarDuo.Home.Resume";
        AccessibilityTraits = UIAccessibilityTrait.Button;
        picture.Layer.CornerRadius = 3;
        picture.Layer.MasksToBounds = true;
        picture.Layer.BorderWidth = 2;
        picture.Layer.BorderColor = Art.Color(Art.Muted).CGColor;
        title.ShadowColor = Art.Color(0x243c10);
        title.ShadowOffset = new CGSize(0, 1.5);
        farm.TextAlignment = time.TextAlignment = UITextAlignment.Left;
        farm.LineBreakMode = UILineBreakMode.MiddleTruncation;
        farm.MinimumScaleFactor = .8f;
        time.MinimumScaleFactor = .58f;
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
        time.Text = saved;
        time.Hidden = sun.Hidden = saved.Length == 0;
        AccessibilityLabel = saved.Length == 0 ? $"继续游戏，{checkpoint.Farm}" : $"继续游戏，{checkpoint.Farm}，保存于{saved}";
        SetNeedsLayout();
    }

    public override bool Highlighted
    {
        get => base.Highlighted;
        set { base.Highlighted = value; action?.Press(value); SetNeedsLayout(); }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        board.Frame = Bounds;
        double w = Bounds.Width, h = Bounds.Height;
        leaves.Frame = Art.LeafFrame(w, h);
        double inset = Math.Min(h * .17, w * .067);
        double side = Math.Min(h * (Stacked ? .393 : .653), w * .223);
        double y = h * (Stacked ? .311 : .485);
        double bh = Math.Max(42, h * (Stacked ? .312 : .49));
        double bw = Stacked ? w - inset * 2 : Math.Min(w * .356, bh * 3.32);
        double bx = w - inset - bw, by = Stacked ? h * .594 : y - bh / 2;
        action.Frame = new CGRect(bx, by, bw, bh);
        double center = by + bh * (Highlighted ? .50 : .467);
        title.Font = Art.HomeFace(Math.Min(bh * .451, bw * .17));
        title.Frame = new CGRect(bx + bw * .075, center - bh * .33, bw * .73, bh * .66);
        arrow.Frame = new CGRect(bx + bw * .83, center - bh * .14, bh * .16, bh * .28);
        picture.Frame = new CGRect(inset, y - side / 2, side, side);
        double left = inset + side + Math.Min(14, w * .028);
        double available = (Stacked ? w - inset : bx - 6) - left;
        double font = Math.Min(Stacked ? 33 : 39, Math.Min(side * .45, available / 4.2));
        // Restrict decoration to tall cards. Keep both text rows and
        // the whole hit target available when split view is short.
        bool trim = !time.Hidden && h >= 120 && available >= 100;
        star.Hidden = frond.Hidden = mirror.Hidden = !trim;
        if (trim)
        {
            double size = Math.Min(available * .15, h * (Stacked ? .085 : .105));
            double x = left + Math.Min(available, font * 4.1) / 2;
            double middle = h * (Stacked ? .51 : .775);
            star.Frame = new CGRect(x - size / 2, middle - size / 2, size, size);
            frond.Bounds = mirror.Bounds = new CGRect(0, 0, size * 1.42, size * .55);
            frond.Center = new CGPoint(x - size * 1.46, middle);
            mirror.Center = new CGPoint(x + size * 1.46, middle);
            y -= side * .071;
        }
        farm.Font = Art.HomeFace(font);
        farm.Frame = new CGRect(left, y - (time.Hidden ? .31 : trim ? .532 : .58) * side, available, side * .65);
        double sunW = Math.Min(side * .28, available * .17);
        sun.Frame = new CGRect(left, y + side * .09, sunW, sunW);
        time.Font = UIFont.SystemFontOfSize((nfloat)Math.Min(22, side * .23), UIFontWeight.Medium)!;
        time.Frame = new CGRect(left + sunW + 4, y + side * .045, available - sunW - 4, side * .38);
    }
}
