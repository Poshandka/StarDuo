using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

internal sealed partial class LoadingScene
{
    private static void Frames(CALayer layer, string property, double start, double duration,
        NSObject[] values, bool repeat = false, bool discrete = false)
    {
        using var animation = CAKeyFrameAnimation.FromKeyPath(property);
        animation.Values = values;
        animation.BeginTime = start;
        animation.Duration = duration;
        if (repeat) animation.RepeatCount = float.PositiveInfinity;
        if (discrete) animation.CalculationMode = CAAnimation.AnimationDiscrete;
        layer.AddAnimation(animation, property);
    }

    private void Loop(CALayer layer, string property, double duration, params double[] values)
    {
        if (motion) Frames(layer, property, 0, duration,
            values.Select(v => (NSObject)NSNumber.FromDouble(v)).ToArray(), repeat: true);
    }

    private static CGPoint Position(LoadingMotion.Frame frame) => new(frame.X, frame.Y);
    private static int Width(double x) => (int)Math.Round(x) - 216;
    private static CGRect RailBounds(double x) => new(0, 0, Width(x), 32);
    private static CGRect RailImage(double x) => Region(0, 48, Width(x), 32);

    private void LightTrail(double x)
    {
        if (rail == null) return;
        rail.Bounds = RailBounds(x);
        rail.ContentsRect = RailImage(x);
    }

    private void Rest(double begin)
    {
        using var idle = CAKeyFrameAnimation.FromKeyPath("contentsRect");
        idle.Values = [NSValue.FromCGRect(Pose(0)), NSValue.FromCGRect(Pose(1)),
            NSValue.FromCGRect(Pose(2)), NSValue.FromCGRect(Pose(0))];
        idle.KeyTimes = [0, .11f, .14f, .26f];
        idle.CalculationMode = CAAnimation.AnimationDiscrete;
        idle.BeginTime = begin;
        idle.Duration = 3.2;
        idle.RepeatCount = float.PositiveInfinity;
        actor.AddAnimation(idle, "idle");

        // Stay on this marker until real work completes. A little star or
        // bubble rises during a wait, changing to a heart near the destination.
        emotion.Position = new CGPoint(actor.Position.X + 3, actor.Position.Y - 12);
        if (route.Target >= route.Count - 1) emotion.ContentsRect = Region(340, 32, 9, 9);
        Frames(emotion, "opacity", begin, 3.2, Numbers(0, .1, 1, .95, 0, 0, 0, 0, 0, 0, 0), repeat: true);
        Frames(emotion, "transform.translation.y", begin, 3.2, Numbers(0, -1, -4, -6, -7, -7, -7, -7, -7, -7, -7), repeat: true);
    }

    private static NSObject[] Numbers(params double[] values) => values.Select(v => (NSObject)NSNumber.FromDouble(v)).ToArray();

    internal void Advance(int next, bool animated = true)
    {
        double now = CAAnimation.CurrentMediaTime();
        if (!route.Advance(next, now)) return;
        bool animate = animated && motion && !UIAccessibility.IsReduceMotionEnabled;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        try
        {
            actor.RemoveAllAnimations();
            emotion.RemoveAllAnimations();
            var end = route.At(route.End);
            actor.Position = Position(end);
            if (reflection != null) reflection.Position = new CGPoint(end.X, 205);
            LightTrail(end.X);
            number.ContentsRect = Percent(end.Percent);
            UpdatePads(now, animate);
            if (!animate)
            {
                number.RemoveAllAnimations();
                rail?.RemoveAllAnimations();
                if (end.Percent == 100)
                {
                    caption.ContentsRect = Region(320, 16, 56, 16);
                    caption.Position = new CGPoint(320, caption.Position.Y);
                    number.Hidden = true;
                    foreach (var dot in dots) dot.Hidden = true;
                }
                return;
            }

            // Sample a single finite timeline for position, pose, text and
            // effects. Core Animation keeps running while SMAPI owns the UI.
            double duration = route.End + .15 - now;
            int samples = (int)Math.Ceiling(duration * 50) + 1;
            var frames = new LoadingMotion.Frame[samples];
            for (int i = 0; i < samples; i++)
                frames[i] = route.At(now + duration * i / (samples - 1));

            void Track(CALayer layer, string property, Func<LoadingMotion.Frame, NSObject> value, bool discrete = false)
                => Frames(layer, property, now, duration, Array.ConvertAll(frames, f => value(f)), discrete: discrete);

            Track(actor, "position", f => NSValue.FromCGPoint(Position(f)));
            Track(actor, "contentsRect", f => NSValue.FromCGRect(Pose(f.Pose)), true);
            Track(number, "contentsRect", f => NSValue.FromCGRect(Percent(f.Percent)), true);
            if (rail != null)
            {
                Track(rail, "bounds", f => NSValue.FromCGRect(RailBounds(f.X)), true);
                Track(rail, "contentsRect", f => NSValue.FromCGRect(RailImage(f.X)), true);
            }
            if (reflection != null)
                Track(reflection, "position", f => NSValue.FromCGPoint(new CGPoint(f.X, 205)));
            Landings(now, duration + .5);
            Rest(now + duration);
        }
        finally { CATransaction.Commit(); }
    }

