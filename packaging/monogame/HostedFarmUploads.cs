using System;
#if IOS
using MonoGame.OpenGL;
#endif

namespace Microsoft.Xna.Framework.Graphics
{
    // One synchronous editor or visible icon batch on the main GL context. Pixels
    // are uploaded immediately in order. Only the CPU wait is coalesced.
    public sealed class HostedFarmUploads : IDisposable
    {
        [ThreadStatic] private static HostedFarmUploads current;
        private readonly object texture;
        private readonly Action finish;
        private int bytes, pending;
        public int Uploads { get; private set; }
        public int Waits { get; private set; }

        internal HostedFarmUploads(object texture, Action finish)
        {
            this.texture = texture;
            this.finish = finish;
            current = this;
        }

#if IOS
        public static HostedFarmUploads Begin(Texture2D target)
        {
            if (current != null || !Threading.IsOnUIThread() || target.GetType() != typeof(Texture2D)
                || target.IsDisposed || target.Format != SurfaceFormat.Color || target.LevelCount != 1)
                return null;
            return new HostedFarmUploads(target, Drain);
        }

        public static HostedFarmUploads BeginIcons() =>
            current == null && Threading.IsOnUIThread() ? new HostedFarmUploads(null, Drain) : null;

        private static void Drain()
        {
            GL.Finish();
            GraphicsExtensions.CheckGLError();
        }
#endif

        // An icon scope has no edit target. Only the whole, named, single-level
        // 16-pixel sprites loaded on this thread may share a wait. The original
        // TexImage call has already consumed the caller's data.
        internal static bool DeferIcon(Texture2D image, int level, int width, int height)
        {
            var batch = current;
            if (batch == null || batch.texture != null || level != 0 || width < 1 || width > 16 ||
                height < 1 || height > 16 || image.GetType() != typeof(Texture2D) || image.IsDisposed ||
                image.LevelCount != 1 || image.Format != SurfaceFormat.Color || string.IsNullOrEmpty(image.Name))
                return false;
            return Account(batch, width, height);
        }

        internal static bool Defer(object texture, int level, int slice, int width, int height)
        {
            var edit = current;
            if (edit == null || !ReferenceEquals(edit.texture, texture) || level != 0 || slice != 0 ||
                width <= 0 || height <= 0)
                return false;

            return Account(edit, width, height);
        }

        private static bool Account(HostedFarmUploads edit, int width, int height)
        {
            edit.Uploads++;
            long total = edit.bytes + 4L * width * height;
            if (++edit.pending >= 16 || total >= 4 * 1024 * 1024)
            {
                edit.bytes = edit.pending = 0;
                edit.Waits++;
                return false; // the original GL.Finish drains earlier commands too
            }
            edit.bytes = (int)total;
            return true;
        }

        public void Dispose()
        {
            if (current != this) return;
            current = null;
            if (pending == 0) return;
            Waits++;
            finish();
        }
    }
}
