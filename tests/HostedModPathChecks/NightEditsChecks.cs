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
    }
}
