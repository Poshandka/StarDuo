using Microsoft.Xna.Framework.Graphics;

internal static class ColdLevelChecks
{
    internal static void Run(Action<bool, string> check, bool codec)
    {
        var pressure = new MapMemoryPressure();
        const long heap = 400L << 20;
        check(!pressure.Entering(false) && pressure.Entering(true) && !pressure.Entering(true) &&
            !pressure.Entering(false) && pressure.Entering(true), "one sample per transition");
        check(!pressure.ShouldCollect(0, heap, 0, false) && !pressure.ShouldCollect(0, heap, null, false) &&
            !pressure.ShouldCollect(0, heap, 600L << 20, false) && !pressure.ShouldCollect(0, 80L << 20, 1, true),
            "no normal transition collections");
        check(pressure.ShouldCollect(1, heap, 330L << 20, false) && !pressure.ShouldCollect(30000, heap, null, true) &&
            pressure.ShouldCollect(30001, heap, null, true), "warning and transition share the cooldown");

        const long m = 1L << 20;
        var preload = new MapMemoryPressure();
        check(!preload.PreloadCollection(1, 1280*m, 1024*m) &&
            !preload.PreloadCollection(1, 1669*m, 0) && !preload.PreloadCollection(1, 1669*m, -1) &&
            !preload.PreloadCollection(1, 1669*m, 2560*m+1), "skip small heaps, unknown or plentiful headroom");
        check(preload.PreloadCollection(1, 1280*m+1, 2560*m) && preload.PreloadCollection(1, 1669*m, 2284*m),
            "finish a large solo load before first-day callbacks");
        check(preload.ShouldCollect(2, 1669*m, null, true) && !preload.PreloadCollection(30001, 1669*m, 2284*m)
            && preload.PreloadCollection(30002, 1669*m, 2284*m), "respect a warning without delaying one");
        MapMemoryPressure House(bool load = true)
        {
            var policy = new MapMemoryPressure();
            policy.Refreshing(1480*m, 2, 1000*m, ordinaryLoad: load);
            check(!policy.ShouldCollect(1000, 1750*m, 2070*m, false, collections: 3, refreshAllocated: 1800*m),
                "allow normal post-load refresh");
            return policy;
        }
        bool Exit(MapMemoryPressure policy, int growth = 160, int allocated = 192, int gen = 3,
            long now = 61000, long? left = null) =>
            policy.FirstExitCollection(now, (1750+growth)*m, gen, (1800+allocated)*m, left ?? 2048*m);
        check(!MapMemoryPressure.CanDelayExit(0) && !MapMemoryPressure.CanDelayExit(-1) &&
            !MapMemoryPressure.CanDelayExit(1664*m) && MapMemoryPressure.CanDelayExit(1664*m+1),
            "only defer the first exit with known room for one draw");
        var first = House();
        check(first.ExitPending && Exit(first) && !first.ExitPending && !Exit(first), "first outdoor burst only");
        check(first.ShouldCollect(61001, 1700*m, null, true), "optional exit must not delay a system warning");
        var idle = House();
        check(!Exit(idle, growth: 159) && !Exit(idle) && !Exit(House(), allocated: 191) &&
            !Exit(House(), gen: 4) && !Exit(House(), now: 61001) && !Exit(House(), now: 999),
            "require a recent burst with net growth and no intervening major cycle");
        check(!Exit(House(), left: 0) && !Exit(House(), left: -1) && !Exit(House(), left: 2048*m+1),
            "do not collect on unknown or ample outdoor headroom");
        var smallHouse = new MapMemoryPressure();
        smallHouse.Refreshing(1200*m, 1, 0, ordinaryLoad: true);
        smallHouse.ShouldCollect(100, 1250*m, 1800*m, false, collections: 1, refreshAllocated: 10*m);
        check(!smallHouse.FirstExitCollection(200, 1500*m, 1, 320*m, 1800*m), "avoid small heaps");
        var saving = House();
        saving.Saving(1800*m, 3);
        var aborted = House();
        aborted.CancelRefresh();
        check(!Exit(saving) && !Exit(aborted) && !Exit(House(false)), "no exit after save, cancellation or overnight");
        var warned = House();
        check(warned.ShouldCollect(1200, 1750*m, null, true) && !Exit(warned),
            "pressure relief supersedes optional exit");
        var recent = new MapMemoryPressure();
        recent.ShouldCollect(1, 1750*m, null, true);
        recent.Refreshing(1700*m, 3, 1600*m, ordinaryLoad: true);
        recent.ShouldCollect(1000, 1750*m, 2070*m, false, collections: 3, refreshAllocated: 1800*m);
        check(!Exit(recent, now: 30000), "respect an existing pressure cooldown");
        var title = new MapMemoryPressure();
        check(!title.TitleCollection(1, null, 0, 180*m) && !title.TitleCollection(1, 3, 4, 180*m)
            && !title.TitleCollection(1, 3, 3, 127*m) && title.TitleCollection(1, 3, 3, 128*m),
            "title requires a settled startup, unchanged major count and a substantial managed heap");
        check(title.ShouldCollect(2, heap, null, true) && !title.TitleCollection(3, 4, 4, 180*m),
            "a warning takes priority over optional title cleanup");
        var samples = new MapMemoryPressure();
        check(samples.Sample(0, false) && !samples.Sample(1, false) && samples.Sample(5, true)
            && !samples.Sample(2_004, false) && samples.Sample(2_005, false), "periodic and immediate edge samples");
        check(!samples.Trim(0, null, false) && !samples.Trim(0, 0, false) && !samples.Trim(0, 513*m, false)
            && samples.Trim(0, 512*m, false) && !samples.Trim(9_999, 64*m, false)
            && samples.Trim(10_000, 64*m, false) && samples.Trim(10_001, null, true), "trim cooldown and explicit warning");
        check(!samples.ShouldCollect(0, 100*m, 150*m, false)
            && samples.ShouldCollect(0, 256*m, 150*m, false), "low headroom works without a map change");
        var growth = new MapMemoryPressure();
        check(!growth.ShouldCollect(0, 700*m, 0, false, true, 2)
            && !growth.ShouldCollect(1, 796*m, 0, false, true, 3)
            && !growth.ShouldCollect(2, 891*m, 0, false, true, 3)
            && !growth.ShouldCollect(3, 892*m, 0, false)
            && !growth.ShouldCollect(4, 892*m, 1400*m, false, true, 3)
            && growth.ShouldCollect(5, 892*m, 0, false, true, 3)
            && !growth.ShouldCollect(6, 900*m, 200*m, false, true, 3), "require growth between warps in one GC cycle");
        check(!growth.ShouldCollect(31_000, 635*m, null, false, true, 4)
            && !growth.ShouldCollect(32_000, 767*m, null, false, true, 4)
            && growth.ShouldCollect(32_001, 768*m, 810*m, false, true, 4), "large heap guard and moderate headroom");
        var doors = new MapMemoryPressure();
        bool Door(long now, long size, int gen = 1, long? available = null)
            => doors.ShouldCollect(now, size*m, available, false, true, gen);
        check(!Door(0, 780) && !Door(4000, 844) && !Door(20000, 845) && !Door(21000, 846),
            "a pause resets the consecutive warp count");
        check(!Door(22000, 850, 2) && !Door(23000, 860, 2) && !Door(24000, 913, 2),
            "major GC resets burst growth, below 64 MiB");
        check(!Door(25000, 914, 2, 1300*m) && Door(26000, 914, 2, 768*m),
            "earlier request on rapid travel only with limited headroom");
        check(!Door(27000, 780, 3) && !Door(29000, 836, 3) && !Door(31000, 900, 3) &&
            !doors.ShouldCollect(55999, 900*m, 32*m, true) && Door(56000, 900, 3),
            "repeated doors and warnings respect shared cooldown");
        var travel = new MapMemoryPressure();
        bool Warp(long now, long size, int gen = 4, long left = 1664, bool solo = true) =>
            travel.ShouldCollect(now, size*m, left*m, false, warp: true, collections: gen, soloTravel: solo);
        check(!Warp(100, 1856) && !Warp(200, 2048) && !Warp(300, 2047) && !Warp(400, 2048, left: 1665)
            && !Warp(500, 2048, solo: false) && Warp(600, 2048), "limit optional work to large solo travel bursts");
        check(!Warp(1000, 1856, 5) && !Warp(2000, 1960, 5) && !Warp(3000, 2070, 5)
            && !Warp(17000, 2150, 5) && Warp(18600, 2150, 5), "cool down travel separately");
        check(travel.ShouldCollect(18601, 2048*m, null, true) && !Warp(19000, 1856, 6)
            && !Warp(20000, 1960, 6) && !Warp(30000, 2060, 6) && !Warp(39000, 2170, 6),
            "allow real warning immediately then honor its longer cooldown");
        travel = new MapMemoryPressure();
        check(!Warp(100, 1900) && !Warp(200, 2000) && !Warp(300, 2091) && !Warp(400, 2100, 5)
            && !Warp(500, 2200, 5) && !Warp(16000, 2320, 5), "avoid small growth, intervening GC or slow transitions");
        var night = new MapMemoryPressure();
        bool Saved(long size, int gen = 1, long? left = null)
            => night.ShouldCollect(1, size * m, left, false, collections: gen, saved: true);
        night.Saving(740*m, 1);
        check(!Saved(803) && !Saved(900), "small save and single-use snapshot");
        night.Saving(740*m, 1);
        check(!Saved(920, 2), "major collection during serialization");
        night.Saving(740*m, 1);
        check(!Saved(900, left: 1025*m), "room to refresh without collecting");
        night.Saving(740*m, 1);
        check(Saved(804) && !night.ShouldCollect(30_000, 810*m, 64*m, true), "overnight and warp share cooldown");
        var split = new MapMemoryPressure();
        bool Complete(long size = 1920, long delta = 128, int gen = 2, long? left = 2176,
            bool enabled = true, bool overnight = true, long now = 1, int reserved = 0)
        {
            split.Saving((size-delta)*m, 2);
            split.Refreshing(size*m, gen, 4000*m, afterSave: overnight);
            return split.ShouldCollect(now, size*m, left*m, false, collections: gen, saved: true,
                splitSave: enabled, saveReservation: reserved);
        }
        const int largeSave = 16 << 20;
        check(Complete(1888, 96, reserved: largeSave) && !Complete(1888, 96, reserved: largeSave-1) &&
            !Complete(1887, 96, reserved: largeSave) && !Complete(1888, 95, reserved: largeSave) &&
            !Complete(1888, 96, gen: 3, reserved: largeSave) && !Complete(1888, 96, left: 2177, reserved: largeSave) &&
            !Complete(1888, 96, enabled: false, reserved: largeSave), "large pre-sized saves keep split-save guards");
        check(!Complete(size: 1919) && !Complete(delta: 127) && !Complete(gen: 3)
            && !Complete(left: 2177) && !Complete(enabled: false) && !Complete(overnight: false),
            "only split large solo saves with substantial unreclaimed growth");
        check(Complete() && split.RefreshPending &&
            !split.ShouldCollect(2, 2300*m, 1600*m, false, collections: 2, saved: true, splitSave: true),
            "one opportunity before the refresh, keeping the morning snapshot");
        check(!split.ShouldCollect(3, 2300*m, 1600*m, false, collections: 4, refreshAllocated: 4800*m),
            "an intervening major after the early pass cancels the optional morning pass");
        check(Complete() &&
            split.ShouldCollect(3, 2100*m, 1750*m, false, collections: 3, refreshAllocated: 4512*m) &&
            !split.RefreshPending, "a large morning refresh still qualifies after the early pass alone");
        split.Saving(1700*m, 2);
        split.Refreshing(2000*m, 2, 4000*m, ordinaryLoad: true, afterSave: true);
        check(!split.ShouldCollect(4, 2000*m, 2000*m, false, collections: 2, saved: true, splitSave: true),
            "ordinary loads cannot qualify as overnight work");
        check(Complete(left: 1025) && split.ShouldCollect(2, 1920*m, null, true)
            && !Complete(now: 30001) && Complete(now: 30002),
            "early release never delays a warning and respects its cooldown");
        split = new MapMemoryPressure();
        check(Complete(left: 1024) && !split.RefreshPending,
            "low-memory route still clears the refresh snapshot");
        split = new MapMemoryPressure();
        check(Complete(left: null) && !split.RefreshPending && !Complete(left: 0, now: 20_000)
            && Complete(left: 0, now: 30_001) && !split.RefreshPending,
            "unknown readings keep the existing pressure path and cooldown");
        var preserve = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_TIGHT_NIGHTS") != "1";
        split = new MapMemoryPressure();
        check(Complete(size: 2460, delta: 93, left: 866) && split.RefreshPending == preserve,
            "large save in the tight band keeps the original collection but not an emergency cooldown");
        check(split.ShouldCollect(2, 2590*m, 850*m, false, collections: 3, refreshAllocated: 5300*m) == preserve &&
            !split.RefreshPending, "one morning follow-up after a costly overnight refresh");
        split = new MapMemoryPressure();
        check(Complete(size: 2304, delta: 64, left: 513) && split.RefreshPending == preserve &&
            split.ShouldCollect(2, 2580*m, 400*m, true) == preserve && !split.RefreshPending,
            "an actual low-memory warning preempts an optional split");
        check(!Complete(size: 2550, left: 920, now: 29001), "real pressure cooldown blocks subsequent splits");
        foreach (long remaining in new long[]{0, 511, 512})
        {
            split = new MapMemoryPressure();
            check(Complete(size: 2440, left: remaining) && !split.RefreshPending, "emergency and zero retain normal handling");
        }
        split = new MapMemoryPressure();
        check(Complete(size: 2303, left: 1024) && !split.RefreshPending, "a smaller heap stays on the original path");
        split = new MapMemoryPressure();
        check(Complete(size: 2400, left: 850, enabled: false) && !split.RefreshPending, "honor split-save opt-out");
        split = new MapMemoryPressure();
        check(!Complete(size: 2420, delta: 63, left: 865) && !Complete(size: 2400, gen: 3, left: 830),
            "no extra collection at save exit without unreclaimed growth");
        split.Refreshing(2500*m, 8, 2000*m, afterSave: true);
        check(split.ShouldCollect(3, 2550*m, 855*m, false, collections: 9, refreshAllocated: 3499*m) == preserve,
            "recheck a large day after an intervening major with a modest net increase");
        split.Refreshing(2500*m, 8, 2000*m, afterSave: true);
        check(!split.ShouldCollect(4, 2550*m, 855*m, false, collections: 10, refreshAllocated: 3499*m),
            "another major during the refresh cancels the follow-up");
        split.Refreshing(2500*m, 8, 2000*m, afterSave: true);
        check(!split.ShouldCollect(5, 2550*m, 855*m, false, collections: 9, refreshAllocated: 2511*m),
            "skip a small edit tail in the tight band");
        var refresh = new MapMemoryPressure();
        var morning = new MapMemoryPressure();
        bool Wake(long heapMiB = 1920, long allocated = 512, int generation = 5, long left = 1792,
            bool overnight = true, bool canceled = false, long now = 1000)
        {
            morning.Refreshing(2100*m, 5, 2000*m, afterSave: overnight);
            if (canceled) morning.CancelRefresh();
            return morning.ShouldCollect(now, heapMiB*m, left*m, false, collections: generation,
                refreshAllocated: (2000+allocated)*m);
        }
        check(!Wake(1919) && !Wake(allocated: 511) && !Wake(left: 1793) && !Wake(generation: 7)
            && !Wake(overnight: false) && !Wake(canceled: true) && !Wake(left: 0),
            "morning requires a large post-save refresh and known headroom");
        check(Wake(2400) && !morning.RefreshPending &&
            !morning.ShouldCollect(1001, 2400*m, 1600*m, false, collections: 5, refreshAllocated: 2800*m),
            "only one extra opportunity per morning");
        check(Wake(generation: 6) && morning.ShouldCollect(1002, 1920*m, null, true) &&
            !Wake(now: 31001) && Wake(now: 31002), "morning defers to emergency collection cooldown");
        bool Ready(long size, int gen = 1, long? left = null, long now = 1)
            => refresh.ShouldCollect(now, size * m, left, false, collections: gen, refreshAllocated: 0);
        refresh.Refreshing(671*m, 1, 0);
        check(refresh.RefreshPending && !Ready(767) && !refresh.RefreshPending && !Ready(810),
            "small loads skip and consume the refresh sample");
        refresh.Refreshing(710*m, 1, 0);
        check(!Ready(805), "less than 96 MiB growth during refresh");
        refresh.Refreshing(700*m, 1, 0);
        check(!Ready(896, gen: 2), "runtime already collected during DayStarted");
        refresh.Refreshing(700*m, 1, 0);
        check(!Ready(896, left: 1025*m), "ample available memory after refresh");
        refresh.Refreshing(700*m, 1, 0);
        refresh.Saving(740*m, 1);
        check(!refresh.RefreshPending && !Ready(896), "save cancels a pending load sample");
        refresh.Refreshing(700*m, 1, 0);
        refresh.CancelRefresh();
        check(!Ready(896), "abandoned refresh leaves no decision for the next world");
        refresh.Refreshing(672*m, 1, 0);
        check(Ready(768, left: 1024*m) && !refresh.ShouldCollect(30_000, 800*m, null, true),
            "substantial load uses the same cooldown as pressure warnings");
        night.Refreshing(710*m, 2, 0);
        check(!night.ShouldCollect(5, 900*m, 0, false, collections: 2, refreshAllocated: 0) && !night.RefreshPending,
            "no second request immediately after a save collection");
        var burst = new MapMemoryPressure();
        bool FinishBurst(long size, long allocated, int gen = 2)
        {
            burst.Refreshing(672*m, 1, 1000*m);
            return burst.ShouldCollect(1, size*m, 0, false, collections: gen, refreshAllocated: (1000+allocated)*m);
        }
        check(!FinishBurst(800, 511) && !FinishBurst(799, 512) && !FinishBurst(800, 512, 3),
            "after a runtime cycle both large allocations and sustained growth are necessary");
        check(FinishBurst(800, 512) && !burst.RefreshPending && !FinishBurst(910, 800),
            "one request after a large edit still respects the shared cooldown");
        var early = new MapMemoryPressure();
        early.Saving(750*m, 4);
        early.Refreshing(850*m, 4, 0);
        check(early.ShouldCollect(1, 850*m, null, false, collections: 4, saved: true) && !early.RefreshPending,
            "keep early pressure relief and cancel the deferred sample");
        var snapshot = new OvernightMaps<object, object>();
        object a = new(), b = new(), c = new(), oldMap = new(), shared = new();
        snapshot.Remember(a, oldMap);
        snapshot.Remember(b, shared);
        snapshot.Remember(c, new object());
        snapshot.Remember(new object(), new object());
        snapshot.Remember(a, null);
        var extra = new object();
        var live = new HashSet<object> { a, b, c, extra };
        var old = snapshot.Replaced(live, x => x == extra ? shared : x == c ? null : new object());
        check(old.SetEquals(new[] { oldMap }), "skip shared, removed, unloaded and never-loaded maps");
        check(snapshot.Replaced(live, x => x == a ? oldMap : x == b ? shared : null).Count == 0,
            "keep unchanged map identities");
        var currentMap = oldMap;
        object? ReadMap(object location) => location == a ? currentMap : location == b ? shared : null;
        check(!snapshot.Changed(ReadMap), "unchanged locations skip the arrival walk");
        currentMap = new();
        check(snapshot.Changed(ReadMap) && snapshot.Replaced(live, ReadMap).SetEquals(new[] { oldMap }),
            "detect a delayed replacement on the first day");
        snapshot.Advance(live, ReadMap);
        check(!snapshot.Changed(ReadMap), "the next arrival skips retired maps");
        var secondMap = currentMap;
        currentMap = new();
        check(snapshot.Replaced(live, ReadMap).SetEquals(new[] { secondMap }),
            "a second replacement at the same location retires the intermediate map");
        live.Remove(a);
        check(snapshot.Replaced(live, ReadMap).Count == 0, "a removed location still owns its own map");
        snapshot.Advance(live, ReadMap);
        check(!snapshot.Changed(ReadMap), "a removed location cannot trigger another world walk");
        const int width = 257, height = 527, stride = width * 4;
        check(!HostedColdLevel.Eligible(127, 128) && HostedColdLevel.Eligible(128, 128) &&
            !HostedColdLevel.Eligible(4096, 4097), "reject tiny and oversized sheets");
        var src = new byte[stride * height + 7];
        var pixels = src.AsSpan(3, stride * height);
        for (int i = 0; i < pixels.Length; ++i) pixels[i] = (byte)(i * 73 + i / stride);
        var original = pixels.ToArray();
        var before = HostedColdLevel.Report();
        check(HostedColdLevel.TryPack(pixels.Slice(1), width, height) == null, "exact byte count");
        var level = HostedColdLevel.TryPack(pixels, width, height);
        if (!codec)
        {
            check(level == null && HostedColdLevel.Report() == before, "no native codec falls back");
            return;
        }
        if (level == null) throw new Exception("Failed to pack compressible level");
        Array.Clear(src);
        try
        {
            check(HostedColdLevel.Report() != before, "account for owned bytes");
            int y = level.Rows - 3, h = height - y;
            var rect = new byte[16 + 4 * 201 * h];
            Array.Fill(rect, (byte)23);
            check(level.Read(21, y, 201, h, rect.AsSpan(8, rect.Length - 16)), "read across blocks");
            check(rect[7] == 23 && rect[^8] == 23, "preserve destination guards");
            for (int row = 0; row < h; ++row)
                if (!rect.AsSpan(8 + row * 804, 804).SequenceEqual(original.AsSpan((row + y) * stride + 84, 804)))
                    throw new Exception("RGBA order or ownership changed");
            check(!level.Read(0, 0, width, height, src.AsSpan(0, 1)) &&
                !level.Read(1, 0, width, height, pixels), "invalid range falls back");
            check(level.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                "complete sheet and short final block");
            Edits(level, original, pixels, check);
        }
        finally { level.Release(); }
        if (!OperatingSystem.IsWindows())
        {
            string scratch = Directory.CreateTempSubdirectory("sheet-check-").FullName;
            var sheet = HostedColdLevel.TryPack(original, width, height)!;
            try
            {
                check(!sheet.TryMap(scratch, long.MaxValue) && !sheet.TryMap(Path.Combine(scratch, "missing")),
                    "space and path failure stay in RAM");
                check(sheet.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                    "read after failed mapping");
                check(sheet.TryMap(scratch, 0) && !sheet.TryMap(scratch, 0) &&
                    !Directory.EnumerateFileSystemEntries(scratch).Any(), "unlinked immutable backing");
                Array.Clear(src);
                check(sheet.Read(0, 0, width, height, pixels) && pixels.SequenceEqual(original),
                    "mapping outlives its descriptor");
                Parallel.For(0, 16, i =>
                {
                    var data = new byte[160 * 12 * 4];
                    int y = sheet.Rows - 6;
                    if (!sheet.Read(i, y, 160, 12, data)) throw new Exception("mapped region");
                    for (int row = 0; row < 12; ++row)
                        if (!data.AsSpan(row * 640, 640).SequenceEqual(original.AsSpan((row + y) * stride + i * 4, 640)))
                            throw new Exception("bad mapped pixels");
                });
                Edits(sheet, original, pixels, check);
            }
            finally { sheet.Release(); Directory.Delete(scratch); }
            sheet.Release();
            check(!sheet.TryEdit(0, 0, 1, 1, new byte[4]) && !sheet.Read(0, 0, width, height, pixels) && HostedColdLevel.Report() == before,
                "mapped bytes retired exactly once, stale read falls back");
        }
        Sharing(original, width, height, false, check);
        if (!OperatingSystem.IsWindows()) Sharing(original, width, height, true, check);
        new Random(333).NextBytes(pixels);
        check(HostedColdLevel.TryPack(pixels, width, height) == null &&
            HostedColdLevel.Report() == before, "incompressible fallback and balanced accounting");
    }

