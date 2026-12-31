using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

internal static class WorldTargetPlan
{
    // A pinch can reverse before the 3 s spare expires. During automatic
    // tier changes the logical view is unchanged and the 4 s hold precludes
    // reuse of that old resolution. Do not keep it through the next warp.
    internal static bool KeepZoomSpare(int oldWidth, int oldHeight, int width, int height, bool pinching) =>
        pinching && (oldWidth != width || oldHeight != height);

    // Game1.SetWindowSize calculates logical dimensions with a float reciprocal.
    // Only bypass the intermediate 1:1 target on a pure zoom of a known view.
    internal static bool CanFitZoom(Point previousView, Point view, Point oldLogical, Point oldPixels,
        int width, int height, float zoom, Point wanted)
    {
        if (HostedWorldBudget.Holding || view.X <= 0 || view.Y <= 0 || previousView != view ||
            !float.IsFinite(zoom) || zoom <= 0 ||
            oldLogical.X != HostedWorldBudget.LogicalWidth || oldLogical.Y != HostedWorldBudget.LogicalHeight ||
            oldPixels.X != HostedWorldBudget.PixelWidth || oldPixels.Y != HostedWorldBudget.PixelHeight ||
            oldPixels.X <= 0 || oldPixels.Y <= 0 || oldLogical.X <= 0 || oldLogical.Y <= 0 ||
            wanted.X <= 0 || wanted.Y <= 0 || wanted.X >= width || wanted.Y >= height ||
            (width == oldLogical.X && height == oldLogical.Y)) return false;
        float inverse = 1f / zoom;
        return width == System.Math.Ceiling(view.X * inverse) && height == System.Math.Ceiling(view.Y * inverse);
    }

    // A view can report the same drawable again when a menu opens. Only
    // carry the already applied size, never a pending quality request.
    internal static bool CanCarryTarget(int width,int height,int actualWidth,int actualHeight,Point wanted,bool pending)
    {
        return !pending && width>0 && height>0 && actualWidth>0 && actualHeight>0 &&
            width==HostedWorldBudget.LogicalWidth && height==HostedWorldBudget.LogicalHeight &&
            actualWidth==HostedWorldBudget.PixelWidth && actualHeight==HostedWorldBudget.PixelHeight &&
            actualWidth==wanted.X && actualHeight==wanted.Y &&
            actualWidth<width && actualHeight<height;
    }
}
