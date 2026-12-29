using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI.Framework.ModLoading;

internal static class SliceChecks
{
    // Keep the XNA delegate types outside Main until the test-only Steam
    // resolver has loaded the managed macOS libraries on arm64.
    internal static void Run(string file, Action<string, string> roundTrip, Action<bool, string> check)
    {
        bool called = false;
        try
        {
            AppContext.SetData("StarDuo.AtUpload", (Action<Texture2D, Color[]>)((_, _) => { }));
            roundTrip(file, "8.1.1");
            AppContext.SetData("StarDuo.AtSlice", (Func<Texture2D, Rectangle, Color[], bool>)((_, area, colors) =>
            {
                called = area.Y == 3 && colors.Length == 4;
                return true;
            }));
            roundTrip(file, "8.1.1");
            if (HostedTextureText.Copy != null)
            {
                HostedTextureText.ReadSlice(null!, 0, new Rectangle(0, 3, 2, 2), new Color[4], 0, 4);
                check(called, "split forwards row and destination to host");
            }
        }
        finally
        {
            HostedTextureText.Uploaded = null;
            HostedTextureText.Copy = null;
            AppContext.SetData("StarDuo.AtUpload", null);
            AppContext.SetData("StarDuo.AtSlice", null);
        }
    }
}
