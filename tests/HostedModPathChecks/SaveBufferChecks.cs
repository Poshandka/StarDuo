using System.Xml;

internal static class SaveBufferChecks
{
    private sealed class ModStream : MemoryStream
    {
        internal ModStream() : base(1024) { }
    }

    internal static void Run(Action<bool, string> check, string directory)
    {
        const int m = 1 << 20;
        string path = Path.Combine(directory, "农场_1");
        void Previous(int length)
        {
            using var file = File.Create(path);
            file.SetLength(length);
        }
        check(SaveBuffer.Target(typeof(SaveBufferChecks)) == null, "ignore unknown save iterator");
        SaveBuffer.Begin(true);
        SaveBuffer.AfterMoveNext(new object(), false);
        check(SaveBuffer.End() == 0 && SaveBuffer.End() == 0, "unfinished save has no reservation");
        using var stream = new MemoryStream(1024);
        check(SaveBuffer.Reserve(stream, path) == 0 && !File.Exists(path), "first save creates no placeholder");
        Previous(m-1);
        check(SaveBuffer.Reserve(stream, path) == 0, "skip small saves");
        Previous(32*m+1);
        check(SaveBuffer.Reserve(stream, path) == 0 && stream.Capacity == 1024, "skip oversized saves");
        Previous(32*m);
        using (var large = new MemoryStream(1024))
            check(SaveBuffer.Reserve(large, path) == 32*m, "cap initial allocation");
        Previous(m+1);
        using var modded = new ModStream();
        using var busy = new MemoryStream(1024);
        busy.Position = 1;
        check(SaveBuffer.Reserve(modded, path) == 0 && SaveBuffer.Reserve(busy, path) == 0 &&
            SaveBuffer.Reserve(stream, Path.GetFileName(path)) == 0, "respect replacement streams and paths");
        busy.WriteByte(5);
        busy.Position = 0;
        check(SaveBuffer.Reserve(busy, path) == 0 && busy.ReadByte() == 0 && busy.ReadByte() == 5,
            "preserve existing bytes");
        busy.Close();
        check(SaveBuffer.Reserve(busy, path) == 0, "skip closed stream");
        int capacity = SaveBuffer.Reserve(stream, path);
        check(capacity == 19*65536 && stream.Length == 0 && stream.Position == 0 &&
            SaveBuffer.Reserve(stream, path) == 0, "round up once without extending the data");
        static byte[] Serialize(MemoryStream output)
        {
            using (var writer = XmlWriter.Create(output))
            {
                writer.WriteStartElement("SaveGame");
                writer.WriteElementString("name", "农场 & 水");
                writer.WriteElementString("data", new string('a', 2*m));
                writer.WriteEndElement();
            }
            return output.ToArray();
        }
        using var original = new MemoryStream(1024);
        check(Serialize(stream).AsSpan().SequenceEqual(Serialize(original)) && stream.Length > capacity &&
            new FileInfo(path).Length == m+1, "larger XML still grows and writes identical bytes");
    }
}
