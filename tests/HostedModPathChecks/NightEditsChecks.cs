internal static class NightEditsChecks
{
    public static void Run(Action<bool, string> check)
    {
        const long m = 1L << 20;
        const long start = 30_000 * m;
        const long heap = 2000 * m;
        static NightEdits Begin() => new(start, heap, 7);
        static bool Request(long used, long free, long baseline = heap)
        {
            var s = new NightEdits(start, baseline, 7);
            return s.Ready(start + 384 * m, 7) && s.Allow(used, free);
        }

        var edits = Begin();
        check(!edits.Ready(start + 384 * m - 1, 7) && edits.Ready(start + 384 * m, 7),
            "start sampling only after a large batch");
        check(!edits.Allow(heap + 192 * m - 1, 1250 * m), "transient allocations alone are insufficient");
        check(!edits.Ready(start + 512 * m - 1, 7) && edits.Ready(start + 512 * m, 7),
            "throttle heap samples between image patches");
        check(edits.Allow(heap + 192 * m, 1250 * m) && !edits.Ready(start + 1800 * m, 7) &&
            !edits.Allow(heap + 500 * m, 1200 * m), "one request per batch including at callback exit");
        check(!Request(1919 * m, 1500 * m, 1700 * m) && Request(1920 * m, 1500 * m, 1700 * m),
            "leave a smaller heap alone");
        check(!Request(heap + 300 * m, -1) && !Request(heap + 300 * m, 0) &&
            !Request(heap + 300 * m, 512 * m) && Request(heap + 300 * m, 512 * m + 1),
            "unknown headroom or emergency pressure stays with the system path");
        check(Request(heap + 300 * m, 1920 * m) && !Request(heap + 300 * m, 1920 * m + 1),
            "leave ample headroom alone");
        var collected = Begin();
        check(!collected.Ready(start + 400 * m, 8) && !collected.Ready(start + 1000 * m, 8),
            "do not follow a runtime collection with another");
        var maps = Begin();
        check(maps.Ready(start + 1240 * m, 7) && maps.Allow(heap + 310 * m, 1650 * m),
            "large map-only callback can qualify at return");

        var pressure = new MapMemoryPressure();
        void Start(bool overnight = true) => pressure.Refreshing(heap, 7, start, afterSave: overnight);
        bool Wake(int extra, int gen = 9, int free = 1500, long now = 100) =>
            pressure.ShouldCollect(now, heap, free * m, false, collections: gen,
                refreshAllocated: start + (700 + extra) * m);
        void Split() { Start(); pressure.CompletedEdit(start + 700 * m, 9); }

        check(!pressure.CanCheckEdits(0), "no edit work outside a refresh");
        Split();
        check(pressure.CanCheckEdits(1) && !Wake(511) && !pressure.CanCheckEdits(2),
            "a short tail after an edit collection does not need more work");
        Split();
        check(Wake(512) && !Wake(900), "large tail qualifies once after a known edit collection");
        Start();
        check(!Wake(900), "an ordinary refresh cannot inherit a previous edit");
        Split();
        check(!Wake(800, gen: 10), "another collection covered the tail");
        Start();
        pressure.CompletedEdit(start + 700 * m, 8);
        check(!Wake(800), "a later runtime collection does not count as an edit");
        Start(false);
        pressure.CompletedEdit(start + 700 * m, 9);
        check(!Wake(800), "respect the disabled morning pass");
        Split();
        check(!Wake(900, free: 1793), "keep morning headroom limits");
        Split();
        pressure.CancelRefresh();
        check(!Wake(800) && !pressure.CanCheckEdits(2), "cancel edit checks along with refresh");
        Split();
        check(pressure.ShouldCollect(100, heap, null, true), "emergency collection still wins");
        Split();
        check(!pressure.CanCheckEdits(30099) && pressure.CanCheckEdits(30100) && !Wake(800, now: 30099),
            "the emergency cooldown applies to the optional edit and morning checks");
    }
}
