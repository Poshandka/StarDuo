using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Microsoft.Xna.Framework.Graphics
{
    // Only the game's world target opts in. View, SpriteBatch coordinates and
    // stock input stay logical; unrelated render targets keep their own viewport.
    public partial class Texture2D
    {
        internal bool HostedScaled { get; private set; }

        public void SetHostedWorldSize(int logicalWidth, int logicalHeight)
        {
            if (!(this is RenderTarget2D) || Format != SurfaceFormat.Color || LevelCount != 1 ||
                logicalWidth < ActualWidth || logicalHeight < ActualHeight)
                throw new ArgumentException("Expected a single-level RGBA world render target.");
            width = logicalWidth;
            height = logicalHeight;
            TexelWidth = 1f / width;
            TexelHeight = 1f / height;
            HostedScaled = width != ActualWidth || height != ActualHeight;
        }

        internal Rectangle HostedPixels(Rectangle logical)
        {
            int x = Edge(logical.Left, ActualWidth, width), y = Edge(logical.Top, ActualHeight, height);
            return new Rectangle(x, y, Edge(logical.Right, ActualWidth, width) - x, Edge(logical.Bottom, ActualHeight, height) - y);
        }

        private static int Edge(int value, int physical, int logical) =>
            (int)Math.Round((double)value * physical / logical, MidpointRounding.AwayFromZero);

        private static int Sample(int x, int from, int to) => (int)(((long)x * 2 + 1) * to / (2L * from));

        // GetData/SetData on the virtual surface obey the original logical bounds,
        // offsets and element types. Stage only the affected physical rectangle.
        private void HostedTransfer<T>(Rectangle r, T[] data, int start, int count, bool write) where T : struct
        {
            if (r.Width == 0 || r.Height == 0) return;
            Rectangle p;
            if (write)
            {
                // Include exactly the physical texels whose centre samples this region.
                int left = FirstSample(r.Left, ActualWidth, width), top = FirstSample(r.Top, ActualHeight, height);
                p = new Rectangle(left, top, FirstSample(r.Right, ActualWidth, width) - left, FirstSample(r.Bottom, ActualHeight, height) - top);
            }
            else
            {
                int left = Sample(r.Left, width, ActualWidth), top = Sample(r.Top, height, ActualHeight);
                p = new Rectangle(left, top, Sample(r.Right - 1, width, ActualWidth) - left + 1, Sample(r.Bottom - 1, height, ActualHeight) - top + 1);
            }
            if (p.Width <= 0 || p.Height <= 0) return;
            int bytes = checked(p.Width * p.Height * 4);
            var staging = ArrayPool<byte>.Shared.Rent(bytes);
            try
            {
                var logical = MemoryMarshal.Cast<byte, uint>(MemoryMarshal.AsBytes(data.AsSpan(start, count)));
                var physical = MemoryMarshal.Cast<byte, uint>(staging.AsSpan(0, bytes));
                if (write)
                {
                    for (int y = 0; y < p.Height; y++)
                    {
                        int row = (Sample(p.Y + y, ActualHeight, height) - r.Y) * r.Width;
                        for (int x = 0; x < p.Width; x++)
                            physical[y * p.Width + x] = logical[row + Sample(p.X + x, ActualWidth, width) - r.X];
                    }
                    PlatformSetData(0, 0, p, staging, 0, bytes);
                }
                else
                {
                    PlatformGetData(0, 0, p, staging, 0, bytes);
                    for (int y = 0; y < r.Height; y++)
                    {
                        int row = (Sample(r.Y + y, height, ActualHeight) - p.Y) * p.Width;
                        for (int x = 0; x < r.Width; x++)
                            logical[y * r.Width + x] = physical[row + Sample(r.X + x, width, ActualWidth) - p.X];
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(staging); }
        }

        private static int FirstSample(int logical, int physicalSize, int logicalSize)
        {
            int lo = 0, hi = physicalSize;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (Sample(mid, physicalSize, logicalSize) < logical) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
    }
}
