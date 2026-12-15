using System.Collections.Generic;
using StardewValley.GameData.Machines;

namespace StardewModdingAPI.Framework.ContentManagers;

internal static class GrainsKegCompatibility
{
    private const string Pack = "slimerrain.grainsoverhullcp";
    private const string JuiceCondition = "!ITEM_CONTEXT_TAG Input barley, !ITEM_CONTEXT_TAG Input millet, !ITEM_CONTEXT_TAG Input rye, !ITEM_CONTEXT_TAG Input sorghum";

    // Grains Overhull 1.1.11 gives these crops *_item tags but checks the bare
    // tags on its keg rules. Keep those checks for other packs' ingredients.
    // Only the three matching crop IDs get an additional route, local to kegs.
    internal static int Apply(string pack, string version, IDictionary<string, MachineData> machines)
    {
        if (pack != Pack || version != "1.1.11" ||
            !machines.TryGetValue("(BC)12", out var keg) || keg?.OutputRules is not { } rules)
            return 0;

        var juice = rules.Find(r => r?.Id == "Default_Juice");
        if (juice?.Triggers is not { } triggers ||
            juice.OutputItem is not [{ ItemId: "FLAVORED_ITEM Juice DROP_IN_ID" }])
            return 0;

        var vegetable = triggers.Find(t => t?.Id == "ItemPlacedInMachine_Vegetable");
        var fruit = triggers.Find(t => t?.Id == "ItemPlacedInMachine_Juice");
        if (vegetable?.Condition != JuiceCondition || fruit?.Condition != JuiceCondition)
            return 0;

        List<string> ids = [];
        foreach (var name in new[] { "Barley", "Millet", "Sorghum" })
        {
            // Barley can be intentionally absent when Cornucopia is installed.
            string id = Pack + "_" + name;
            var rule = rules.Find(r => r?.Id == id);
            if (rule?.Triggers is not [{ Id: "ItemPlacedInMachine", Trigger: MachineOutputTrigger.ItemPlacedInMachine,
                    RequiredItemId: null, RequiredTags: null, RequiredCount: 1 } original] ||
                original.Condition != "ITEM_CONTEXT_TAG Input " + name.ToLowerInvariant() ||
                rule.OutputItem is not [{ ItemId: "(O)303", OutputMethod: null }])
                continue;

            string item = "(O)" + id;
            rule.Triggers.Add(new MachineOutputTriggerRule
            {
                Id = id + "_ExactInput",
                Trigger = original.Trigger,
                RequiredItemId = item,
                RequiredCount = original.RequiredCount
            });
            ids.Add(item);
        }

        // The generic juice rule can occur first. Exclude exactly the inputs
        // for which the corresponding ale rule was present and repaired.
        if (ids.Count > 0)
            vegetable.Condition = fruit.Condition = JuiceCondition + ", !ITEM_ID Input " + string.Join(" ", ids);
        return ids.Count;
    }
}
