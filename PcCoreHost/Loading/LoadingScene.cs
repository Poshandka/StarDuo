using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

// One painting for the current orientation and one shared sprite atlas.
// All coordinates are in the 640 × 360 preview, with overscan above and below.
internal sealed partial class LoadingScene : IDisposable
{
    private readonly bool pond;
    private readonly bool motion = !UIAccessibility.IsReduceMotionEnabled;
    private readonly string prefix;
    private readonly LoadingMotion route;
    private readonly List<CALayer> layers = [];
    private readonly CALayer stage, backdrop, actor, caption, number, emotion;
    private readonly CALayer[] dots = new CALayer[3];
    private readonly CALayer[] pads;
    private readonly CALayer[] sparks = new CALayer[2];
    private readonly CALayer? rail, reflection, splash, leftLeaves, rightLeaves;
    private bool portrait;

    internal double CaptionBottom { get; private set; }

    internal static LoadingScene? Open(CALayer parent, bool pond)
    {
        string prefix = Path.Combine(NSBundle.MainBundle.BundlePath, "Loading", pond ? "Pond" : "Sky");
        bool tall = IsTall(parent.Bounds);
        using var background = Painting(prefix, tall);
        using var atlas = UIImage.FromFile(prefix + "Atlas.png");
        using var image = background?.CGImage;
        using var sprites = atlas?.CGImage;
        if (image == null || sprites is not { Width: 384, Height: 272 }) return null;
        return new LoadingScene(parent, prefix, pond, tall, image, sprites);
    }

    private static bool IsTall(CGRect bounds) => bounds.Width < bounds.Height * 1.09;
    private static UIImage? Painting(string prefix, bool tall) =>
        UIImage.FromFile(prefix + (tall ? "Portrait.png" : ".png"));

    private static CGRect Region(int x, int y, int w, int h) => new(x / 384d, y / 272d, w / 384d, h / 272d);
    private static CGRect Pose(int frame) => Region(40 * frame, 0, 40, 40);
    private static CGRect Percent(int n) => Region(n % 13 * 28, 144 + n / 13 * 16, 28, 16);
    private static CGRect Pad(int index, int state) => Region((2 * state + index % 2) * 16, 96, 16, 14);
    private static CGRect Star => Region(320, 32, 9, 9);

    private CALayer Add(CALayer parent, CGRect frame, CGImage? image = null, CGRect? source = null)
    {
        var layer = new CALayer {
            Frame = frame, Contents = image, ContentsRect = source ?? new CGRect(0, 0, 1, 1),
            MagnificationFilter = CALayer.FilterNearest, MinificationFilter = CALayer.FilterNearest
        };
        layers.Add(layer);
        parent.AddSublayer(layer);
        return layer;
    }

