// Weak pairs track replacements within a day. A missing owner or a lazily
// unloaded map is not proof of replacement. Never use names as identity.
internal sealed class OvernightMaps<TLocation, TMap>
    where TLocation : class where TMap : class
{
    private readonly List<(WeakReference<TLocation> Owner, WeakReference<TMap> Map)> before = new();

    internal void Remember(TLocation owner, TMap? map)
    {
        if (map != null) before.Add((new(owner), new(map)));
    }

    // Check only at a completed transition. No allocations or world walk on
    // the common path where none of the remembered maps has changed.
    internal bool Changed(Func<TLocation, TMap?> read)
    {
        foreach (var pair in before)
            if (pair.Owner.TryGetTarget(out var owner) && pair.Map.TryGetTarget(out var old) &&
                read(owner) is { } next && !ReferenceEquals(old, next))
                return true;
        return false;
    }

    internal void Advance(HashSet<TLocation> locations, Func<TLocation, TMap?> read)
    {
        // A Mod can hold a removed location alive indefinitely. It must not
        // trigger another world walk on each arrival or release its map.
        for (int i = before.Count - 1; i >= 0; --i)
        {
            var pair = before[i];
            if (!pair.Owner.TryGetTarget(out var owner) || !locations.Contains(owner))
                before.RemoveAt(i);
            else if (read(owner) is { } next)
                pair.Map.SetTarget(next);
        }
    }

    internal HashSet<TMap> Replaced(HashSet<TLocation> locations, Func<TLocation, TMap?> read)
    {
        var result = new HashSet<TMap>(ReferenceEqualityComparer.Instance);
        foreach (var pair in before)
        {
            if (pair.Owner.TryGetTarget(out var owner) && locations.Contains(owner) &&
                pair.Map.TryGetTarget(out var old) && read(owner) is { } next && !ReferenceEquals(old, next))
                result.Add(old);
        }
        // Include shared maps, newly-added interiors and temporary locations.
        foreach (var location in locations)
            if (read(location) is { } map) result.Remove(map);
        return result;
    }
}
