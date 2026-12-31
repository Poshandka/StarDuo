using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

// The island is drawn once, without loading a game texture or starting a display link.
internal sealed class SproutScene : UIView
{
    private readonly Island island = new();
    private readonly CALayer[] lights = new CALayer[8];

    internal SproutScene() : base(new CGRect(0, 0, 288, 120))
    {
        AddSubview(island);
        (int x, int y)[] points = [(33,57), (74,24), (89,76), (56,92), (196,35), (233,68), (255,21), (209,91)];
        for (int i = 0; i < lights.Length; i++)
        {
            var (x, y) = points[i];
            int r = i % 3 == 1 ? 5 : 2;
            using var path = UIBezierPath.FromRect(new CGRect(0, r - 1, 2 * r, 2));
            path.AppendPath(UIBezierPath.FromRect(new CGRect(r - 1, 0, 2, 2 * r)));
            var light = new CAShapeLayer { Frame = new CGRect(x, y, 2 * r, 2 * r), Path = path.CGPath,
                FillColor = (r > 2 ? UIColor.FromRGB(255, 214, 133) : UIColor.FromRGB(129, 205, 204)).CGColor };
            Layer.AddSublayer(lights[i] = light);
        }
    }

    public override void MovedToWindow()
    {
        base.MovedToWindow();
        Pause();
        if (Window == null || UIAccessibility.IsReduceMotionEnabled) return;
        using var lift = CABasicAnimation.FromKeyPath("transform.translation.y");
        lift.From = NSNumber.FromInt32(3);
        lift.To = NSNumber.FromInt32(-4);
        lift.Duration = 1.35;
        lift.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
        lift.AutoReverses = true;
        lift.RepeatCount = float.PositiveInfinity;
        island.Layer.AddAnimation(lift, "lift");
        for (int i = 0; i < lights.Length; i++)
        {
            using var shine = CABasicAnimation.FromKeyPath("opacity");
            shine.From = NSNumber.FromDouble(.18);
            shine.To = NSNumber.FromInt32(1);
            shine.AutoReverses = true;
            shine.Duration = .72 + .12 * (i % 4);
            shine.TimeOffset = i * .71;
            shine.RepeatCount = float.PositiveInfinity;
            lights[i].AddAnimation(shine, "shine");
        }
    }

    internal void Pause()
    {
        island.Layer.RemoveAnimation("lift");
        foreach (var light in lights) light.RemoveAnimation("shine");
    }

    private sealed class Island : UIView
    {
        private static readonly string[] Pixels = [
            "             ######  ",
            "           ##yyyyg#  ",
            "          #yylgggd#  ",
            "  ###### #yllgggd#   ",
            "  #yyyll##lllgdd#    ",
            "  #glllgg#lgdd##     ",
            "   #ggggd#g###       ",
            "    ##ddd#l#         ",
            "      ####l#         ",
            "         #g#         ",
            "    ###  #g#  ###    ",
            "  ##yyl##lg###lyy##  ",
            " #yllllyyllllylllgl# ",
            "#llgglllllggllgggggd#",
            "#dgddgggggddggddgddw#",
            " #woo#dddwowddwooww# ",
            " #wowoowooowwowwbu#  ",
            "  #wwwwwbwwwbbbuu#   ",
            "   ##wbbbwbbubu##    ",
            "     ##bubuuu##      ",
            "       ##uu##        ",
            "         ##          "
        ];

        internal Island() : base(new CGRect(102, 16, 84, 88)) { Opaque = false; }

        public override void Draw(CGRect rect)
        {
            using var g = UIGraphics.GetCurrentContext()!;
            g.SetShouldAntialias(false);
            var palette = new Dictionary<char, UIColor> {
                ['#'] = UIColor.FromRGB(9, 25, 47), ['y'] = UIColor.FromRGB(247, 236, 144),
                ['l'] = UIColor.FromRGB(175, 225, 109), ['g'] = UIColor.FromRGB(84, 181, 117),
                ['d'] = UIColor.FromRGB(36, 113, 103), ['o'] = UIColor.FromRGB(235, 159, 89),
                ['w'] = UIColor.FromRGB(178, 99, 69), ['b'] = UIColor.FromRGB(112, 65, 75),
                ['u'] = UIColor.FromRGB(75, 54, 81)
            };
            for (int y = 0; y < Pixels.Length; ++y)
                for (int x = 0; x < Pixels[y].Length; ++x)
                    if (palette.TryGetValue(Pixels[y][x], out var color))
                    {
                        g.SetFillColor(color.CGColor);
                        g.FillRect(new CGRect(x * 4, y * 4, 4, 4));
                    }
        }
    }
}
