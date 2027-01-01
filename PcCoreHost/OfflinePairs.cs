// An add and its matching removal cancel only for the very same detached
// field. A new item on that tile may already have a different pending add.
internal static class OfflinePairs
{
    internal static int Remove<TChange,TField>(List<TChange> changes, IEnumerable<TField> current,
        Func<TChange,TField> fieldOf, Func<TChange,bool> removal, Func<TField,bool> detached,
        Func<TChange,TChange,bool> matches) where TField : class
    {
        int count = changes.Count;
        if (count < 2) return 0;
        // Only reference identity is needed. A key parameter from this generic
        // method makes Mono AOT emit a shared-value TryInsert used even by the
        // game's unrelated NetDictionary during player initialization.
        Dictionary<object,int>? starts = null;
        bool[]? skip = null;
        for (int i = 0; i < count; i++)
        {
            var change = changes[i];
            var field = fieldOf(change);
            if (field == null || !detached(field)) continue;
            starts ??= new(ReferenceEqualityComparer.Instance);
            if (starts.TryAdd(field, i)) continue;
            int first = starts[field];
            if (first < 0 || removal(changes[first]) || !removal(change) ||
                !matches(changes[first], change)) return 0;
            starts[field] = -1;
            skip ??= new bool[count];
            skip[first] = skip[i] = true;
        }
        if (skip == null) return 0;
        foreach (var live in current)
            if (live != null && starts!.TryGetValue(live, out int first) && first < 0) return 0;
        if (count != changes.Count) return 0;
        // Validate the whole batch before touching it. Retain queue order
        // without removing one entry at a time on large weather changes.
        int keep = 0;
        for (int i = 0; i < count; ++i)
            if (!skip[i]) changes[keep++] = changes[i];
        changes.RemoveRange(keep, count - keep);
        return count - keep;
    }
}
