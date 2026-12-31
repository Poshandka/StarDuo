using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

// One 640×360 painting and one 320×128 atlas. Core Animation can keep moving
// these layers while a synchronous mod owns the main thread. No frame timer.
internal sealed class LoadingScene : IDisposable
{
    private readonly bool pond;
    private readonly bool motion = !UIAccessibility.IsReduceMotionEnabled;
    private readonly CALayer backdrop, rail, actor, ripple;
    private readonly List<CALayer> layers = [];
    private int step;
    private double landing;

    internal static LoadingScene? Open(CALayer parent, bool pond)
    {
        string prefix = Path.Combine(NSBundle.MainBundle.BundlePath, "Loading", pond ? "Pond" : "Sky");
        using var background = UIImage.FromFile(prefix + ".png");
        using var atlas = UIImage.FromFile(prefix + "Atlas.png");
        using var image = background?.CGImage;
        using var sprites = atlas?.CGImage;
        if (image is not { Width: 640, Height: 360 } ||
            sprites is not { Width: 320, Height: 128 }) return null;
        return new LoadingScene(parent, pond, image, sprites);
    }

    private static CGRect Region(int x, int y, int w, int h) => new(x / 320d, y / 128d, w / 320d, h / 128d);
    private static CGRect Pose(int frame) => Region(40 * frame, 0, 40, 40);

    private CALayer Add(CALayer parent, CGImage image, CGRect bounds, CGRect source)
    {
        var layer = new CALayer {
            Frame = bounds, Contents = image, ContentsRect = source,
            MagnificationFilter = CALayer.FilterNearest, MinificationFilter = CALayer.FilterNearest
        };
        layers.Add(layer);
        parent.AddSublayer(layer);
        return layer;
    }

