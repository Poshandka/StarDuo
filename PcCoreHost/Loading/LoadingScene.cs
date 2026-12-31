using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

// One painting for the current orientation and two small sprite atlases.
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
    private readonly CALayer? rail, reflection, leftLeaves, rightLeaves;
    private readonly CALayer[] rings;
    private readonly CALayer[] finale = new CALayer[2];
    private int canvasHeight;
    private readonly double waveOrigin = CAAnimation.CurrentMediaTime();

    internal double CaptionBottom { get; private set; }

    internal static LoadingScene? Open(CALayer parent, bool pond)
    {
        using var pool = new NSAutoreleasePool();
        string prefix = Path.Combine(NSBundle.MainBundle.BundlePath, "Loading", pond ? "Pond" : "Sky");
        int height = CanvasHeight(parent.Bounds);
        using var background = Painting(prefix, height);
        using var atlas = UIImage.FromFile(prefix + "Atlas.png");
        using var image = background?.CGImage;
        using var sprites = atlas?.CGImage;
        if (image == null || sprites is not { Width: 384, Height: 272 }) return null;
        return new LoadingScene(parent, prefix, pond, height, image, sprites);
    }

    // Tablet portrait needs only the centre 720 rows of the phone artwork.
    // Select before decoding so the extra 320 rows never enter memory.
    private static int CanvasHeight(CGRect bounds) => bounds.Width >= bounds.Height * 1.09
        ? 480 : bounds.Height <= bounds.Width * 1.5 ? 720 : 1040;
    private static UIImage? Painting(string prefix, int height) =>
        UIImage.FromFile(prefix + (height switch { 480 => ".png", 720 => "Tablet.png", _ => "Portrait.png" }));

    private static CGRect Region(int x, int y, int w, int h) => new(x / 384d, y / 272d, w / 384d, h / 272d);
    private static CGRect Pose(int frame) => frame < 8 ? Region(40 * frame, 0, 40, 40)
        : Region(136 + (frame - 8) * 40, 96, 40, 40);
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

    private LoadingScene(CALayer parent, string prefix, bool pond, int height, CGImage image, CGImage sprites)
    {
        this.prefix = prefix;
        this.pond = pond;
        canvasHeight = height;
        route = new(pond);
        stage = Add(parent, new CGRect(0, 0, 640, 360));
        stage.ZPosition = -1;
        backdrop = Add(stage, Aperture(height), image);
        CALayer Tile(CGRect source, double x, double y, double w, double h) =>
            Add(stage, new CGRect(x, y, w, h), sprites, source);

        Highlights(sprites);
        rings = pond ? new CALayer[2] : [];
        pads = pond ? new CALayer[route.Count + 1] : [];
        if (pond)
        {
            leftLeaves = Tile(Region(218, 48, 80, 92), 0, 0, 80, 92);
            rightLeaves = Tile(Region(300, 48, 80, 92), 560, 0, 80, 92);
            var blades = Tile(Region(0, 48, 44, 44), 97, 80, 44, 44);
            Loop(blades, "transform.rotation", 10 / .72, 0, Math.Tau);
            var blossom = Tile(Region(46, 48, 38, 29), 179, 170, 38, 29);
            Loop(blossom, "transform.translation.y", 10d / 3, 0, .8, 0, -.8, 0);
            BuildWildlife();
            for (int i = 0; i < rings.Length; ++i)
            {
                var ring = rings[i] = Tile(Region(100, 96, 32, 12), 0, 0, 32, 12);
                ring.Opacity = 0;
            }
            for (int i = 0; i < pads.Length; ++i)
            {
                var leaf = pads[i] = Tile(Pad(i, i == 0 ? 1 : 0), 216 + i * 16, 188, 16, 14);
                if (motion) Frames(leaf, "transform.translation.y", waveOrigin, 10d / 3,
                    Numbers(Wave(i), Wave(i + 2), Wave(i + 4), Wave(i + 6), Wave(i)), repeat: true);
            }
            reflection = Tile(Region(280, 256, 16, 10), 216, 200, 16, 10);
            reflection.Opacity = .38f;
            if (motion)
                Frames(reflection, "contentsRect", 0, 10d / 6,
                    Array.ConvertAll(new[] { 0, 1, 2, 3, 4 }, i => (NSObject)NSValue.FromCGRect(Region(280 + 16 * i, 256, 16, 10))),
                    repeat: true, discrete: true);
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
            BuildSky();
            if (motion) TrailGlints(sprites);
        }

        for (int i = 0; i < sparks.Length; ++i)
        {
            sparks[i] = Tile(pond ? Region(350, 32, 5, 5) : Star, 0, 0, 5, 5);
            sparks[i].Opacity = 0;
        }
        actor = Tile(Pose(0), 0, 0, 20, 20);
        actor.Position = Position(route.At(0));
        if (!pond)
        {
            var aura = Add(actor, new CGRect(-6.5, -3.5, 33, 33), sprites, Region(103, 84, 33, 33));
            aura.ZPosition = -1;
            Loop(aura, "opacity", 2.5, .45, .88, .45);
        }
        emotion = Tile(pond ? Region(330, 32, 9, 9) : Star, 0, 0, 9, 9);
        emotion.Opacity = 0;
        int yText = pond ? 235 : 228;
        caption = Tile(Region(320, 0, 56, 16), 270, yText - 8, 56, 16);
        number = Tile(Percent(0), 341, yText - 8, 28, 16);
        for (int i = 0; i < dots.Length; ++i)
        {
            var dot = dots[i] = Tile(Region(376, 0, 2, 2), 328 + 5 * i, yText + 3, 2, 2);
            Loop(dot, "transform.translation.y", 1, 0, -.99 * Math.Max(0, Wave(1 - i)),
                -1.4 * Math.Max(0, Wave(2 - i)), -1.4 * Math.Max(0, Wave(3 - i)),
                -1.4 * Math.Max(0, Wave(4 - i)), -1.4 * Math.Max(0, Wave(5 - i)), 0, 0, 0);
        }
        for (int i = 0; i < finale.Length; i++)
        {
            var pin = finale[i] = Tile(Star, 281 + 70 * i, yText - 4, 8, 8);
            pin.Hidden = true;
        }
        if (motion) Rest(CAAnimation.CurrentMediaTime());
    }

    private static double Wave(int i) => Math.Sin(i * Math.PI / 4);
    private static CGRect Aperture(int height) =>
        height == 480 ? new CGRect(0, -60, 640, 480) : new CGRect(80, 180 - height / 2, 480, height);

    internal void Layout(CGRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        int height = CanvasHeight(bounds);
        if (height != canvasHeight)
        {
            using var background = Painting(prefix, height);
            using var image = background?.CGImage;
            if (image != null)
            {
                backdrop.Contents = image;
                backdrop.Frame = Aperture(height);
                canvasHeight = height;
            }
        }
        // Fit the full stage across iPads. Only the painted margins are
        // cropped on narrow phones. The subject and its route stay square.
        double scale = Math.Max(bounds.Width / backdrop.Frame.Width, bounds.Height / backdrop.Frame.Height);
        stage.Position = new CGPoint(bounds.GetMidX(), bounds.GetMidY());
        stage.AffineTransform = CGAffineTransform.MakeScale((float)scale, (float)scale);
        if (!pond) LayoutSky(canvasHeight != 480, bounds, scale);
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
            layer.Mask = null;
            layer.Contents = null;
            layer.RemoveFromSuperLayer();
            layer.Dispose();
        }
        layers.Clear();
        CATransaction.Commit();
    }
}
