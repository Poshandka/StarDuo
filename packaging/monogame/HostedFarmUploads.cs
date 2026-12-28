using System;
#if IOS
using MonoGame.OpenGL;
#endif

namespace Microsoft.Xna.Framework.Graphics
{
    // A single synchronous CP editor on the main GL context. All sub-images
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
            return new HostedFarmUploads(target, () => {
                GL.Finish();
                GraphicsExtensions.CheckGLError();
            });
        }
#endif

        // No references to caller arrays, no deferred pixel copies. Leave
        // full uploads, unrelated textures and other threads on their old path.
        internal static bool Defer(object texture, int level, int slice, int width, int height)
        {
            var edit = current;
            if (edit == null || !ReferenceEquals(edit.texture, texture) || level != 0 || slice != 0 ||
                width <= 0 || height <= 0)
                return false;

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
