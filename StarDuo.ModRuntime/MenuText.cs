using System;
using System.Collections;
using System.Text.RegularExpressions;

namespace StarDuo.ModRuntime;

// Cache only the immutable tokens consumed by the stock Asian wrapping loop.
// Description providers, gender substitution, font measurement and wrapping
// still run on every call. A changed string or tokenizer never reuses a hit.
public static class MenuText
{
    private const int Capacity = 12, MaximumLength = 512;
    [ThreadStatic] private static Entry[]? entries;
    [ThreadStatic] private static int next;

    private readonly record struct Entry(Regex Pattern, string Input, string[] Tokens);

    public static void SetActive(bool active)
    {
        if (active) entries ??= new Entry[Capacity];
        else if (entries != null)
        {
            entries = null;
            next = 0;
        }
    }

    public static IEnumerator Enumerate(Regex pattern, string input)
    {
        var cache = entries;
        if (cache == null || input.Length > MaximumLength || pattern.GetType() != typeof(Regex) ||
            pattern.MatchTimeout != Regex.InfiniteMatchTimeout)
            return pattern.Matches(input).GetEnumerator();

        for (int i = 0; i < cache.Length; ++i)
        {
            ref readonly var entry = ref cache[i];
            if (ReferenceEquals(pattern, entry.Pattern) && input == entry.Input)
                return entry.Tokens.GetEnumerator();
        }

        var matches = pattern.Matches(input);
        var tokens = new string[matches.Count];
        for (int i = 0; i < tokens.Length; ++i) tokens[i] = matches[i].ToString();
        cache[next] = new Entry(pattern, input, tokens);
        next = (next + 1) % Capacity;
        return tokens.GetEnumerator();
    }
}
