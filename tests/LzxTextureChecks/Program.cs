using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Framework.Utilities;

// Repeated locale-specific outdoor sheets must decode afresh, even on reuse.
string winter = Path.Combine(args[0], "Maps/winter_outdoorsTileSheet.zh-CN.xnb");
var expected = Read(winter, new BaselineReader()).Bytes;
int hits = HostedLzxBuffer.Hits;
for (int i = 0; i < 42; i++)
    if (!Read(winter, new Texture2DReader()).Bytes.AsSpan().SequenceEqual(expected))
        throw new Exception("Outdoor sheet pixels changed");
if (HostedLzxBuffer.Hits != hits + 41) throw new Exception("Expected 41 exclusive buffer reuses");
using (var first = HostedLzxBuffer.Open(192 * 1024, out int stamp))
using (var nested = HostedLzxBuffer.Open(192 * 1024, out _))
{
    if (ReferenceEquals(first.GetBuffer(), nested.GetBuffer()) || first.Length != 0)
        throw new Exception("Active readers shared bytes");
    HostedDynamicShader.ReleaseLightingSheets();
    HostedLzxBuffer.Return(first, stamp);
    using var fresh = HostedLzxBuffer.Open(192 * 1024, out int current);
    if (current != -1 || ReferenceEquals(fresh.GetBuffer(), first.GetBuffer()))
        throw new Exception("Reintroduced pre-warning buffer");
}
Console.WriteLine("PASS 42 outdoor decodes, nested readers and pressure trim");

foreach (string path in new[] { "Characters/Abigail.xnb", "LooseSprites/Cursors.zh-CN.xnb" })
{
    string file = Path.Combine(args[0], path);
    HostedDynamicShader.ReleaseLightingSheets();
    var original = Read(file, new BaselineReader());
    var colors = new Color[original.Width * original.Height];
    HostedDynamicShader.ReadLightingSheet(original, colors); // prime the observer for this size
    var current = Read(file, new Texture2DReader());
    if (original.Offset != 0 || current.Offset <= 0 || !original.Bytes.AsSpan().SequenceEqual(current.Bytes))
        throw new Exception($"Upload mismatch in {path}");
    HostedDynamicShader.ReadLightingSheet(current, colors);
    if (current.Reads != 0 || !MemoryMarshal.AsBytes(colors.AsSpan()).SequenceEqual(original.Bytes))
        throw new Exception($"Cached colors differ from original in {path}");
    current.HostedWaiting = true;
    if (current.HostedReadTicket(out _) != 0) throw new Exception("Uninitialized GL ticket");
    current.HostedWaiting = false;
    if (current.HostedReadTicket(out var stamp) != 1 || !current.HostedReadValid(stamp))
        throw new Exception("Missing static texture ticket");
    current.SetData(0, null, original.Bytes, 0, original.Bytes.Length);
    if (current.HostedReadValid(stamp) || current.HostedReadTicket(out var afterWrite) <= 0)
        throw new Exception("Ticket survived an upload or failed to renew");
    current.GraphicsDeviceResetting();
    if (current.HostedReadValid(afterWrite))
        throw new Exception("Ticket survived device reset");
    current.glTexture = -1;
    if (current.HostedReadTicket(out _) != 0)
        throw new Exception("Missing GL handle accepted");
    Console.WriteLine($"PASS {path} bytes={current.Bytes.Length} cache hit and ticket invalidation");
}

// Build one uncompressed LZX block around small texture records for boundary cases.
Check("single level", direct: true);
Check("raw stream", raw: true);
Check("extra byte", suffix: 1);
Check("short tail", suffix: -1);
Check("shared resources", shared: 1);
Check("existing texture", existing: true);
Check("conversion", format: SurfaceFormat.NormalizedByte4);
Check("DXT3", format: SurfaceFormat.Dxt3, width: 4, height: 4);
Check("packed width", width: (1 << 16) | 2);
Check("multiple levels", mips: 2);
Check("size mismatch", width: 3);
Console.WriteLine("PASS upload and fallback checks");

