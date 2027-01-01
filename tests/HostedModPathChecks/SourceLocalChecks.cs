using StardewModdingAPI.Framework.ModLoading;

internal static class SourceLocalChecks
{
    public static void Run(Action<bool, string> check)
    {
        var methods = new SourceLocalIndex();
        methods.Add("Empty", new());
        check(methods.ContainsKey("Empty") && methods.TryGetValue("Empty", out var blank) && blank!.Count == 0,
            "a method without locals still participates in ambiguity checks");
        check(methods.Remove("Empty") && !methods.TryGetValue("Empty", out var absent) && absent == null,
            "an ambiguous method can be removed before or after expansion");

        methods.Add("Draw(int)", new() { ["item"] = [9, 0, 9], ["Item"] = [7] });
        methods.Add("Draw(float)", new() { ["item"] = [4] });
        check(!methods.TryGetValue("draw(int)", out _) && methods.Remove("Draw(float)") &&
            !methods.ContainsKey("Draw(float)"), "match the original full method description");
        methods.TryGetValue("Draw(int)", out var first);
        check(first != null && first["item"].SequenceEqual([9, 0, 9]) && first["Item"].SequenceEqual([7]),
            "keep variable spelling, ordering, and repeated indices");
        first!["item"].Add(5);
        Parallel.For(0, 16, i =>
        {
            if (!methods.TryGetValue("Draw(int)", out var again) ||
                !ReferenceEquals(first["item"], again!["item"]) || again["item"][3] != 5)
                throw new InvalidOperationException("SpaceCore returned a different list for a repeated lookup");
        });
    }
}
