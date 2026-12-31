using Host = Microsoft.Xna.Framework.Graphics.HostedDynamicShader;

internal static class TileRowChecks
{
    public static void Run(Action<bool,string> check)
    {
        object resolver = new(), first = new(), second = new();
        // Distinct references which compare equal must not share semantics.
        object sheetA = new string('z', 2), sheetB = new string('z', 2);
        int Read(object owner, int id, object semantics, int expected)
        {
            int value = Host.ReadTileRows(owner, 13, 24, semantics, 2, id, out float a, out float b, out int roof);
            if (expected < 0) check(a == -1 && b == -1 && roof == -1, "clean miss");
            else check(a == expected + .25f && b == -expected && roof == expected, "exact base rows");
            return value;
        }
        void Store(object owner, int id, object semantics, int tag)
        {
            float a = tag + .25f, b = -tag;
            Host.RememberTileRows(owner, 13, 24, semantics, 2, id, ref a, ref b, ref tag, tag % 2 != 0);
        }
        check(Read(resolver, 0, first, -1) == -1, "empty resolver");
        for (int i = 0; i < 4; ++i) Store(resolver, i * 8192, first, i);
        for (int i = 0; i < 4; ++i)
            check(Read(resolver, i * 8192, first, i) == i % 2, "colliding terrain, building and roof");
        Store(resolver, 8192, first, 6);
        Store(resolver, 32768, first, 9);
        check(Read(resolver, 0, first, -1) == -1 && Read(resolver, 8192, first, 6) == 0, "update in place then evict oldest");
        check(Read(resolver, 32768, first, 9) == 1 && Read(resolver, 32768, second, -1) == -1, "identity required");
        Store(resolver, 4, sheetA, 10);
        Store(resolver, 4, sheetB, 11);
        check(Read(resolver, 4, sheetA, 10) == 0 && Read(resolver, 4, sheetB, 11) == 1, "same value distinct sheet descriptors");
        Store(resolver, 9, null!, 16);
        check(Read(resolver, 9, null!, 16) == 0, "unannotated sheet");
        bool isolated = false;
        var worker = new Thread(() => {
            isolated = Host.ReadTileRows(resolver, 9, 0, first, 8, 1, out _, out _, out _) == -1 &&
                Host.ReadTileRows(resolver, 13, 24, null!, 2, 9, out _, out _, out _) == -1;
            Store(resolver, 9, null!, 17);
        });
        worker.Start();
        worker.Join();
        check(isolated && Read(resolver, 9, null!, 16) == 0, "per-thread ownership");
        Host.ReleaseMapRows();
        Store(resolver, 4, sheetA, 44);
        check(Read(resolver, 4, sheetA, -1) == -1 && Read(resolver, 9, null!, -1) == -1,
            "explicit retirement clears the previous rules and rejects late writes");
        Store(resolver, 4, sheetA, 10);
        check(Read(second, 4, sheetA, -1) == -1, "map transition clears all entries");
        Store(resolver, 4, sheetA, 33);
        check(Read(second, 4, sheetA, -1) == -1 && Read(resolver, 4, sheetA, -1) == -1, "a stale writer cannot repopulate either map");
    }
}
