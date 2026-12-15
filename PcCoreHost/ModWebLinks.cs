using Foundation;
using UIKit;

internal static class ModWebLinks
{
    private static int pending;

    internal static void Configure(Func<UIWindow?> currentWindow, string documents, bool isolated)
    {
        AppContext.SetData("StarDuo.ModDocuments", documents);
        // Desktop clipboard calls are synchronous. Do not block a worker on
        // the UI thread, read in the background, or expose real data to QA.
        UIPasteboard? testBoard = null;
        UIPasteboard Clipboard()
        {
            if (!NSThread.IsMain || currentWindow()?.WindowScene?.ActivationState != UISceneActivationState.ForegroundActive)
                throw new InvalidOperationException("Clipboard access requires the foreground game thread.");
            if (!isolated) return UIPasteboard.General;
            return testBoard ??= UIPasteboard.GetUnique() ?? throw new InvalidOperationException("No isolated pasteboard.");
        }
        AppContext.SetData("StarDuo.HasText", (Func<bool>)(() => Clipboard().HasStrings));
        AppContext.SetData("StarDuo.ReadText", (Func<string>)(() => Clipboard().String ?? string.Empty));
        AppContext.SetData("StarDuo.WriteText", (Action<string>)(value => Clipboard().String = value));
        AppContext.SetData("StarDuo.RequestModLink", (Action<string>)(address =>
        {
            if (Interlocked.Exchange(ref pending, 1) != 0)
                return;
            UIApplication.SharedApplication.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    // The launch window and the game window are different.
                    var window = currentWindow();
                    var owner = window?.RootViewController;
                    if (window?.WindowScene?.ActivationState != UISceneActivationState.ForegroundActive
                        || owner?.View?.Window == null || owner.PresentedViewController != null
                        || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
                        || uri.Scheme is not ("https" or "http") || uri.IsLoopback || uri.UserInfo.Length != 0
                        || NSUrl.FromString(uri.AbsoluteUri) is not { } target
                        || !string.Equals(target.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase))
                        return;
                    var alert = UIAlertController.Create("允许 Mod 打开网页？",
                        uri.Scheme + "://" + uri.IdnHost + (uri.IsDefaultPort ? "" : ":" + uri.Port) + "\n" + uri.PathAndQuery,
                        UIAlertControllerStyle.Alert);
                    alert.AddAction(UIAlertAction.Create("取消", UIAlertActionStyle.Cancel, null));
                    alert.AddAction(UIAlertAction.Create("打开网页", UIAlertActionStyle.Default, _ =>
                        UIApplication.SharedApplication.OpenUrl(target, new UIApplicationOpenUrlOptions(), null)));
                    owner.PresentViewController(alert, true, null);
                }
                finally { Volatile.Write(ref pending, 0); }
            });
        }));
    }
}
