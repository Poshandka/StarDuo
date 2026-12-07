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

        // Reserve a logical canvas for the shop, tabbed menus and their outer buttons.
        float preferred = gameScale * PixelsPerPoint * (56f / 64f);
        float fit = Math.Min(width / 1200f, height / 760f);
        return Compact(Math.Min(preferred, fit));
    }

    public static float Compact(float scale)
    {
        if (PixelsPerPoint <= 0 || scale <= 0) return scale;
        // Use the on-screen size of a 64-pixel slot. A 56-point slot becomes 50.4;
        // a 44-point slot becomes 42. Small windows and small user settings keep
        // their existing touch area once the slot is 40 points or smaller.
        float smallSlotScale = PixelsPerPoint * (40f / 64f);
        float reduction = Math.Min(scale * 0.10f, Math.Max(0f, scale - smallSlotScale) * 0.5f);
        return scale - reduction;
    }
}
