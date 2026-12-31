using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

internal sealed partial class LoadingScene
{
    private CALayer? duckling, duckHeart;

    // Coordinates in the pond's 256 × 128 transparent sheet. Fish fins, the
    // duck's reflection and the expanding rings already contain their alpha.
    private static CGRect WildlifeTile(int x, int y, int w, int h) =>
        new(x / 256d, y / 128d, w / 256d, h / 128d);

    private static CGRect DuckPose(bool awake) => WildlifeTile(awake ? 32 : 0, 90, 32, 24);

    private void BuildWildlife()
    {
        using var sheet = UIImage.FromFile(prefix + "Wildlife.png");
        using var pixels = sheet?.CGImage;
        if (pixels is not { Width: 256, Height: 128 }) return;

        CALayer Sprite(CGRect tile, double x, double y) =>
            Add(stage, new CGRect(x, y, tile.Width * 256, tile.Height * 128), pixels, tile);

        void Cycle(CALayer layer, int count, double seconds, Func<int, CGRect> tile)
        {
            if (!motion) return;
            var poses = new NSObject[count];
            for (int i = 0; i < count; i++) poses[i] = NSValue.FromCGRect(tile(i));
            Frames(layer, "contentsRect", 0, seconds, poses, repeat: true, discrete: true);
        }

        // Enter from the bank or surface from deeper water. Wrap only when
        // invisible so neither the fish nor the flock ever travel backwards.
        double now = CAAnimation.CurrentMediaTime();
        void Travel(CALayer layer, double speed, double seconds, double age, double height, double phase)
        {
            if (!motion) return;
            Frames(layer, "transform.translation.x", now - age, seconds,
                Numbers(-age * speed, (seconds - age) * speed), repeat: true);
            Frames(layer, "opacity", now - age, seconds,
                Numbers(0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0), repeat: true);
            var path = new double[13];
            for (int i = 0; i < path.Length; ++i)
                path[i] = layer.Position.Y + height * Math.Sin(Math.Tau * i / 12 + phase);
            Loop(layer, "position.y", 5, path);
        }

        for (int i = 0; i < 4; i++)
        {
            CGRect Wings(int frame)
            {
                int rise = (int)Math.Round(2.4 * Math.Cos(Math.Tau * frame / 16 + i));
                return WildlifeTile((2 + rise) * 16, 82, 16, 8);
            }
            var bird = Sprite(Wings(0), 123 + i * 14 - 8, 49 + (i - 2) * (i - 2) * 4 - 6);
            Travel(bird, 7, 20, 8, 3, i);
            Cycle(bird, 16, 10d / 9, Wings);
        }

        for (int i = 0; i < 3; i++)
        {
            int x = 441 + 22 * i;
            double y = 270 + i * 10 + Math.Round(5 * Math.Sin(i * 3.71));
            CGRect Tail(int frame)
            {
                int bend = (int)Math.Round(2 * Math.Sin(Math.Tau * frame / 12 + x));
                return WildlifeTile((2 + bend) * 24, 68, 24, 14);
            }
            var fish = Sprite(Tail(0), x - 10, y - 7);
            Travel(fish, -7, 24, 5, 3, x);
            Cycle(fish, 12, 10d / 13, Tail);
        }

        for (int i = 0; i < 2; i++)
        {
            bool small = i == 1;
            int x = small ? 172 : 199, speed = small ? 7 : 8;
            int first = (int)Math.Round(x * .02 * 12 / Math.Tau);
            CGRect Fins(int frame)
            {
                int n = (first + frame) % 12;
                return small ? WildlifeTile(n % 6 * 28, 36 + n / 6 * 16, 28, 16)
                             : WildlifeTile(n % 6 * 36, n / 6 * 18, 36, 18);
            }
            var koi = Sprite(Fins(0), x - (small ? 15 : 20), small ? 291 : 274);
            Travel(koi, speed, small ? 22 : 21, small ? 3 : 4, small ? 4 : 5, small ? 1.3 : 0);
            // The preview's tail phase also advances by 0.02 radians per pixel.
            Cycle(koi, 12, 1 / ((small ? .7 : .5) + speed * .02 / Math.Tau), Fins);
        }

        static CGRect Ring(int frame) => WildlifeTile(168 + frame % 2 * 44, 36 + frame / 2 * 16, 44, 16);
        static CGRect Mirror(int frame) => WildlifeTile(frame * 20, 114, 20, 14);
        var ripple = Sprite(Ring(0), 420, 189);
        Cycle(ripple, 8, 1.25, Ring);
        Sprite(WildlifeTile(80, 82, 26, 8), 429, 192);
        duckling = Sprite(DuckPose(false), 426, 176);
        Cycle(duckling, 20, 10d / 3, i => DuckPose(Math.Sin(Math.Tau * i / 20) <= -.77));
        var mirror = Sprite(Mirror(0), 432, 195);
        Cycle(mirror, 12, 2.5, Mirror);
        Loop(duckling, "transform.translation.x", 5, 1.6, 1.13, 0, -1.13, -1.6, -1.13, 0, 1.13, 1.6);
        Loop(mirror, "transform.translation.x", 5, 1.6, 1.13, 0, -1.13, -1.6, -1.13, 0, 1.13, 1.6);
        Loop(duckling, "position.y", 2.5, 188, 188.64, 188.9, 188.64, 188, 187.36, 187.1, 187.36, 188);

        // The heart rides with the duck. All layers belong to the scene and
        // are detached by its normal teardown, including on memory warnings.
        duckHeart = Add(duckling, new CGRect(0, -16, 24, 24), pixels, WildlifeTile(110, 84, 24, 24));
        duckHeart.Opacity = 0;
    }

    private void FinishWildlife()
    {
        if (duckling == null || duckHeart == null) return;
        duckling.RemoveAnimation("contentsRect");
        duckling.ContentsRect = DuckPose(true);
        duckHeart.Opacity = 1;
        if (motion && !UIAccessibility.IsReduceMotionEnabled)
            Frames(duckHeart, "transform.translation.y", 0, 1, Numbers(3, 2, 1, 0));
    }
}