    private LoadingScene(CALayer parent, string prefix, bool pond, bool tall, CGImage image, CGImage sprites)
    {
        this.prefix = prefix;
        this.pond = pond;
        portrait = tall;
        route = new(pond);
        stage = Add(parent, new CGRect(0, 0, 640, 360));
        stage.ZPosition = -1;
        backdrop = Add(stage, Aperture(tall), image);
        CALayer Tile(CGRect source, double x, double y, double w, double h) =>
            Add(stage, new CGRect(x, y, w, h), sprites, source);

        pads = pond ? new CALayer[route.Count + 1] : [];
        if (pond)
        {
            leftLeaves = Tile(Region(218, 48, 80, 92), 0, 0, 80, 92);
            rightLeaves = Tile(Region(300, 48, 80, 92), 560, 0, 80, 92);
            var blades = Tile(Region(0, 48, 44, 44), 97, 80, 44, 44);
            Loop(blades, "transform.rotation", 14, 0, Math.Tau);
            var birds = Tile(Region(138, 96, 64, 24), 120, 39, 64, 24);
            Loop(birds, "transform.translation.x", 21, -22, 120, -22);
            Loop(birds, "transform.translation.y", 4, 0, -3, 0, 2, 0);
            var fish = Tile(Region(80, 48, 66, 40), 416, 257, 66, 40);
            fish.Opacity = .30f;
            Loop(fish, "transform.translation.x", 20, 0, -70, 0);
            var koi = Tile(Region(148, 48, 62, 40), 190, 270, 62, 40);
            koi.Opacity = .65f;
            Loop(koi, "transform.translation.x", 22, 0, 82, 0);
            Loop(koi, "transform.translation.y", 5, 0, -4, 0, 4, 0);
            var duck = Tile(Region(46, 48, 32, 32), 426, 172, 32, 32);
            Loop(duck, "transform.translation.y", 2.5, 0, -1, 0, 1, 0);
            Loop(duck, "transform.translation.x", 5, 0, 1.6, 0, -1.6, 0);
            for (int i = 0; i < pads.Length; ++i)
            {
                var leaf = pads[i] = Tile(Pad(i, i == 0 ? 1 : 0), 216 + i * 16, 188, 16, 14);
                Loop(leaf, "transform.translation.y", 3.33, Wave(i), Wave(i + 2), Wave(i + 4), Wave(i + 6), Wave(i));
            }
            splash = Tile(Region(100, 96, 32, 12), 0, 0, 32, 12);
            splash.Opacity = 0;
            reflection = Tile(Region(104, 114, 15, 10), 217, 200, 15, 10);
            Loop(reflection, "opacity", 1.6, .12, .35, .12);
        }
        else
        {
            rail = Tile(Region(0, 48, 200, 32), 220, 178, 200, 32);
            rail.AnchorPoint = new CGPoint(0, .5);
            rail.Position = new CGPoint(220, 194);
            LightTrail(232);
            var left = Tile(Region(0, 85, 50, 26), 182, 175, 50, 26);
            var right = Tile(Region(52, 85, 50, 26), 409, 175, 50, 26);
            Loop(left, "transform.translation.y", 3.33, 0, 1.4, 0, -1.4, 0);
            Loop(right, "transform.translation.y", 3.33, 1.1, 0, -1.1, 0, 1.1);
            var star = Tile(Region(202, 48, 16, 16), 422, 159, 16, 16);
            Loop(star, "transform.translation.y", 3.33, 1.6, 0, -1.6, 0, 1.6);
            var comet = Tile(Region(220, 48, 32, 20), 468, 8, 32, 20);
            comet.Opacity = 0;
            Loop(comet, "transform.translation.x", 5.5, 0, -121);
            Loop(comet, "transform.translation.y", 5.5, 0, 60);
            Loop(comet, "opacity", 5.5, 0, 0, 0, 0, 0, 0, .85, 0, 0, 0, 0);
            var shine = Tile(Region(0, 116, 112, 22), 264, 104, 112, 22);
            shine.Opacity = 0;
            Loop(shine, "opacity", 5, 0, 0, 0, 0, 0, .23, 0, 0, 0, 0, 0);
        }

        if (motion)
        {
            (int x, int y)[] points = pond
                ? [(470,163), (518,228), (139,231), (242,278), (383,301), (86,208), (400,383), (238,456)]
                : [(178,146), (206,70), (457,149), (419,48), (217,253), (452,225), (380,-23), (245,-100), (203,166), (209,170)];
            foreach (var (x,y) in points)
            {
                var light = Tile(Star, x - 4, y - 4, 9, 9);
                Loop(light, "opacity", 1.6 + (x % 7) * .23, .04, .96, .04);
            }
        }

        for (int i = 0; i < sparks.Length; ++i)
        {
            sparks[i] = Tile(pond ? Region(350, 32, 5, 5) : Star, 0, 0, 5, 5);
            sparks[i].Opacity = 0;
        }
        actor = Tile(Pose(0), 0, 0, 20, 20);
        actor.Position = Position(route.At(0));
        emotion = Tile(pond ? Region(330, 32, 9, 9) : Star, 0, 0, 9, 9);
        emotion.Opacity = 0;
        int yText = pond ? 235 : 228;
        caption = Tile(Region(320, 0, 56, 16), 270, yText - 8, 56, 16);
        number = Tile(Percent(0), 341, yText - 8, 28, 16);
        for (int i = 0; i < dots.Length; ++i)
        {
            var dot = dots[i] = Tile(Region(376, 0, 2, 2), 328 + 5 * i, yText + 3, 2, 2);
            Loop(dot, "transform.translation.y", 1, Wave(-i), Wave(2 - i), Wave(4 - i), Wave(6 - i), Wave(-i));
        }
        if (motion) Rest(CAAnimation.CurrentMediaTime());
    }

    private static double Wave(int i) => Math.Sin(i * Math.PI / 4);
    private static CGRect Aperture(bool tall) =>
        tall ? new CGRect(80, -340, 480, 1040) : new CGRect(0, -60, 640, 480);

    internal void Layout(CGRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        bool tall = IsTall(bounds);
        if (tall != portrait)
        {
            using var background = Painting(prefix, tall);
            using var image = background?.CGImage;
            if (image != null)
            {
                backdrop.Contents = image;
                backdrop.Frame = Aperture(tall);
                portrait = tall;
            }
        }
        // Fit the full stage across iPads. Only the painted margins are
        // cropped on narrow phones. The subject and its route stay square.
        double scale = Math.Max(bounds.Width / backdrop.Frame.Width, bounds.Height / backdrop.Frame.Height);
        stage.Position = new CGPoint(bounds.GetMidX(), bounds.GetMidY());
        stage.AffineTransform = CGAffineTransform.MakeScale((float)scale, (float)scale);
        if (leftLeaves != null && rightLeaves != null)
        {
            double half = bounds.Width / (2 * scale);
            double top = 180 - bounds.Height / (2 * scale);
            leftLeaves.Position = new CGPoint(360 - half, top + 46);
            rightLeaves.Position = new CGPoint(280 + half, top + 46);
        }
        CaptionBottom = bounds.GetMidY() + ((pond ? 235 : 228) + 9 - 180) * scale;
        CATransaction.Commit();
    }

    public void Dispose()
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        foreach (var layer in layers)
        {
            layer.RemoveAllAnimations();
            layer.Contents = null;
            layer.RemoveFromSuperLayer();
            layer.Dispose();
        }
        layers.Clear();
        CATransaction.Commit();
    }
}
