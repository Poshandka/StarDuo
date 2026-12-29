using System;

namespace Microsoft.Xna.Framework.Graphics
{
    // Only the verified vertical split reads this snapshot. Never keep a
    // texture alive, and never reuse a snapshot across startup callbacks.
    public sealed class HostedTextureSlices : IDisposable
    {
        [ThreadStatic] private static HostedTextureSlices current;
        internal const int Limit = 256 * 1024; // 1 MiB RGBA scratch, one sheet.
        private Color[] pixels;
        private object token;
        private int width, height;
        public int Copies { get; private set; }
        public int Misses { get; private set; }
        public long CopiedPixels { get; private set; }

        private HostedTextureSlices() { }

        public static HostedTextureSlices Begin()
        {
            if (current != null) return null;
            return current = new HostedTextureSlices();
        }

        // Called immediately after a successful SMAPI whole-sheet upload. The
        // original array may still be owned by a content interceptor.
        public static void Uploaded(Texture2D texture, Color[] data)
        {
            var scope = current;
            if (scope == null) return;
            scope.token = null;
            if (texture == null || texture.GetType() != typeof(Texture2D) || texture.IsDisposed
                || texture.Format != SurfaceFormat.Color || texture.LevelCount != 1
                || data == null || data.Length == 0 || data.Length > Limit
                || data.Length != (long)texture.Width * texture.Height) return;
            if (scope.pixels == null || scope.pixels.Length < data.Length)
                scope.pixels = new Color[Math.Min(Limit, Math.Max(data.Length, 4096))];
            data.AsSpan().CopyTo(scope.pixels);
            scope.width = texture.Width;
            scope.height = texture.Height;
            // All SetData, Reload and device-reset paths retire this generation.
            var generation = texture.HostedSheetToken;
            if (generation == null) texture.HostedSheetToken = generation = new object();
            scope.token = generation;
        }

        public static bool TryCopy(Texture2D texture, Rectangle area, Color[] target)
        {
            var s = current;
            if (s == null) return false;
            object stamp = s.token;
            if (stamp != null && texture != null && !texture.IsDisposed && texture.HostedSheetToken == stamp
                && area.X == 0 && area.Y >= 0 && area.Width == s.width && area.Height > 0
                && area.Y <= s.height - area.Height && target != null
                && target.Length == (long)s.width * area.Height)
            {
                Array.Copy(s.pixels, area.Y * s.width, target, 0, target.Length);
                if (texture.HostedSheetToken == stamp && !texture.IsDisposed)
                {
                    ++s.Copies;
                    s.CopiedPixels += target.Length;
                    return true;
                }
            }
            ++s.Misses;
            return false;
        }

        public void Dispose()
        {
            if (current == this) current = null;
            token = null;
            pixels = null;
        }
    }
}
