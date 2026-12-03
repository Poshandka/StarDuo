namespace StarDuo.ModRuntime;

public static class TabletUiScale
{
    // Zero on hosts that use the PC game's original scale. The iPad host sets this
    // before creating the game, including when launching directly into a save.
    public static float PixelsPerPoint { get; set; }

    public static float Apply(float gameScale, int width, int height)
    {
        if (PixelsPerPoint <= 0 || width <= 0 || height <= 0)
            return gameScale;

        // At 100%, a stock 64-pixel inventory slot should occupy 56 UIKit points.
        // Reserve a logical canvas for the shop, tabbed menus and their outer buttons
        // when the game is in the upper pane or the user resizes an iPad window.
        float preferred = gameScale * PixelsPerPoint * (56f / 64f);
        float fit = Math.Min(width / 1200f, height / 760f);
        return Math.Min(preferred, fit);
    }
}
