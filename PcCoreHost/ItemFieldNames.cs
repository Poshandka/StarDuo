using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;

// The table shares the 42 fixed labels used by Item and Object. It contains
// only immutable strings built here. Custom names take the original path.
internal static class ItemFieldNames
{
    private static readonly Dictionary<string, string> Labels = Create();

    private static Dictionary<string, string> Create()
    {
        string[] keys =
        {
            "specialVariable", "category", "netName", "parentSheetIndex", "hasbeenInInventory",
            "itemId", "stack", "quality", "isRecipe", "modData",
            "tileLocation", "owner", "type", "canBeSetDown", "canBeGrabbed",
            "isSpawnedObject", "questItem", "questId", "isOn", "fragility",
            "price", "edibility", "uses", "bigCraftable", "setOutdoors",
            "setIndoors", "readyForHarvest", "showNextIndex", "flipped", "isLamp",
            "heldObject", "lastInputItem", "lastOutputRuleId", "minutesUntilReady", "boundingBox",
            "preserve", "preservedParentSheetIndex", "netDisplayNameFormat", "netLightSource", "orderData",
            "_destroyOvernight", "signText",
        };
        var labels = new Dictionary<string, string>(keys.Length, StringComparer.Ordinal);
        foreach (string key in keys)
            labels.Add(key, "Item: " + key);
        return labels;
    }

    public static string Concat(string? owner, string? separator, string? name) =>
        owner == "Item" && separator == ": " && name != null && Labels.TryGetValue(name, out string? label)
            ? label : string.Concat(owner, separator, name);

    internal static MethodInfo? Target(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type fields, Type field)
    {
        if (Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_ITEM_LABELS") == "1") return null;
        var add = fields.GetMethod("AddField", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
            null, new[] { field, typeof(string) }, null);
        return add?.ReturnType == fields ? add : null;
    }

    // Keep the game's validation, Mod hooks and field registration intact.
    // Match only the single label assignment, including the string overload.
    public static IEnumerable<T> Replace<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(IEnumerable<T> instructions) where T : class
    {
        var code = typeof(T).GetField("opcode");
        var argument = typeof(T).GetField("operand");
        if (code == null || argument == null) return instructions;
        var body = instructions.ToArray();
        var concat = typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(string), typeof(string), typeof(string) });
        T? target = null;
        for (int i = 3; i + 1 < body.Length; ++i)
        {
            if (!Equals(argument.GetValue(body[i]), concat) || !Equals(code.GetValue(body[i]), OpCodes.Call) ||
                argument.GetValue(body[i - 3]) is not MethodInfo { Name: "get_Name", DeclaringType.FullName: "Netcode.NetFields" } ||
                !Equals(code.GetValue(body[i - 2]), OpCodes.Ldstr) || argument.GetValue(body[i - 2]) as string != ": " ||
                !Equals(code.GetValue(body[i - 1]), OpCodes.Ldarg_2) ||
                argument.GetValue(body[i + 1]) is not MethodInfo { Name: "set_Name", DeclaringType.FullName: "Netcode.INetSerializable" })
                continue;
            if (target != null) return body;
            target = body[i];
        }
        if (target != null) argument.SetValue(target, typeof(ItemFieldNames).GetMethod(nameof(Concat))!);
        return body;
    }
}
