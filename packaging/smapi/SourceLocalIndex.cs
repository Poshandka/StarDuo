using System;
using System.Collections.Generic;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Stores SpaceCore's symbol index and expands only methods queried by Mods.</summary>
public sealed class SourceLocalIndex
{
    private readonly Dictionary<string, object> methods = new(StringComparer.Ordinal);

    /// <summary>Check for a duplicate description, even on methods without locals.</summary>
    public bool ContainsKey(string method) => this.methods.ContainsKey(method);

    /// <summary>Discard a description which SpaceCore marked as ambiguous.</summary>
    public bool Remove(string method) => this.methods.Remove(method);

    /// <summary>Record the ordered indices for each variable in a newly scanned method.</summary>
    // Only GatherLocals writes the index. Its lists haven't escaped yet.
    public void Add(string method, Dictionary<string, List<int>> variables)
    {
        int count = 0;
        foreach (var variable in variables)
            count += variable.Value.Count;

        var slots = count == 0 ? Array.Empty<(string, int)>() : new (string, int)[count];
        int next = 0;
        foreach (var variable in variables)
            foreach (int index in variable.Value)
                slots[next++] = (variable.Key, index);
        this.methods.Add(method, slots);
    }

    /// <summary>Reuse the mutable lists returned by GetLocalIndexForMethod on subsequent lookups.</summary>
    public bool TryGetValue(string method, out Dictionary<string, List<int>>? variables)
    {
        lock (this.methods)
        {
            if (!this.methods.TryGetValue(method, out var entry))
            {
                variables = null;
                return false;
            }
            if (entry is Dictionary<string, List<int>> expanded)
            {
                variables = expanded;
                return true;
            }
            variables = new(StringComparer.Ordinal);
            foreach (var (name, index) in ((string, int)[])entry)
            {
                if (!variables.TryGetValue(name, out var indices))
                    variables.Add(name, indices = new List<int>(1));
                indices.Add(index);
            }
            this.methods[method] = variables;
            return true;
        }
    }
}
