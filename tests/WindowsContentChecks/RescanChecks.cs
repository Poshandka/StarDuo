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

        var repair = app.GetType("PcMods", throwOnError: true)
            .GetMethod("RestoreDependencies", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("PcMods.RestoreDependencies");
        var pending = Snapshot(("Pack", "one", true), ("Map", "two", false));
        row.GetProperty("retry").SetValue(pending.GetValue(0), true);
        picked.Clear();
        repair.Invoke(null, [pending, full, picked]);
        if (!picked.SetEquals(["one", "base"])) throw new Exception("Missing repaired pack or unexpected extra.");
        var excluded = Snapshot(("Pack", "one", true), ("Core", "base", false));
        row.GetProperty("retry").SetValue(excluded.GetValue(0), true);
        picked.Clear();
        repair.Invoke(null, [excluded, full, picked]);
        if (picked.Count != 0) throw new Exception("Manual exclusion ignored.");
        repair.Invoke(null, [pending, Snapshot(("Pack", "different", false)), picked]);
        if (picked.Count != 0) throw new Exception("Changed manifest silently selected.");
        Console.WriteLine("Windows assistant rescan checks passed.");
    }
}
