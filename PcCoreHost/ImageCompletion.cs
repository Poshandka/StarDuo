using System;
using System.Diagnostics;

// Per Draw, on the render thread. A fence copy and a native publish are distinct,
// indivisible operations. Allow one oversized operation so a full page cannot starve.
internal struct ImageCompletionBudget
{
    private readonly long start;
    internal const int ByteLimit = 2 * 1024 * 1024;
    internal const double TimeLimitMs = 1.5;
    internal int Copied, Published, Slices, Discarded;
    internal ImageCompletionBudget(long timestamp) => start = timestamp;
    internal readonly bool CanSpend(int bytes, long now) =>
        Copied + Published == 0 || (bytes <= ByteLimit - Copied - Published &&
        Stopwatch.GetElapsedTime(start,now).TotalMilliseconds < TimeLimitMs);
}

// The reader owns its pixel array until *every* slice is retired. The epoch also
// changes across suspend/resume, display geometry and consumer changes.
internal struct ImageLease
{
    internal int Epoch, Index, Count;
    internal bool Copied;
    internal readonly bool Busy => Index < Count;
    internal void Begin(int epoch,int count)
    {
        if (Busy || count <= 0) throw new InvalidOperationException("Invalid image lease");
        this = new ImageLease { Epoch = epoch, Count = count };
    }
    internal readonly bool Valid(int epoch) => Busy && epoch == Epoch;
    internal void Advance()
    {
        if (!Busy || !Copied) throw new InvalidOperationException("Image not ready");
        Index++;
    }
    internal static void Slice<T>(T[] source,int stride,int x,int y,int width,int height,T[] destination)
    {
        for (int row = 0; row < height; row++)
            Array.Copy(source, (y + row) * stride + x, destination, row * width, width);
    }
}
