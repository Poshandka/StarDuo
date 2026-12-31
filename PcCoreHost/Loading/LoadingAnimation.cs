using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

internal sealed partial class LoadingScene
{
    private static void Frames(CALayer layer, string property, double start, double duration,
        NSObject[] values, bool repeat = false, bool discrete = false, string? key = null)
    {
        using var animation = CAKeyFrameAnimation.FromKeyPath(property);
        // Core Animation retains the values immediately. A launch can enqueue
        // several hops in a single turn, so release the binding wrappers now.
        animation.Values = values;
        foreach (var value in values) value.Dispose();
        animation.BeginTime = start;
        animation.Duration = duration;
        if (repeat) animation.RepeatCount = float.PositiveInfinity;
        if (discrete) animation.CalculationMode = CAAnimation.AnimationDiscrete;
        layer.AddAnimation(animation, key ?? property);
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
        using var normal = NSValue.FromCGRect(Pose(0));
        using var blink = NSValue.FromCGRect(Pose(1));
        using var smile = NSValue.FromCGRect(Pose(2));
        idle.Values = [normal, blink, smile, normal, blink, normal];
        idle.KeyTimes = [0, .06f, .085f, .205f, .694f, .722f];
        idle.CalculationMode = CAAnimation.AnimationDiscrete;
        idle.BeginTime = begin;
        idle.Duration = 3.2;
        idle.RepeatCount = float.PositiveInfinity;
        actor.AddAnimation(idle, "idle");

        if (pond)
        {
            // In a long wait the feet follow the same wave as the current pad.
            double phase = (begin - waveOrigin) * .3 * Math.Tau + route.Target * Math.PI / 4;
            var bob = new double[9];
            for (int i = 0; i < bob.Length; ++i) bob[i] = .9 * Math.Sin(phase + i * Math.PI / 4);
            Frames(actor, "transform.translation.y", begin, 10d / 3, Numbers(bob), repeat: true);
        }

        // Stay on this marker until real work completes. A little star or
        // bubble rises during a wait, changing to a heart near the destination.
        emotion.Position = new CGPoint(actor.Position.X + 3, actor.Position.Y - 12);
        if (route.Target >= route.Count - 1) emotion.ContentsRect = Region(340, 32, 9, 9);
        Frames(emotion, "opacity", begin, 3.2, Numbers(0, .1, 1, .95, 0, 0, 0, 0, 0, 0, 0), repeat: true);
        Frames(emotion, "transform.translation.y", begin, 3.2, Numbers(0, -1, -4, -6, -7, -7, -7, -7, -7, -7, -7), repeat: true);
    }

    private static NSObject[] Numbers(params double[] values) => values.Select(v => (NSObject)NSNumber.FromDouble(v)).ToArray();

    private void Finish(LoadingMotion.Frame end)
    {
        caption.ContentsRect = Region(320, 16, 56, 16);
        caption.Position = new CGPoint(320, caption.Position.Y);
        number.Hidden = true;
        foreach (var dot in dots) dot.Hidden = true;
        foreach (var spark in sparks) spark.RemoveAllAnimations();
        foreach (var ring in rings) ring.RemoveAllAnimations();
        reflection?.RemoveAnimation("position");
        foreach (var pin in finale)
        {
            pin.Hidden = false;
            Loop(pin, "opacity", 1.4, .65, 1, .65);
        }
        actor.ContentsRect = Pose(2);
        emotion.Position = new CGPoint(end.X + 3, end.Y - 17);
        emotion.ContentsRect = Region(340, 32, 9, 9);
        emotion.Opacity = 1;
        if (motion) Frames(emotion, "transform.translation.y", 0, .55, Numbers(7, 5, 2, 0));
        if (pond) FinishWildlife();
        else FinishSky();
    }

    internal void Advance(int next, bool animated = true)
    {
        double now = CAAnimation.CurrentMediaTime();
        if (!route.Advance(next, now)) return;
        using var pool = new NSAutoreleasePool();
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
                if (end.Percent == 100) Finish(end);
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
            Landings(now);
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
            // A short damped push is independent of the continuous wave.
            void Dip(double eventTime, string key)
            {
                if (eventTime + .64 < now) return;
                using var dip = CAKeyFrameAnimation.FromKeyPath("position.y");
                dip.Additive = true;
                dip.BeginTime = eventTime;
                dip.Duration = .64;
                var offsets = Numbers(0, .99, .97, .36, -.23, -.36, -.24, -.03, 0);
                dip.Values = offsets;
                foreach (var value in offsets) value.Dispose();
                pad.AddAnimation(dip, key);
            }
            if (i > 0) Dip(route.Landed(i), "touch");
            if (!current) Dip(left, "push");
            if (left <= now) continue;
            using var change = CAKeyFrameAnimation.FromKeyPath("contentsRect");
            change.BeginTime = now;
            change.Duration = left - now;
            change.CalculationMode = CAAnimation.AnimationDiscrete;
            using var unlit = NSValue.FromCGRect(Pad(i, 0));
            using var lit = NSValue.FromCGRect(Pad(i, 1));
            change.Values = [unlit, lit];
            change.KeyTimes = [0, (float)((land - now) / change.Duration)];
            pad.AddAnimation(change, "contentsRect");
        }
    }

    private void Landings(double start)
    {
        // Use a short, finite path per footfall. Distinct keys let a departing
        // ripple keep expanding while the next pad receives the landing.
        foreach (var spark in sparks) spark.RemoveAllAnimations();
        foreach (var ring in rings) ring.RemoveAllAnimations();
        for (int i = 1; i <= route.Target; ++i)
        {
            double takeoff = route.Left(i - 1), land = route.Landed(i);
            if (land + .65 < start) continue;
            var marker = route.At(land);
            if (pond)
            {
                Ripple(rings[0], marker.X - 16, takeoff, .60);
                Ripple(rings[1], marker.X, land, .65);
            }
            double lifetime = pond ? .32 : .54;
            if (land + lifetime < start) continue;
            for (int j = 0; j < sparks.Length; ++j)
            {
                int direction = j == 0 ? -1 : 1;
                var points = new NSObject[7];
                for (int k = 0; k < points.Length; ++k)
                {
                    double u = k / 6d;
                    double rise = pond ? 16 * u * (1 - u) : (j == 0 ? 10.26 : 7.56) * u;
                    points[k] = NSValue.FromCGPoint(new CGPoint(
                        marker.X + direction * (pond ? 5 + 6 * u : 4 + 2.7 * u), marker.Y + (pond ? 9 : 7) - rise));
                }
                Frames(sparks[j], "position", land, lifetime, points, key: "spark" + i);
                Frames(sparks[j], "opacity", land, lifetime, Numbers(1, 0), key: "light" + i);
            }

            void Ripple(CALayer layer, double x, double time, double seconds)
            {
                if (time + seconds <= start) return;
                using var point = NSValue.FromCGPoint(new CGPoint(x, 195));
                using var hold = CABasicAnimation.FromKeyPath("position");
                hold.From = point;
                hold.To = point;
                hold.BeginTime = time;
                hold.Duration = seconds;
                layer.AddAnimation(hold, "origin" + i);
                Frames(layer, "transform.scale", time, seconds, Numbers(.57, 1.22), key: "spread" + i);
                Frames(layer, "opacity", time, seconds, Numbers(1, .56, .25, .06, 0), key: "ring" + i);
            }
        }
    }
}
