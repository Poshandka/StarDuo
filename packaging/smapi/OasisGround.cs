using System;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Aligns embedded desert artwork and the shop apron with DynamicShader's terrain.</summary>
public sealed class OasisGround
{
    private float[]? grid;
    private float bottom;
    private int rows;
    private const int Width = 50, Stride = Width + 1;

    internal bool UseTerrain { get; }
    internal OasisGround(bool useTerrain = true) => UseTerrain = useTerrain;

    // DesertTiles_Extended begins with five rows of opaque, painted rock,
    // shrine and cactus tiles. They share edges with the terrain. Standing
    // even one strip on its own base row tears holes at oblique angles.
    internal static sbyte[]? CliffSurface(sbyte[]? offsets)
    {
        ReadOnlySpan<sbyte> original = stackalloc sbyte[] { 1, 0, 1, 1, 2, 0, 0, 1, -1, 1, 0, 1, 0, 0, 0 };
        if (offsets is not { Length: 33 } || !offsets.AsSpan(0, original.Length).SequenceEqual(original))
            return null;
        var local = (sbyte[])offsets.Clone();
        // SemanticFlat follows the existing mesh without adding any rise.
        Array.Fill(local, (sbyte)-1, 0, original.Length);
        return local;
    }

    // The two original maps have the same shop at x=3..10, y=41..51.
    // The Back layer extends beyond the shop. Leave the cliff behind it and
    // the south ledge untouched, and fade out before the eastern footpath.
    /// <summary>Align a verified Oasis footprint once, before caching the terrain.</summary>
    public void Fit(int width, int height, int gullies, float[] corners)
    {
        grid = null;
        frame = default;
        if (!UseTerrain || width != Width || height is not (60 or 72) || gullies != 0 ||
            corners == null || corners.Length != (width + 1) * (height + 1)) return;

        int stride = width + 1;
        bottom = float.PositiveInfinity;
        for (int x = 0; x <= width; x++)
            bottom = MathF.Min(bottom, corners[height * stride + x]);
        if (!float.IsFinite(bottom)) return;
        float level = corners[52 * stride + 7]; // ground immediately outside the doorway
        if (!float.IsFinite(level)) return;
        for (int y = 44; y <= 55; y++)
        for (int x = 1; x <= 15; x++)
        {
            // A substituted landscape can share the shop tiles. Do not
            // level real steps, or leave a partially edited height field.
            float delta = corners[y * stride + x] - level;
            if (!float.IsFinite(delta) || MathF.Abs(delta) >= 48f) return;
        }

        for (int y = 44; y <= 55; y++)
        {
            float vertical = y == 44 || y == 55 ? .5f : 1f;
            for (int x = 1; x <= 15; x++)
            {
                float horizontal = x == 1 ? .5f : x <= 11 ? 1f : (16 - x) / 5f;
                int i = y * stride + x;
                float weight = vertical * horizontal;
                // Exact equality on the footing matters: facade projection
                // otherwise treats each roof strip as an independent slope.
                corners[i] = weight == 1f ? level : corners[i] + (level - corners[i]) * weight;
            }
        }
        grid = corners;
        rows = height;
    }

    private (int X, int Y, int Width, int Height) frame;
    private float focusX, extraMagnify;

    // If the map is narrower than the viewport DynamicShader skips horizontal
    // following, so a projected farmer can leave the screen. Panning farther
    // instead exposes empty triangles at the top. Frame the player and the
    // ground together. Do not alter game zoom, UI scale or world RT size.
    internal void Follow(int width, int height, float strength, int playerX, int playerY, int vanillaX, ref int x, ref int y)
    {
        frame = default;
        if ((UseTerrain && grid == null) || width <= 0 || height <= 0 || !(strength > 0f && strength <= .6f)) return;
        // Flat terrain still uses perspective. Its native bottom bound is
        // already correct, but an extra-wide viewport still loses the door.
        const int mapWidth = Width * 64;
        // At the top of the flat plane, projected scale is Magnify - Strength.
        // Reserve a small edge for rasterization and a terrain step scaled by
        // the visible fraction of the map. Only add optical overscan if a
        // lateral shift alone cannot cover both sides. Keep it constant while
        // walking so the lens doesn't pulse as the elevation changes.
        int inset = 2 + (grid == null ? 0 : (int)MathF.Ceiling(strength * Math.Min(width, mapWidth) / Width));
        int slack = mapWidth - width - 2 * inset;
        int adjustedX = slack >= 0
            ? Math.Clamp(vanillaX, inset, inset + slack)
            : inset + (int)MathF.Round(slack * (Math.Clamp(playerX, 0, mapWidth) / (float)mapWidth));
        float overscan = Math.Max(0, -slack) / (float)mapWidth;
        int adjustedY = y;
        if (overscan > 0f)
        {
            // Reclaim the lost headroom at screen Y=0, up to one tile.
            // Beyond that, Toolbar.draw flips a centered player's toolbar
            // to the top and covers the landscape controls.
            int headroom = Math.Min(64, (int)MathF.Round(height * .5f * overscan / (1f + overscan)));
            adjustedY = Math.Min(y, Math.Max(0, playerY - height / 2 - headroom));
        }
        int south = rows * 64 - height;
        if (grid != null && south >= 0 && y > south)
        {
            // Solve for projected Y = screen height at the lowest point on
            // the map's south edge. Recheck the center after shifting it.
            for (int i = 0; i < 3; i++)
            {
                float center = Sample(adjustedX + width * .5f, adjustedY + height * .5f);
                if (!float.IsFinite(center)) return;
                float limit = (strength * (height + bottom - center) + height * .5f * overscan)
                    / (1f + 2f * strength + overscan);
                int bound = south + Math.Max(0, (int)MathF.Floor(limit) - 2);
                if (bound >= adjustedY) break;
                adjustedY = bound;
            }
        }
        x = adjustedX;
        y = adjustedY;
        frame = (x, y, width, height);
        focusX = Math.Clamp(playerX - x, 0, width);
        extraMagnify = overscan;
    }

    internal void ApplyLens(int x, int y, int width, int height, ref float center, ref float magnify)
    {
        if (width <= 0 || frame != (x, y, width, height)) return;
        center = focusX;
        magnify += extraMagnify;
    }

    private float Sample(float worldX, float worldY)
    {
        float x = Math.Clamp(worldX / 64f, 0, Width), y = Math.Clamp(worldY / 64f, 0, rows);
        int i = Math.Min((int)x, Width - 1), j = Math.Min((int)y, rows - 1);
        int k = j * Stride + i;
        float[] a = grid!;
        float upper = a[k] + (a[k + 1] - a[k]) * (x - i);
        float lower = a[k + Stride] + (a[k + Stride + 1] - a[k + Stride]) * (x - i);
        return upper + (lower - upper) * (y - j);
    }
}
