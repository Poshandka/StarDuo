using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using StardewValley;
using StardewValley.GameData.Locations;

internal static class WaterFishChecks
{
    internal static void Run(Action<bool, string> check)
    {
        AppContext.SetData("StarDuo.WaterFishCandidates",
            (Func<object, bool, string?, int, object>)WaterFishCandidates.Select);
        foreach (int length in new[] { 0, 1, 2, 64 })
        foreach (var area in new string?[] { null, "lake", "river" })
        foreach (bool inherited in new[] { false, true })
        {
            var entries = Enumerable.Range(0, length).Select(i => new SpawnFishData
            {
                Precedence = i % 3,
                Season = i % 4 == 0 ? Season.Spring : i % 5 == 0 ? Season.Winter : null,
                CanBeInherited = i % 7 != 1,
                FishAreaId = i % 6 == 0 ? "lake" : i % 6 == 1 ? "river" : null
            }).ToList();
            var source = entries.Take(length / 2).Concat(entries.Skip(length / 2));
            var baseline = new Random(83);
            Game1.random = new Random(83);
            var selected = (IEnumerable<SpawnFishData>)WaterFishCompatibility.Select(source, inherited, area, (int)Season.Spring);
            check(baseline.Next() == Game1.random.Next(), "building the query must not consume random keys");
            for (int pass = 0; pass < 2; pass++)
            {
                var expected = new List<SpawnFishData>();
                foreach (var fish in source.OrderBy(s => s.Precedence).ThenBy(_ => baseline.Next()))
                {
                    if (inherited && !fish.CanBeInherited) continue;
                    if (fish.FishAreaId != null && area != fish.FishAreaId) continue;
                    if (fish.Season.HasValue && fish.Season != Season.Spring) continue;
                    expected.Add(fish);
                }
                check(selected.SequenceEqual(expected) && baseline.Next() == Game1.random.Next(),
                    "preserve candidate identity, tie order, exclusions and RNG on every pass");
                if (length > 0) entries[0].Season = Season.Winter;
            }
        }

        if (Environment.GetEnvironmentVariable("STARDUO_TEST_WATERFISH_DLL") is not { Length: > 0 } path) return;
        const string id = "shekurika.WaterFish";
        var file = new FileInfo(path);
        using var module = ModuleDefinition.ReadModule(path);
        check(!WaterFishCompatibility.TryApply(id, "0.4.3", file, module)
            && !WaterFishCompatibility.TryApply("other", "0.4.2", file, module)
            && !WaterFishCompatibility.TryApply(id, "0.4.2", new FileInfo(typeof(WaterFishChecks).Assembly.Location), module),
            "unknown WaterFish builds must fall back");
        var original = module.Mvid;
        module.Mvid = Guid.Empty;
        check(!WaterFishCompatibility.TryApply(id, "0.4.2", file, module), "unknown WaterFish MVID");
        module.Mvid = original;
        check(WaterFishCompatibility.TryApply(id, "0.4.2", file, module), "expected WaterFish candidate loop");
        using var output = new MemoryStream();
        module.Write(output);
        output.Position = 0;
        using var rewritten = ModuleDefinition.ReadModule(output);
        var code = rewritten.GetType("showFishInWater.VanillaMethods").Methods
            .Single(m => m.Name == "GetFishFromLocationData").Body.Instructions;
        var calls = code.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        check(calls.Count(m => m.DeclaringType.FullName == typeof(WaterFishCompatibility).FullName) == 1
            && !calls.Any(m => m.Name is "ThenBy" or "get_CanBeInherited")
            && calls.Any(m => m.Name == "get_PlayerPosition")
            && code.All(i => i.Operand is not Instruction target || code.Contains(target)),
            "replace just the sort and three guards, preserving control flow and position checks");
    }
}

namespace StardewValley
{
    internal enum Season { Spring, Summer, Fall, Winter }
}

namespace StardewValley.GameData.Locations
{
    internal sealed class SpawnFishData
    {
        internal int Precedence;
        internal bool CanBeInherited;
        internal string? FishAreaId;
        internal Season? Season;
    }
}
