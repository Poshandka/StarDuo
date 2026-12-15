using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using StardewModdingAPI.Framework.ContentManagers;
using StardewValley;
using StardewValley.GameData.Machines;
using SObject = StardewValley.Object;

internal static class GrainsKegChecks
{
    private const string Pack = "slimerrain.grainsoverhullcp";
    private const string Version = "1.1.11";

    internal static void Check(Dictionary<string, MachineData> data, string folder)
    {
        Game1.game1 ??= (Game1)RuntimeHelpers.GetUninitializedObject(typeof(Game1));
        var farmer = (Farmer)RuntimeHelpers.GetUninitializedObject(typeof(Farmer));
        var here = (GameLocation)RuntimeHelpers.GetUninitializedObject(typeof(GameLocation));
        var keg = new SObject();
        keg.bigCraftable.Value = true;
        keg.itemId.Value = "12";
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "data", "Objects", "Harvestables.json")));
        var crops = file.RootElement.GetProperty("Changes").EnumerateArray()
            .Single(change => change.TryGetProperty("LogName", out var log) && log.GetString() == "Objects Data").GetProperty("Entries");

        HashSet<string> Tags(string grain)
        {
            var crop = crops.GetProperty("{{ModId}}_" + grain);
            if (crop.GetProperty("Category").GetInt32() != -75) throw new Exception("Unexpected crop category.");
            return crop.GetProperty("ContextTags").EnumerateArray().Select(tag => tag.GetString()!)
                .Append("category_vegetable").ToHashSet();
        }

        void Expect(string id, HashSet<string> tags, string expected, MachineData? machine = null)
        {
            // Detached object using the actual pack tags plus the game's vegetable category.
            var input = new SObject();
            input.itemId.Value = id;
            input.Stack = 1;
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            typeof(Item).GetField("_contextTags", fields)!.SetValue(input, tags);
            typeof(Item).GetField("_contextTagsDirty", fields)!.SetValue(input, false);
            MachineDataUtility.TryGetMachineOutputRule(keg, machine ?? data["(BC)12"], MachineOutputTrigger.ItemPlacedInMachine,
                input, farmer, here, out var rule, out _, out _, out _);
            if (rule?.Id != expected || expected.StartsWith(Pack) && rule.OutputItem.Single().ItemId != "(O)303")
                throw new Exception($"{id}: wanted {expected}, got {rule?.Id}.");
        }

        string[] names = ["Barley", "Millet", "Sorghum", "Rye"];
        foreach (var name in names)
            Expect(Pack + "_" + name, Tags(name), name == "Rye" ? Pack + "_Rye" : "Default_Juice");

        // Refuse a modified juice rule. Never exclude an input for a missing
        // ale rule (Cornucopia) or a custom output.
        var backup = JsonConvert.SerializeObject(data["(BC)12"]);
        Dictionary<string, MachineData> Copy() => new() { ["(BC)12"] = JsonConvert.DeserializeObject<MachineData>(backup)! };
        var skip = Copy();
        skip["(BC)12"].OutputRules.Single(rule => rule.Id == "Default_Juice").Triggers[0].Condition = "TRUE";
        if (GrainsKegCompatibility.Apply(Pack, Version, skip) != 0)
            throw new Exception("Changed juice rule accepted.");
        var partial = Copy();
        var rules = partial["(BC)12"].OutputRules;
        rules.RemoveAll(rule => rule.Id == Pack + "_Barley");
        rules.Single(rule => rule.Id == Pack + "_Millet").OutputItem[0].ItemId = "(O)346";
        if (GrainsKegCompatibility.Apply(Pack, Version, partial) != 1)
            throw new Exception("Expected exactly one unmodified recipe.");
        Expect(Pack + "_Millet", Tags("Millet"), "Default_Juice", partial["(BC)12"]);
        Expect(Pack + "_Barley", Tags("Barley"), "Default_Juice", partial["(BC)12"]);
        Expect(Pack + "_Sorghum", Tags("Sorghum"), Pack + "_Sorghum", partial["(BC)12"]);

        if (GrainsKegCompatibility.Apply(Pack, "1.1.12", data) != 0 ||
            GrainsKegCompatibility.Apply("Unrelated", Version, data) != 0 ||
            GrainsKegCompatibility.Apply(Pack, Version, data) != 3 ||
            GrainsKegCompatibility.Apply(Pack, Version, data) != 0)
            throw new Exception("Unexpected number of repaired keg recipes.");
        foreach (var name in names)
        {
            var tags = Tags(name);
            Expect(Pack + "_" + name, tags, Pack + "_" + name);
            tags.Add(name.ToLowerInvariant());
            Expect(Pack + "_" + name, tags, Pack + "_" + name);
        }

        Expect("Other.Millet", ["category_vegetable", "millet_item"], "Default_Juice");
        Expect("Other.Millet", ["category_vegetable", "millet"], Pack + "_Millet");
        Expect("24", ["category_vegetable"], "Default_Juice");
        Expect("613", ["category_fruits"], "Default_Wine");
        Expect("Other.Fruit", ["keg_juice"], "Default_Juice");
        Console.WriteLine("Grains keg rules: three corrected, rye and control recipes preserved.");
    }
}