    private void UpdatePads(double now, bool animate)
    {
        // Each lily pad has three states: untouched, supporting, and flowered.
        // The old one blossoms at takeoff and the next one lights on landing.
        for (int i = 0; i < pads.Length && i <= route.Target; ++i)
        {
            CALayer pad = pads[i];
            bool current = i == route.Target;
            pad.ContentsRect = Pad(i, current ? 1 : 2);
            pad.RemoveAnimation("contentsRect");
            if (!animate) continue;
            double land = i == 0 ? now : Math.Max(now, route.Landed(i));
            double left = current ? land : route.Left(i);
            if (left <= now) continue;
            using var change = CAKeyFrameAnimation.FromKeyPath("contentsRect");
            change.BeginTime = now;
            change.Duration = left - now;
            change.CalculationMode = CAAnimation.AnimationDiscrete;
            change.Values = [NSValue.FromCGRect(Pad(i, 0)), NSValue.FromCGRect(Pad(i, 1))];
            change.KeyTimes = [0, (float)((land - now) / change.Duration)];
            pad.AddAnimation(change, "contentsRect");
        }
    }

    private void Landings(double start, double duration)
    {
        int count = (int)Math.Ceiling(30 * duration) + 1;
        NSObject[] left = new NSObject[count], right = new NSObject[count], alpha = new NSObject[count];
        NSObject[] water = new NSObject[count], width = new NSObject[count], fade = new NSObject[count];
        int i = 0;
        for (int j = 0; j < count; ++j)
        {
            double time = start + duration * j / (count - 1);
            while (i < route.Target && route.Landed(i + 1) <= time) ++i;
            double age = i == 0 ? 1 : time - route.Landed(i);
            double u = Math.Min(1, age / (pond ? .32 : .54));
            var marker = route.At(i == 0 ? route.Left(0) : route.Landed(i));
            double y = marker.Y + 7;
            double rise = pond ? 16 * u * (1 - u) : 9 * u;
            left[j] = NSValue.FromCGPoint(new CGPoint(marker.X - 4 - 6 * u, y - rise));
            right[j] = NSValue.FromCGPoint(new CGPoint(marker.X + 4 + 6 * u, y - rise * .8));
            alpha[j] = NSNumber.FromDouble(1 - u);
            if (splash == null) continue;
            if (i < route.Target && time >= route.Left(i)) age = time - route.Left(i);
            double v = Math.Min(1, age / .63);
            water[j] = NSValue.FromCGPoint(new CGPoint(marker.X, 195));
            width[j] = NSNumber.FromDouble(.57 + .65 * v);
            fade[j] = NSNumber.FromDouble((1 - v) * (1 - v));
        }
        Frames(sparks[0], "position", start, duration, left, discrete: true);
        Frames(sparks[1], "position", start, duration, right, discrete: true);
        foreach (var spark in sparks) Frames(spark, "opacity", start, duration, alpha);
        if (splash == null) return;
        Frames(splash, "position", start, duration, water, discrete: true);
        Frames(splash, "transform.scale", start, duration, width);
        Frames(splash, "opacity", start, duration, fade);
    }
}