    private static void Sharing(byte[] original, int width, int height, bool mapped, Action<bool,string> check)
    {
        static long Bytes(string key) => long.Parse(HostedColdLevel.Report().Split(' ')
            .Single(v => v.StartsWith(key + "=", StringComparison.Ordinal)).Split('=')[1]);
        var before = HostedColdLevel.Report();
        long initial = Bytes("storedBytes");
        var a = HostedColdLevel.TryPack(original, width, height)!;
        if (mapped) check(a.TryMap(), "shared test backing mapped");
        long unique = Bytes("storedBytes");
        var b = HostedColdLevel.TryPack(original, width, height)!;
        var copy = new byte[original.Length];
        try
        {
            check(unique > initial && Bytes("storedBytes") == unique && Bytes("sharedBytes") == unique - initial
                && !a.TryMap(), "identical base stored once, no migration while shared");
            check(a.TryEdit(0, 0, 1, 1, new byte[] { 99, 1, 2, 3 }) &&
                b.Read(0, 0, width, height, copy) && copy.SequenceEqual(original), "first owner's edit is private");
            check(b.TryEdit(0, 0, 1, 1, new byte[] { 11, 2, 3, 4 }) &&
                a.Read(0, 0, 1, 1, copy.AsSpan(0, 4)) && copy[0] == 99, "second owner's edit is private");
            a.Release();
            check(b.Read(0, 0, width, height, copy) && copy[0] == 11 && copy.AsSpan(4).SequenceEqual(original.AsSpan(4)),
                "later owner outlives first texture");
            Parallel.For(0, 24, i =>
            {
                var other = HostedColdLevel.TryPack(original, width, height)!;
                try
                {
                    var output = new byte[original.Length];
                    if (!other.Read(0, 0, width, height, output) || !output.SequenceEqual(original))
                        throw new Exception("concurrent base reuse copied an edit");
                }
                finally { other.Release(); }
            });
            // Change one unsampled color channel in the final block.
            var changed = original.ToArray();
            changed[^6] ^= 1;
            var different = HostedColdLevel.TryPack(changed, width, height)!;
            try
            {
                check(different.Read(0, 0, width, height, copy) && copy.SequenceEqual(changed)
                    && Bytes("storedBytes") > unique + 4, "a fingerprint collision does not alias pixels");
            }
            finally { different.Release(); }
        }
        finally { a.Release(); b.Release(); }
        check(HostedColdLevel.Report() == before, "last owner releases mappings, edits and all byte counters");
    }

