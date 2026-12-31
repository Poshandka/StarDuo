using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

internal sealed partial class LoadingScene
{
    private CALayer[]? hangers, meteors;
    private CALayer? finishStar;

    private static CGRect Ornament(int x, int y, int w, int h) => new(x / 104d, y / 344d, w / 104d, h / 344d);

    private void BuildSky()
    {
        using var sheet = UIImage.FromFile(prefix + "Ornaments.png");
        using var image = sheet?.CGImage;
        if (image is not { Width: 104, Height: 344 }) return;

        CALayer Tile(CALayer parent, int x, int y, int u, int v, int w, int h) =>
            Add(parent, new CGRect(x, y, w, h), image, Ornament(u, v, w, h));

        void WaveLoop(CALayer layer, string key, double period, double phase, double amplitude, double center = 0)
        {
            if (!motion) return;
            double[] values = new double[9];
            for (int i = 0; i < values.Length; i++)
                values[i] = center + amplitude * Math.Sin(phase + i * Math.PI / 4);
            Loop(layer, key, period, values);
        }

        // Each straight string extends into the overscan. Its decorated lower
        // end pivots as one piece, so the moving cord never leaves the sprite.
        CALayer Hang(int x, int y, int size, int u, int v, int width, int height)
        {
            var thread = Tile(stage, x - 1, -340, 0, 0, 3, 340);
            thread.AnchorPoint = new CGPoint(1d / 3, 1);
            thread.Position = new CGPoint(x, 0);
            var pivot = Add(thread, new CGRect(1, 340, 1, 1));
            pivot.AnchorPoint = new CGPoint(0, 0);
            pivot.Position = new CGPoint(1, 340);
            WaveLoop(pivot, "transform.rotation", 5, x, -1.2 * size / y);
            WaveLoop(pivot, "transform.scale.y", 5, x, 1.5 / y, 1);

            int radius = size * 16;
            var halo = Add(pivot, new CGRect(-radius, y - radius, radius * 2, radius * 2), image, Ornament(4, 0, 96, 96));
            halo.Opacity = .17f;
            WaveLoop(halo, "opacity", 10d / 3, Math.PI / 2, .04, .17);
            var body = Tile(pivot, -width / 2, 0, u, v, width, height);
            if (size == 3)
            {
                var glint = Tile(pivot, -2, y - 16, 76, 98, 24, 24);
                glint.Opacity = .74f;
                WaveLoop(glint, "opacity", 5d / 3, Math.PI / 2, .21, .74);
            }
            else if (size == 2 && motion)
            {
                NSObject[] blink = new NSObject[10];
                for (int i = 0; i < blink.Length; i++)
                    blink[i] = NSValue.FromCGRect(Ornament(i is 4 or 5 ? u + width : u, v, width, height));
                Frames(body, "contentsRect", 0, 10d / 3, blink, repeat: true, discrete: true);
            }
            return thread;
        }

        hangers = [Hang(76, 97, 1, 44, 96, 16, 108), Hang(118, 42, 2, 4, 204, 28, 60),
            Hang(519, 85, 3, 4, 96, 40, 108), Hang(574, 53, 1, 60, 96, 16, 64)];

        finishStar = Tile(stage, 414, 151, 60, 204, 36, 32);
        WaveLoop(finishStar, "transform.translation.y", 10d / 3, Math.PI / 2, 1.64);
        var start = Tile(stage, 187, 150, 4, 300, 32, 32);
        WaveLoop(start, "transform.translation.y", 10d / 3, 0, 1.3);
        foreach (var (x, u) in new[] { (198, 46), (216, 94), (425, 84), (443, 66) })
        {
            int radius = x is 198 or 443 ? 9 : 4;
            var star = Tile(stage, x - radius, 204 - radius, u - radius, 316 - radius, radius * 2, radius * 2);
            star.Opacity = .71f;
            WaveLoop(star, "transform.translation.y", 2.5, x + Math.PI / 2, 1.6);
            WaveLoop(star, "opacity", 2.5, x, .25, .71);
        }

        if (!motion) return;
        double now = CAAnimation.CurrentMediaTime();
        meteors = new CALayer[2];
        for (int i = 0; i < meteors.Length; i++)
        {
            var meteor = meteors[i] = Tile(stage, 278 + i * 206, -18, 4, 268, 40, 32);
            meteor.Opacity = 0;
            double begin = now + 1.2 + 4.6 * i;
            MeteorTrack(meteor, begin, "transform.translation.x", 0, -121);
            MeteorTrack(meteor, begin, "transform.translation.y", 0, 60);
            MeteorTrack(meteor, begin, "opacity", 0, .5, .866, 1, .866, .5, 0);
        }
    }

    // The trail's per-pixel falloff is painted once. Each crossing takes
    // 1.09 s of the 10 s cycle, then stays invisible until its next pass.
    private static void MeteorTrack(CALayer layer, double begin, string property, params double[] samples)
    {
        using var animation = CAKeyFrameAnimation.FromKeyPath(property);
        NSNumber[] times = new NSNumber[samples.Length + 1];
        for (int i = 0; i < samples.Length; i++) times[i] = NSNumber.FromDouble(.109 * i / (samples.Length - 1));
        times[^1] = NSNumber.FromDouble(1);
        var values = Numbers([.. samples, samples[^1]]);
        animation.Values = values;
        animation.KeyTimes = times;
        animation.BeginTime = begin;
        animation.Duration = 10;
        animation.RepeatCount = float.PositiveInfinity;
        layer.AddAnimation(animation, property);
        foreach (var value in values) value.Dispose();
        foreach (var time in times) time.Dispose();
    }

    private void LayoutSky(bool tall, CGRect bounds, double scale)
    {
        if (hangers == null) return;
        double half = bounds.Width / (2 * scale);
        double top = Math.Max(0, 180 - bounds.Height / (2 * scale));
        double inset = Math.Max(0, (tall ? 224 : 270) - half);
        double drop = Math.Max(0, top - 26);
        hangers[0].Position = new CGPoint((tall ? 128 : 76) + inset, drop);
        hangers[1].Position = new CGPoint((tall ? 171 : 118) + inset, drop);
        hangers[2].Position = new CGPoint((tall ? 485 : 519) - inset, drop);
        hangers[3].Position = new CGPoint((tall ? 528 : 574) - inset, drop);
        if (meteors == null) return;
        meteors[0].Position = new CGPoint(298, top - 2);
        meteors[1].Position = new CGPoint(Math.Min(504, 300 + half), top - 2);
    }

    private void FinishSky()
    {
        if (finishStar != null) finishStar.ContentsRect = Ornament(60, 240, 36, 32);
    }
}
