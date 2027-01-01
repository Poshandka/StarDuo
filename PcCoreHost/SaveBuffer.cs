using System.Reflection;

// The PC game yields progress 2 after opening its temporary file, while
// the XML stream is still empty. Never replace the writer or the stream.
internal static class SaveBuffer
{
    private const int MiB = 1 << 20;
    private const int Armed = -1;
    private static int reservation;
    private static FieldInfo? streamField, pathField;

    internal static MethodInfo? Target(Type saveGame)
    {
        if (saveGame.FullName != "StardewValley.SaveGame" ||
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SAVE_BUFFER") == "1") return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var type = saveGame.GetNestedType("<getSaveEnumerator>d__94", BindingFlags.NonPublic);
        if (type == null || !typeof(IEnumerator<int>).IsAssignableFrom(type)) return null;
        var move = type.GetMethod("MoveNext", flags, null, Type.EmptyTypes, null);
        var stream = type.GetField("<mstream1>5__8", flags);
        var path = type.GetField("<finalDataPath>5__4", flags);
        if (move?.ReturnType != typeof(bool) || stream?.FieldType != typeof(MemoryStream) ||
            path?.FieldType != typeof(string)) return null;
        streamField = stream;
        pathField = path;
        return move;
    }

    // Only exchange a number between the main thread and the save worker.
    internal static void Begin(bool enabled) => Volatile.Write(ref reservation, enabled ? Armed : 0);
    internal static int End() => Math.Max(0, Interlocked.Exchange(ref reservation, 0));

    public static void AfterMoveNext(object __instance, bool __result)
    {
        if (!__result || Volatile.Read(ref reservation) != Armed) return;
        try
        {
            if (__instance is IEnumerator<int> { Current: 2 } &&
                streamField?.GetValue(__instance) is MemoryStream stream &&
                pathField?.GetValue(__instance) is string path)
                Interlocked.CompareExchange(ref reservation, Reserve(stream, path), Armed);
        }
        catch (Exception) { } // Optional hint. Leave serialization and its errors to the game.
    }

    internal static int Reserve(MemoryStream stream, string path)
    {
        if (stream.GetType() != typeof(MemoryStream) || !stream.CanWrite ||
            stream.Capacity != 1024 || stream.Length != 0 || stream.Position != 0 ||
            !Path.IsPathFullyQualified(path)) return 0;
        var previous = new FileInfo(path);
        if (!previous.Exists) return 0;
        long bytes = previous.Length;
        if (bytes is < MiB or > 32 * MiB) return 0;
        // Leave room for daily changes. This limit applies to the hint only.
        const int block = 64 * 1024;
        int capacity = Math.Min(32 * MiB, ((int)bytes + (int)bytes / 8 + block - 1) / block * block);
        stream.Capacity = capacity;
        return capacity;
    }
}
