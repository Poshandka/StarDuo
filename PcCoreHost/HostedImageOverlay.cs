using System.Buffers;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

// Called by SMAPI *after* normal validation and source extraction. Keep the
// pixel loop in the host instead of crossing the interpreter boundary per
// Color component. Do not retain textures or share results across Mod edits.
internal static class HostedImageOverlay
{
    internal static bool Measure;
    private static long calls, visible, direct, beforePixels, readPixels, ticks;

    internal static object Snapshot() => new
    {
        calls, visible, direct, beforePixels, readPixels,
        milliseconds = Math.Round(ticks * 1000d / Stopwatch.Frequency, 2)
    };

    internal static bool Apply(Texture2D target, Color[] source, int first, Rectangle area, byte threshold)
    {
        // Leave render targets, custom textures and non-RGBA formats to SMAPI.
        // The original GetData enforces UI-thread access even for opaque edits.
        // Never convert an off-thread error into a blocking SetData dispatch.
        if (!Foundation.NSThread.IsMain || target.GetType() != typeof(Texture2D) || target.Format != SurfaceFormat.Color ||
            area.Width <= 0 || area.Height <= 0 || first < 0 ||
            (long)area.Width * area.Height > source.Length - first)
            return false;

        long start = Measure ? Stopwatch.GetTimestamp() : 0;
        int left = area.Width, right = -1, top = area.Height, bottom = -1, opaque = 0;
        int index = first;
        for (int y = 0; y < area.Height; y++)
        {
            for (int x = 0; x < area.Width; x++)
            {
                byte alpha = source[index++].A;
                if (alpha < threshold) continue;
                if (alpha == 255) opaque++;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                bottom = y;
            }
        }
        if (bottom >= 0)
        {
            var rect = new Rectangle(area.X + left, area.Y + top, right - left + 1, bottom - top + 1);
            int offset = first + top * area.Width + left;
            int count = rect.Width * rect.Height;
            bool read = false;
            // Every pixel in the rectangle must be opaque, including interior
            // gaps between sprites. Otherwise the original pixels are required.
            if (opaque == count && rect.Width == area.Width)
                target.SetData(0, rect, source, offset, count);
            else
            {
                var buffer = ArrayPool<Color>.Shared.Rent(count);
                try
                {
                    read = opaque != count;
#if IOS
                    if (read && HostedDynamicShader.TryReadMapPatch(target, rect, buffer))
                        read = false;
#endif
                    if (read) target.GetData(0, rect, buffer, 0, count);
                    for (int y = 0; y < rect.Height; y++)
                    {
                        int row = offset + y * area.Width;
                        int dest = y * rect.Width;
                        if (opaque == count)
                        {
                            Array.Copy(source, row, buffer, dest, rect.Width);
                            continue;
                        }
                        for (int x = 0; x < rect.Width; x++)
                        {
                            Color above = source[row + x];
                            if (above.A < threshold) continue;
                            Color below = buffer[dest + x];
                            if (below.A < threshold || above.A == 255)
                                buffer[dest + x] = above;
                            else
                            {
                                // SMAPI 4.5.2 premultiplied Overlay, including
                                // truncation and max alpha (not source-over).
                                float a = 1 - above.A / 255f;
                                buffer[dest + x] = new Color(
                                    (int)(above.R + below.R * a), (int)(above.G + below.G * a),
                                    (int)(above.B + below.B * a), Math.Max(above.A, below.A));
                            }
                        }
                    }
                    target.SetData(0, rect, buffer, 0, count);
                }
                finally { ArrayPool<Color>.Shared.Return(buffer); }
            }
            if (Measure)
            {
                visible++;
                beforePixels += area.Width * rect.Height; // original SMAPI only trims rows
                if (opaque == count) direct++;
                else if (read) readPixels += count;
            }
        }
        if (Measure) { calls++; ticks += Stopwatch.GetTimestamp() - start; }
        return true;
    }
}
