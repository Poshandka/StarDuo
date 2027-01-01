using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Xna.Framework;
using SkiaSharp;

namespace StardewModdingAPI.Framework.ContentManagers;

// Decode a large, ordinary PNG into the very array that SMAPI will own.
// Never share a mutable output across mods, and never publish partial pixels.
internal static class HostedPng
{
    internal static readonly bool Enabled = OperatingSystem.IsIOS() &&
        Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_PNG") != "1";
    private static readonly bool Measure = Environment.GetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST") == "mods-missing";
    internal static long Decodes, DecodedBytes;

    internal static Color[]? Decode(Stream file, out int width, out int height)
    {
        width = height = 0;
        if (!BitConverter.IsLittleEndian || !file.CanSeek || file.Position != 0)
            return null;

        // Do not construct two codecs for the many small sprites. The header
        // is only an admission filter. Verify the actual decoder dimensions.
        Span<byte> header = stackalloc byte[25];
        try
        {
            if (file.Read(header) != header.Length ||
                BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0AUL ||
                BinaryPrimitives.ReadUInt32BigEndian(header.Slice(12)) != 0x49484452 ||
                header[24] != 8)
                return null;
            int w = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16));
            int h = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20));
            if (w <= 0 || h <= 0 || (long)w * h is < 65536 or > 32 * 1024 * 1024)
                return null;

            file.Position = 0;
            using var stream = new SKManagedStream(file, false);
            using var codec = SKCodec.Create(stream);
            if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png) return null;
            var info = codec.Info;
            if (info.Width != w || info.Height != h ||
                info.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888) ||
                info.AlphaType is not (SKAlphaType.Premul or SKAlphaType.Unpremul or SKAlphaType.Opaque) ||
                !(info.ColorSpace?.IsSrgb ?? true))
                return null;

            var rgba = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
            var data = GC.AllocateUninitializedArray<Color>(w * h);
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                if (codec.GetPixels(rgba, pin.AddrOfPinnedObject()) != SKCodecResult.Success)
                    return null;
            }
            finally { pin.Free(); }

            width = w;
            height = h;
            if (Measure)
            {
                Interlocked.Increment(ref Decodes);
                Interlocked.Add(ref DecodedBytes, (long)data.Length * 4);
            }
            return data;
        }
        finally { file.Position = 0; }
    }
}