static Texture2D Read(string file, ContentTypeReader<Texture2D> converter)
{
    using var input = File.OpenRead(file);
    using var xnb = new BinaryReader(input);
    if (new string(xnb.ReadChars(3)) != "XNB" || xnb.ReadByte() != 'w' || xnb.ReadByte() != 5 ||
        (xnb.ReadByte() & 128) == 0 || xnb.ReadInt32() != input.Length)
        throw new InvalidDataException(file);
    var data = new LzxDecoderStream(input, xnb.ReadInt32(), checked((int)input.Length - 14));
    using var reader = new ContentReader(data);
    if (reader.Read7BitEncodedInt() != 1 || !reader.ReadString().Contains(".Texture2DReader,") ||
        reader.ReadInt32() != 0 || reader.Read7BitEncodedInt() != 0 || reader.Read7BitEncodedInt() != 1)
        throw new InvalidDataException(file);
    ContentManager.ScratchBufferPool = new ByteBufferPool(1024 * 1024, 1);
    var texture = converter.Read(reader, null);
    if (texture.Uploads != 1 || data.ReadByte() != -1 ||
        ContentManager.ScratchBufferPool.FreeAmount != (converter is BaselineReader ? 1 : 0))
        throw new Exception($"Unexpected upload count, stream position or scratch usage in {file}");
    return texture;
}

static void Check(string name, bool direct = false, int suffix = 0, bool raw = false, bool existing = false,
    int shared = 0, SurfaceFormat format = SurfaceFormat.Color, int width = 2, int height = 2, int mips = 1)
{
    using var record = new MemoryStream();
    using var writer = new BinaryWriter(record);
    writer.Write((int)format);
    writer.Write(width);
    writer.Write(height);
    writer.Write(mips);
    writer.Write(16);
    for (byte i = 0; i < 16 + suffix; i++) writer.Write(i);
    if (mips > 1) { writer.Write(4); writer.Write(42); }
    var payload = record.ToArray();

    Texture2D Upload(ContentTypeReader<Texture2D> converter, bool borrow)
    {
        Stream data = raw ? new MemoryStream(payload) : Block(payload);
        using var reader = new ContentReader(data) { sharedResourceCount = shared };
        if (data is LzxDecoderStream lzx && (lzx.TryTakeTextureTail(-1, out _) ||
            lzx.TryTakeTextureTail(0, out _) || lzx.TryTakeTextureTail(int.MaxValue, out _)))
            throw new Exception("Invalid length accepted");
        ContentManager.ScratchBufferPool = new ByteBufferPool(1024, 1);
        var previous = existing ? new Texture2D(new(), width, height, false, format) : null;
        var result = converter.Read(reader, previous);
        if (result.Uploads != mips || result.Offset != (borrow ? 20 : 0) ||
            ContentManager.ScratchBufferPool.FreeAmount != (borrow ? 0 : 1) ||
            data.ReadByte() != (suffix > 0 ? 16 : -1) || (existing && result != previous))
            throw new Exception(name);
        return result;
    }

    var original = Upload(new BaselineReader(), false);
    var current = Upload(new Texture2DReader(), direct);
    if (original.Format != current.Format || !original.Bytes.AsSpan().SequenceEqual(current.Bytes))
        throw new Exception($"Fallback differs in {name}");
}

static LzxDecoderStream Block(byte[] data)
{
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    // 0xFF frame, big-endian output and input sizes. Type 3, no Intel transform.
    writer.Write(new byte[] { 255, 0, (byte)data.Length, 0, (byte)(16 + data.Length) });
    writer.Write((ushort)0x3000);
    writer.Write((ushort)(data.Length << 4));
    writer.Write(1); writer.Write(1); writer.Write(1);
    writer.Write(data);
    stream.Position = 0;
    return new LzxDecoderStream(stream, data.Length, (int)stream.Length);
}
