using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

internal static class WorldTargetPlan
{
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
