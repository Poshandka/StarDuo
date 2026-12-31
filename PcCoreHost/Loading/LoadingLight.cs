using CoreAnimation;
using CoreGraphics;
using Foundation;

internal sealed partial class LoadingScene
{
    // The narrow mask sweeps across the actual letter pixels. Its travel and
    // the scattered lights are independent of the game's progress events.
    private void Highlights(CGImage atlas)
    {
        CALayer Tile(CGRect tile, int x, int y, int w, int h) =>
            Add(stage, new CGRect(x, y, w, h), atlas, tile);

        double now = CAAnimation.CurrentMediaTime();
        if (motion)
        {
            var letters = Tile(Region(0, 118, 112, 22), 264, pond ? 71 : 104, 112, 22);
            letters.Opacity = .56f;
            var band = new CALayer {
                Frame = new CGRect(-24, 0, 24, 22), Contents = atlas, ContentsRect = Region(112, 118, 24, 22),
                MagnificationFilter = CALayer.FilterNearest
            };
            layers.Add(band);
            letters.Mask = band;
            using var sweep = CAKeyFrameAnimation.FromKeyPath("position.x");
            sweep.Duration = 5;
            sweep.BeginTime = now;
            sweep.RepeatCount = float.PositiveInfinity;
            using var start = NSNumber.FromDouble(-12);
            using var end = NSNumber.FromDouble(124);
            sweep.Values = [start, start, end, end];
            sweep.KeyTimes = [0, .74f, 1f - .003f, 1];
            band.AddAnimation(sweep, "sweep");
        }

        // One translucent cluster per area, instead of a layer per pixel.
        void Shimmer(CGRect tile, int x, int y, int w, int h, double shift, double peak)
        {
            if (!motion) return;
            var light = Tile(tile, x, y, w, h);
            double phase = ((x * 29 + y * 13) & 63) / 64d;
            double duration = pond ? 2.5 : 10d / (2 + ((x + y) & 3));
            Frames(light, "opacity", now - phase * duration, duration, pond
                ? Numbers(0, .02, peak * .27, peak, peak * .27, .02, 0)
                : Numbers(.06, peak * .52, peak, peak * .52, .06), repeat: true);
            if (shift != 0)
                Frames(light, "transform.translation.x", now - phase * 3.33, 3.33,
                    Numbers(shift, 0, -shift, 0, shift), repeat: true);
        }

        if (pond)
        {
            for (int row = 0; row < 6; ++row)
            {
                int y = 140 + row * 36;
                for (int col = 0; col < 8; ++col)
                {
                    int x = col * 80 + (row * 19 + col * 13) % 22;
                    if (row is 1 or 2 && col is >= 2 and <= 5) continue;
                    if (row >= 4 && col is 0 or 7) continue;
                    int pattern = (row * 3 + col) % 4;
                    Shimmer(Region(86 + pattern % 2 * 64, 48 + pattern / 2 * 23, 64, 23),
                        x, y + (row * 11 + col * 7) % 9, 64, 23, 3, .78);
                }
            }
            for (int i = 0; i < 5; ++i)
                Shimmer(Region(86 + (i % 2) * 64, 48, 64, 23),
                    458 - 4 * i, 146 + 19 * i, 39 + 5 * i, 21, 2, .98);
            return;
        }

        // Faint points on the painting remain visible while brighter stars pulse.
        for (int i = 0; i < 23; i++)
        {
            int x = (i * 167 + 31) % 565, y = (i * 91 + 32) % 349 - 38;
            if (y is > 55 and < 245 && x is > 146 and < 430) continue;
            // The last landing pose occupies columns 176–215 on the lower row.
            Shimmer(Region(216 + i % 2 * 84, 48 + i / 2 % 2 * 44, 84, 44), x, y, 84, 44, 0, .87);
        }
        (int x, int y)[] stars = [(178,146), (120,83), (419,48), (369,291), (457,149), (538,253),
            (217,253), (72,197), (452,225), (206,70), (569,115), (290,31), (54,41),
            (250,116), (243,111), (390,116), (397,111)];
        foreach (var (x,y) in stars)
        {
            int size = y == 111 ? 4 : 9;
            var light = Tile(Star, x - size / 2, y - size / 2, size, size);
            if (!motion) continue;
            double start = now - (x % 20) / 6d;
            Frames(light, "opacity", start, 10d / 3, Numbers(.26, .62, 1, .62, .26), repeat: true);
            Frames(light, "transform.scale", start, 10d / 3, Numbers(.48, .78, 1, .78, .48), repeat: true);
        }
    }

    // The rail itself clips the sparkle wave at the last earned marker.
    private void TrailGlints(CGImage atlas)
    {
        if (rail == null) return;
        rail.MasksToBounds = true;
        double now = CAAnimation.CurrentMediaTime();
        for (int i = 0; i < route.Count; ++i)
        {
            double y = 10 + Math.Round(10 * Math.Sin(Math.PI * i / route.Count));
            var glint = Add(rail, new CGRect(9 + i * 11, y - 3, 7, 7), atlas, Star);
            Frames(glint, "opacity", now + i * .075 - Math.Tau / 4.8, Math.Tau / 4.8,
                Numbers(1, .46, .03, 0, 0, 0, 0, 0, .03, .46, 1), repeat: true);
        }
    }
}
