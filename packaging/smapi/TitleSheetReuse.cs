using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Xna.Framework;

namespace StardewModdingAPI.Framework.Content;

/// <summary>Reuse one source sheet during a single synchronous Content Patcher edit.</summary>
internal sealed class TitleSheetReuse : IDisposable
{
    [ThreadStatic] private static TitleSheetReuse? active;
    [ThreadStatic] private static MapSources? recent;
    private static readonly bool Disabled = Environment.GetEnvironmentVariable("STARDUO_DISABLE_TITLE_REUSE") == "1";
    private static readonly bool IndoorEnabled = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_INDOOR_SHEETS") != "1";
    private static readonly bool RecentEnabled = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_MAP_SOURCES") != "1";
    private readonly MapSources? sources;
    private readonly TitleSheetReuse? previous;
    private const int MinPixels = 128 * 1024;
    private const int MaxPixels = 2 * 1024 * 1024;
    private const int MaxEncoded = 2 * 1024 * 1024;
    private byte[]? encoded;
    private Color[]? decoded;
    private int width, height;

    private TitleSheetReuse(bool map)
    {
        previous = active;
        if (map && previous == null && RecentEnabled)
            sources = recent ??= new MapSources();
        active = this;
    }

    // Only map sheets, never the player's sprites, UI or furniture. The host
    // also checks the render thread, target type, mip count and format.
    internal static bool IsMapSheet(string name) =>
        name.Length > 5 && (name.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(@"Maps\", StringComparison.OrdinalIgnoreCase));

    // Indoor edits opt in to source reuse only. The host's upload scope
    // remains restricted to the original outdoor and farm refresh paths.
    internal static bool IsIndoorSheet(string name) => !Disabled && IndoorEnabled && IsMapSheet(name);

    internal static TitleSheetReuse? Enter(bool eligible, bool map = false)
    {
        // Nested editors must never see their parent's state.
        return active != null || (eligible && !Disabled) ? new TitleSheetReuse(map) : null;
    }

    internal static TitleSheetReuse? Current => active is { previous: null } ? active : null;

    public void Dispose()
    {
        encoded = null;
        decoded = null;
        active = previous;
    }

    // Read the actual file on every request. Length and modification time do not
    // identify the content, especially for files replaced in the same frame.
    internal Source? Read(Stream file, out byte[]? snapshot)
    {
        snapshot = null;
        if (!file.CanSeek || file.Position != 0 || file.Length is < 24 or > MaxEncoded)
            return null;
        int length = (int)file.Length;
        if (decoded != null && encoded?.Length == length && SameBytes(file, encoded))
            return new Source(width, height, decoded);
        if (sources?.Find(file, length) is { } hit)
        {
            (encoded, decoded, width, height) = hit;
            return new Source(width, height, decoded);
        }

        Span<byte> header = stackalloc byte[24];
        if (Fill(file, header) && BinaryPrimitives.ReadUInt64BigEndian(header) == 0x89504E470D0A1A0AUL
            && BinaryPrimitives.ReadUInt32BigEndian(header.Slice(12)) == 0x49484452)
        {
            long w = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16));
            long h = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20));
            if (w > 0 && h > 0 && w * h is >= MinPixels and <= MaxPixels)
            {
                encoded = null;
                decoded = null;
                var bytes = new byte[length];
                header.CopyTo(bytes);
                if (Fill(file, bytes.AsSpan(header.Length)) && file.Length == length)
                    snapshot = bytes;
            }
        }
        file.Position = 0;
        return null;
    }

    private static bool SameBytes(Stream file, byte[] bytes)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            for (int i = 0; i < bytes.Length; )
            {
                var chunk = buffer.AsSpan(0, Math.Min(buffer.Length, bytes.Length - i));
                if (!Fill(file, chunk) || !chunk.SequenceEqual(bytes.AsSpan(i, chunk.Length)))
                    return false;
                i += chunk.Length;
            }
            return file.Length == bytes.Length;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            file.Position = 0;
        }
    }

    private static bool Fill(Stream file, Span<byte> data)
    {
        while (!data.IsEmpty)
        {
            int n = file.Read(data);
            if (n == 0) return false;
            data = data.Slice(n);
        }
        return true;
    }

    internal Source Store(byte[] bytes, int w, int h, Color[] pixels)
    {
        if (pixels.Length <= MaxPixels && (long)w * h == pixels.Length)
        {
            encoded = bytes;
            decoded = pixels;
            width = w;
            height = h;
            sources?.Remember(bytes, pixels, w, h);
        }
        return new Source(w, h, pixels);
    }

    // A warp can request the same sheet again before the next major cycle.
    // Keep neither the input snapshot nor the decoded pixels alive. A collision
    // costs one miss. A hit still requires a byte-for-byte match on this open file.
    internal sealed class MapSources
    {
        private readonly Entry?[] slots = new Entry[64];

        private sealed class Entry(byte[] bytes, Color[] pixels)
        {
            internal readonly WeakReference<byte[]> Bytes = new(bytes);
            internal readonly WeakReference<Color[]> Pixels = new(pixels);
            internal int Width, Height;
        }

        internal void Remember(byte[] bytes, Color[] pixels, int w, int h)
        {
            ref var slot = ref slots[bytes.Length % slots.Length];
            if (slot == null)
                slot = new Entry(bytes, pixels);
            else
            {
                slot.Bytes.SetTarget(bytes);
                slot.Pixels.SetTarget(pixels);
            }
            slot.Width = w;
            slot.Height = h;
        }

        internal (byte[] Bytes, Color[] Pixels, int Width, int Height)? Find(Stream file, int length)
        {
            var slot = slots[length % slots.Length];
            if (slot != null && slot.Bytes.TryGetTarget(out var bytes) && bytes.Length == length &&
                slot.Pixels.TryGetTarget(out var pixels) && SameBytes(file, bytes))
                return (bytes, pixels, slot.Width, slot.Height);
            return null;
        }
    }

    // A fresh view for every load. A mod requesting writable Data always gets
    // its own array. SMAPI copies only the requested rows for normal patches.
    internal sealed class Source : IRawTextureData
    {
        private readonly object gate = new();
        private volatile Color[] pixels;
        private bool detached;
        public int Width { get; }
        public int Height { get; }

        internal Source(int width, int height, Color[] data)
        {
            Width = width;
            Height = height;
            pixels = data;
        }

        public Color[] Data
        {
            get
            {
                lock (gate)
                {
                    if (!detached)
                    {
                        pixels = (Color[])pixels.Clone();
                        detached = true;
                    }
                    return pixels;
                }
            }
        }

        internal ReadOnlySpan<Color> Pixels => pixels;

        private static readonly bool OriginalRows =
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SHEET_ROWS") == "1";

        // SMAPI already rents an isolated output for each patch. Keep that
        // boundary: the original source must never escape to a texture hook.
        // In an interpreted editor avoid one span construction per scanline.
        internal bool TryCopyRows(int x, int y, int width, int height, Color[] output)
        {
            if (OriginalRows || x < 0 || y < 0 || width <= 0 || height <= 0 ||
                x > Width - width || y > Height - height ||
                (long)width * height > output.Length)
                return false;

            var input = pixels;
            if ((long)Width * Height != input.Length || ReferenceEquals(input, output))
                return false;

            int start = y * Width + x;
            if (width == Width)
                Array.Copy(input, start, output, 0, width * height);
            else
                for (int row = 0; row < height; row++)
                    Array.Copy(input, start + row * Width, output, row * width, width);
            return true;
        }
    }
}
