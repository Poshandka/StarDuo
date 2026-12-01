using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

/// <summary>Small native loading page; the shared launcher and game UI are unchanged.</summary>
internal sealed class StartupLoadingController : UIViewController
{
    private readonly UILabel message = new()
    {
        TranslatesAutoresizingMaskIntoConstraints = false, TextColor = UIColor.White,
        TextAlignment = UITextAlignment.Center, Lines = 2,
        Font = UIFont.PreferredBody, AccessibilityIdentifier = "StarDuoLoadingMessage",
    };
    private readonly UIProgressView progress = new(UIProgressViewStyle.Default)
    { TranslatesAutoresizingMaskIntoConstraints = false, Hidden = true };

    public override void ViewDidLoad()
    {
        base.ViewDidLoad(); View!.BackgroundColor = UIColor.Black;
        var spinner = new LoadingSpinner { TranslatesAutoresizingMaskIntoConstraints = false };
        View.AddSubviews(spinner, message, progress);
        NSLayoutConstraint.ActivateConstraints([
            spinner.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            spinner.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor),
            spinner.WidthAnchor.ConstraintEqualTo(LoadingSpinner.Size),
            spinner.HeightAnchor.ConstraintEqualTo(LoadingSpinner.Size),
            message.TopAnchor.ConstraintEqualTo(spinner.BottomAnchor, 22),
            message.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            message.WidthAnchor.ConstraintLessThanOrEqualTo(View.WidthAnchor, .8f),
            progress.TopAnchor.ConstraintEqualTo(message.BottomAnchor, 18),
            progress.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            progress.WidthAnchor.ConstraintEqualTo(View.WidthAnchor, .55f),
        ]);
    }

    public void Show(string text, double? fraction = null)
    {
        _ = View;
        message.Text = text; progress.Hidden = fraction is null;
        if (fraction.HasValue) progress.Progress = (float)Math.Clamp(fraction.Value, 0, 1);
        if (View?.Window != null && fraction is null)
        {
            View.LayoutIfNeeded();
            CATransaction.Flush();
        }
    }

    private sealed class LoadingSpinner : UIView
    {
        internal const int Size = 36;
        private const string AnimationKey = "loadingRotation";

        internal LoadingSpinner()
        {
            using var path = UIBezierPath.FromArc(new CGPoint(Size / 2, Size / 2), Size / 2 - 3,
                0, (System.Runtime.InteropServices.NFloat)(Math.PI * 1.55), true);
            Layer.AddSublayer(new CAShapeLayer {
                Path = path.CGPath, StrokeColor = UIColor.White.CGColor, LineWidth = 3,
                LineCap = CAShapeLayer.CapRound, FillColor = UIColor.Clear.CGColor,
            });
        }

        public override void MovedToWindow()
        {
            base.MovedToWindow();
            if (Window is null)
            {
                Layer.RemoveAnimation(AnimationKey);
                return;
            }

            // Core Animation keeps this moving while the game initializes on the main thread.
            using var rotation = CABasicAnimation.FromKeyPath("transform.rotation.z");
            rotation.From = NSNumber.FromDouble(0);
            rotation.To = NSNumber.FromDouble(Math.Tau);
            rotation.Duration = 0.9;
            rotation.RepeatCount = float.PositiveInfinity;
            Layer.AddAnimation(rotation, AnimationKey);
        }
    }
}
