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
    private static readonly bool Disabled = Environment.GetEnvironmentVariable("STARDUO_DISABLE_TITLE_REUSE") == "1";
    private static readonly bool IndoorEnabled = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_INDOOR_SHEETS") != "1";
    private readonly TitleSheetReuse? previous;
    private const int MinPixels = 128 * 1024;
    private const int MaxPixels = 2 * 1024 * 1024;
    private const int MaxEncoded = 2 * 1024 * 1024;
    private byte[]? encoded;
    private Color[]? decoded;
    private int width, height;

    private TitleSheetReuse()
    {
        previous = active;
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

    internal static TitleSheetReuse? Enter(bool eligible)
    {
        // An editor can load another asset. Don't share across editors or build
        // a stack of retained sheets on recursive loads.
        return active != null || (eligible && !Disabled) ? new TitleSheetReuse() : null;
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
        }
        return new Source(w, h, pixels);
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
    }
}