    private static void Edits(HostedColdLevel sheet, byte[] original, Span<byte> output, Action<bool,string> check)
    {
        var expected = original.ToArray();
        int width = sheet.Stride / 4;
        void Edit(int x, int y, int w, int h, byte value)
        {
            var source = new byte[4 * w * h + 6];
            Array.Fill(source, value);
            check(sheet.TryEdit(x, y, w, h, source.AsSpan(3, source.Length - 6)), "keep small edit staged");
            for (int i = 0; i < h; ++i)
                Array.Fill(expected, value, (y + i) * sheet.Stride + x * 4, w * 4);
            Array.Clear(source);
        }
        Edit(1, sheet.Rows - 2, 12, 8, 37);
        Edit(4, sheet.Rows, 16, 4, 45);
        Edit(width - 1, sheet.Height - 1, 1, 1, 62);
        check(!sheet.TryEdit(-1, 0, 1, 1, new byte[4]) && !sheet.TryEdit(0, 0, 2, 1, new byte[4]) &&
            !sheet.TryEdit(0, 0, width, sheet.Height, original), "invalid and over-budget edits fall back");
        for (int i = 3; i < 64; ++i) Edit(1, 0, 1, 1, (byte)i);
        check(!sheet.TryEdit(0, 0, 1, 1, new byte[4]), "bound pending rectangles");
        check(sheet.Read(0, 0, width, sheet.Height, output) && output.SequenceEqual(expected),
            "RAM and mapped readback includes overlapping writes and untouched pixels");
        for (int y = 0; y < sheet.Height; y += sheet.Rows)
        {
            var block = sheet.Inflate(y / sheet.Rows);
            check(block.SequenceEqual(expected.AsSpan(y * sheet.Stride, block.Length)), "bind sees identical pixels");
        }
    }
}
