// MonoGame's LZX reader owns the decompressed bytes until the reader closes.
// Recycle only completed single-level texture uploads. Never share an active
// stream or preserve an asset key across Content Patcher invalidations.
using System;
using System.IO;

namespace MonoGame.Framework.Utilities
{
    internal static class HostedLzxBuffer
    {
        private const int Min = 128 * 1024, Max = 2 * 1024 * 1024;
        private static readonly object gate = new object();
        private static byte[] spare;
        private static int epoch;
        private static long resume;
        private static int hits;
        internal static int Hits => System.Threading.Volatile.Read(ref hits);

        internal static MemoryStream Open(int size, out int stamp)
        {
            stamp = -1;
            if (size >= Min && size <= Max)
            {
                lock (gate)
                {
                    if (Environment.TickCount64 >= resume)
                    {
                        stamp = epoch;
                        if (spare != null && spare.Length >= size)
                        {
                            var stream = new MemoryStream(spare, 0, size, writable: true, publiclyVisible: true);
                            spare = null;
                            stream.SetLength(0);
                            hits++;
                            return stream;
                        }
                    }
                }
            }
            return new MemoryStream(size);
        }

        internal static void Return(MemoryStream stream, int stamp)
        {
            if (stamp == -1 || !stream.TryGetBuffer(out var bytes) ||
                bytes.Array.Length < Min || bytes.Array.Length > Max) return;
            lock (gate)
            {
                if (stamp == epoch && (spare == null || spare.Length < bytes.Array.Length))
                    spare = bytes.Array;
            }
        }

        internal static void Trim()
        {
            lock (gate)
            {
                epoch++;
                spare = null;
                resume = Environment.TickCount64 + 10000;
            }
        }
    }
}
