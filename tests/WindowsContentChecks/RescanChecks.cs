// Use only with an assistant built from this checkout. The entry point and UI are never started.
using System.Reflection;

static class RescanChecks
{
    internal static void Run(string path)
    {
        var app = Assembly.LoadFrom(Path.GetFullPath(path));
        var row = app.GetType("PcMod", throwOnError: true);
        var check = app.GetType("PcMods", throwOnError: true)
            .GetMethod("Reconcile", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("PcMods.Reconcile");

        Array Snapshot(params (string id, string key, bool blocked)[] values)
        {
            var array = Array.CreateInstance(row, values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                var item = Activator.CreateInstance(row);
                var (id, key, blocked) = values[i];
                row.GetProperty("key").SetValue(item, key);
                row.GetProperty("id").SetValue(item, id);
                row.GetProperty("blocked").SetValue(item, blocked);
                row.GetProperty("needs").SetValue(item, id == "Pack" ? new[] { "base" } : Array.Empty<string>());
                array.SetValue(item, i);
            }
            return array;
        }

        var picked = new HashSet<string> { "one", "two" };
        var missing = new Dictionary<string, string>();
        var full = Snapshot(("Pack", "one", false), ("Core", "base", false), ("Map", "two", false));
        var blocked = Snapshot(("Pack", "one", false), ("Core", "base", false), ("Map", "two", true));
        var changed = Snapshot(("Pack", "one", false), ("Core", "base", false), ("Map", "new", false));
        var previous = full;
        void Step(Array current, string[] expected, string[] unavailable)
        {
            check.Invoke(null, [previous, current, picked, missing]);
            if (!picked.SetEquals(expected) || !missing.Keys.ToHashSet().SetEquals(unavailable))
                throw new InvalidOperationException("Rescan lost a selection or silently accepted a change.");
            previous = current;
        }
        Step(full, ["one", "base", "two"], []);
        Step(blocked, ["one", "base"], ["two"]);
        if (missing["two"] != "Map") throw new InvalidOperationException("Missing ID changed.");
        Step(changed, ["one", "base"], ["two"]);
        Step(Snapshot(), [], ["one", "base", "two"]);
        Step(Snapshot(), [], ["one", "base", "two"]);
        Step(full, ["one", "base", "two"], []);
        picked.Remove("two");
        Step(full, ["one", "base"], []);
        Console.WriteLine("Windows assistant rescan checks passed.");
    }
}
