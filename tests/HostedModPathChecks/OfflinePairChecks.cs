internal static class OfflinePairChecks
{
    // Equal values can have independent change histories on the same tile.
    private sealed record Field(bool Attached = false);
    private sealed record Change(Field Field, bool Removed, int Key = 7, int Revision = 0);

    public static void Run(Action<bool, string> check)
    {
        static int Prune(List<Change> log, params Field[] live) =>
            OfflinePairs.Remove(log, live, c => c.Field, c => c.Removed, f => !f.Attached,
                (a, b) => a.Key == b.Key && a.Revision == b.Revision);

        var old = new Field();
        var fresh = new Field();
        var add = new Change(old, false);
        var remove = new Change(old, true);
        var replace = new Change(fresh, false);
        var prior = new Change(new Field(), true);
        var later = new Change(new Field(), false, 8);
        var log = new List<Change> { prior, add, later, remove, replace };
        check(Prune(log, fresh) == 2 && log.Count == 3 && ReferenceEquals(log[0], prior) &&
            ReferenceEquals(log[1], later) && ReferenceEquals(log[2], replace),
            "keep unmatched changes in their original order, including a replacement on the same tile");
        check(Prune(log, fresh) == 0, "repeat scan does not change the queue");
        check(Prune([add, new(fresh, true)]) == 0, "match by field identity");
        check(Prune([add, remove], old) == 0, "never drop a current field");
        var attached = new Field(true);
        check(Prune([new(attached, false), new(attached, true)]) == 0, "retain attached field");
        check(Prune([add, remove with { Revision = 1 }]) == 0 &&
            Prune([add, remove with { Key = 8 }]) == 0, "require same key and revision");
        check(Prune([remove, add]) == 0 && Prune([add, add, remove]) == 0 &&
            Prune([add, remove, add]) == 0, "leave ambiguous histories alone");
        log = [add, remove, replace, replace];
        check(Prune(log) == 0 && log.Count == 4 && ReferenceEquals(log[0], add) &&
            ReferenceEquals(log[1], remove), "no partial write before validation completes");
        log.Clear();
        const int rain = 18000;
        for (int i = 0; i < rain; ++i) log.Add(new(new(), false, i));
        log.Add(replace);
        for (int i = rain - 1; i >= 0; --i) log.Add(log[i] with { Removed = true });
        check(Prune(log, fresh) == 2 * rain && log.Count == 1 && ReferenceEquals(log[0], replace),
            "compact a large weather change while keeping the new object");
    }
}
