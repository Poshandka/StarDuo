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
        var spinner = new UIActivityIndicatorView(UIActivityIndicatorViewStyle.Large)
        { TranslatesAutoresizingMaskIntoConstraints = false, Color = UIColor.White };
        View.AddSubviews(spinner, message, progress);
        NSLayoutConstraint.ActivateConstraints([
            spinner.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            spinner.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor, -28),
            message.TopAnchor.ConstraintEqualTo(spinner.BottomAnchor, 22),
            message.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            message.WidthAnchor.ConstraintLessThanOrEqualTo(View.WidthAnchor, .8f),
            progress.TopAnchor.ConstraintEqualTo(message.BottomAnchor, 18),
            progress.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),
            progress.WidthAnchor.ConstraintEqualTo(View.WidthAnchor, .55f),
        ]);
        spinner.StartAnimating();
    }

    public void Show(string text, double? fraction = null)
    {
        _ = View;
        message.Text = text; progress.Hidden = fraction is null;
        if (fraction.HasValue) progress.Progress = (float)Math.Clamp(fraction.Value, 0, 1);
        if (View?.Window != null && fraction is null)
        {
            View.LayoutIfNeeded();
            CoreAnimation.CATransaction.Flush();
        }
    }
}