    private LoadingScene(CALayer parent, bool pond, CGImage image, CGImage sprites)
    {
        this.pond = pond;
        backdrop = Add(parent, image, new CGRect(0, 0, 640, 360), new CGRect(0, 0, 1, 1));
        backdrop.ZPosition = -1;
        // A phone can spend the file-copy stage in portrait. Extend the sky
        // and water below the crop with the same image, without a second canvas.
        if (UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Phone)
        {
            Add(backdrop, image, new CGRect(0, -360, 640, 360), new CGRect(0, 0, 1, 1d / 360));
            Add(backdrop, image, new CGRect(0, 360, 640, 360), new CGRect(0, 359d / 360, 1, 1d / 360));
        }
        CALayer Sprite(CGRect source, double x, double y, double w, double h) =>
            Add(backdrop, sprites, new CGRect(x, y, w, h), source);

        rail = Sprite(Region(0, 48, 216, 32), 212, 178, 216, 32);
        Reveal(0);
        if (pond)
        {
            var blades = Sprite(Region(220, 48, 44, 44), 97, 80, 44, 44);
            Loop(blades, "transform.rotation", 0, Math.Tau, 14, reverse: false);
            var duck = Sprite(Region(268, 48, 32, 32), 426, 172, 32, 32);
            Loop(duck, "transform.translation.y", -1, 1, 1.1);
            var fish = Sprite(Region(0, 84, 80, 40), 413, 257, 80, 40);
            fish.Opacity = .25f;
            Loop(fish, "transform.translation.x", 4, -46, 9);
            var koi = Sprite(Region(84, 84, 76, 40), 181, 270, 76, 40);
            koi.Opacity = .65f;
            Loop(koi, "transform.translation.x", -12, 48, 10);
        }
        else
        {
            var star = Sprite(Region(220, 48, 16, 16), 422, 159, 16, 16);
            Loop(star, "transform.translation.y", -2, 1, 1.3);
            var comet = Sprite(Region(240, 48, 32, 20), 467, 13, 32, 20);
            comet.Opacity = 0;
            Loop(comet, "transform.translation.x", 0, -112, 1.2, reverse: false, period: 6);
            Loop(comet, "transform.translation.y", 0, 56, 1.2, reverse: false, period: 6);
            ForFrames(comet, "opacity", 6, true, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
        if (motion)
        {
            (int x, int y)[] points = pond
                ? [(470,163), (518,228), (139,231), (242,278), (383,301), (86,208)]
                : [(178,146), (206,70), (457,149), (419,48), (217,253), (452,225)];
            foreach (var (x,y) in points)
            {
                var light = Sprite(Region(164, 87, 9, 9), x - 4, y - 4, 9, 9);
                Loop(light, "opacity", .04, .96, .73 + (x % 7) * .16);
            }
        }
        ripple = Sprite(pond ? Region(178, 87, 25, 9) : Region(164, 87, 9, 9), 0, 0, pond ? 25 : 9, 9);
        ripple.Opacity = 0;
        actor = Sprite(Pose(0), 0, 0, 20, 20);
        actor.Position = At(0);
        if (motion)
        {
            using var idle = CAKeyFrameAnimation.FromKeyPath("contentsRect");
            idle.Values = [NSValue.FromCGRect(Pose(0)), NSValue.FromCGRect(Pose(1)),
                NSValue.FromCGRect(Pose(2)), NSValue.FromCGRect(Pose(0))];
            idle.KeyTimes = [0, .72f, .75f, .87f];
            idle.CalculationMode = CAAnimation.AnimationDiscrete;
            idle.Duration = 3.2;
            idle.RepeatCount = float.PositiveInfinity;
            actor.AddAnimation(idle, "idle");
        }
    }

    private void Loop(CALayer layer, string key, double from, double to, double duration, bool reverse = true, double period = 0)
    {
        if (!motion) return;
        using var animation = CABasicAnimation.FromKeyPath(key);
        animation.From = NSNumber.FromDouble(from);
        animation.To = NSNumber.FromDouble(to);
        animation.AutoReverses = reverse;
        animation.Duration = duration;
        if (period == 0)
        {
            animation.RepeatCount = float.PositiveInfinity;
            layer.AddAnimation(animation, key);
        }
        else
        {
            using var cycle = new CAAnimationGroup { Animations = [animation], Duration = period, RepeatCount = float.PositiveInfinity };
            layer.AddAnimation(cycle, key);
        }
    }

    private static void ForFrames(CALayer layer, string key, double duration, bool repeat, params int[] values)
    {
        using var frames = CAKeyFrameAnimation.FromKeyPath(key);
        frames.Values = values.Select(v => (NSObject)NSNumber.FromInt32(v)).ToArray();
        frames.Duration = duration;
        if (repeat) frames.RepeatCount = float.PositiveInfinity;
        layer.AddAnimation(frames, key);
    }

    internal void Layout(CGRect bounds)
    {
        // Crop the banks on iPad, not the path. Keep both endpoints in portrait.
        double scale = Math.Min(Math.Max(bounds.Width / 640d, bounds.Height / 360d), bounds.Width / 320d);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        backdrop.Position = new CGPoint(bounds.GetMidX(), bounds.GetMidY());
        backdrop.AffineTransform = CGAffineTransform.MakeScale((float)scale, (float)scale);
        CATransaction.Commit();
    }

    private CGPoint At(int index) => pond ? new CGPoint(224 + 16 * index, 184)
        : new CGPoint(232 + 11 * index, 180 + Math.Round(10 * Math.Sin(Math.PI * index / 16)));

    private void Reveal(int index)
    {
        int width = (int)At(index).X - 212 + (pond ? 8 : 5);
        rail.Frame = new CGRect(212, 178, width, 32);
        rail.ContentsRect = Region(0, 48, width, 32);
    }

    internal void Advance(int next, bool animated = true)
    {
        if (step == next) return;
        var target = At(next);
        double now = CAAnimation.CurrentMediaTime();
        var start = now < landing ? actor.PresentationLayer?.Position ?? At(step) : At(step);
        step = next;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        try
        {
            actor.Position = target;
            Reveal(step);
            if (!animated || !motion || UIAccessibility.IsReduceMotionEnabled)
            {
                actor.RemoveAnimation("hop");
                actor.RemoveAnimation("feet");
                return;
            }
            // Retarget an in-flight hop from its visible position. Bursts do not
            // queue animations or keep the loading window open after first draw.
            double duration = pond ? .36 : .30;
            landing = now + duration;
            using var jump = CAKeyFrameAnimation.FromKeyPath("position");
            using var poses = CAKeyFrameAnimation.FromKeyPath("contentsRect");
            NSObject[] path = new NSObject[9];
            for (int i = 0; i < path.Length; i++)
            {
                double t = Math.Clamp((i - 1) / 6d, 0, 1);
                double y = start.Y + t * (target.Y - start.Y) - (pond ? 4 : 3) * 4 * t * (1 - t);
                path[i] = NSValue.FromCGPoint(new CGPoint(start.X + (target.X - start.X) * t, y));
            }
            jump.Values = path;
            poses.Values = new[] { 3, 4, 4, 5, 5, 6, 6, 7, 0 }.Select(i => (NSObject)NSValue.FromCGRect(Pose(i))).ToArray();
            poses.CalculationMode = CAAnimation.AnimationDiscrete;
            jump.Duration = poses.Duration = duration;
            actor.AddAnimation(jump, "hop");
            actor.AddAnimation(poses, "feet");
            ripple.Position = new CGPoint(target.X, target.Y + (pond ? 11 : 8));
            ForFrames(ripple, "opacity", duration + .32, false, 0, 0, 0, 0, 1, 0, 0);
        }
        finally { CATransaction.Commit(); }
    }

    public void Dispose()
    {
        // The launcher window survives in the game. Drop the actual CGImage
        // references here, even if UIKit retains the controller for a resume.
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
