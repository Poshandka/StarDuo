using System.Reflection.Emit;
using Netcode;

internal static class ItemFieldNameChecks
{
    private sealed class Instruction(OpCode code, object? value = null)
    {
        public OpCode opcode = code;
        public object? operand = value;
    }

    public static void Run(Action<bool, string> check)
    {
        const string option = "STARDUO_ORIGINAL_ITEM_LABELS";
        string? previous = Environment.GetEnvironmentVariable(option);
        try
        {
            Environment.SetEnvironmentVariable(option, "1");
            check(ItemFieldNames.Target(typeof(NetFields), typeof(INetSerializable)) == null, "label rollback");
            Environment.SetEnvironmentVariable(option, null);
            check(ItemFieldNames.Target(typeof(NetFields), typeof(INetSerializable))?.Name == "AddField", "known overload");
            check(ItemFieldNames.Target(typeof(NetFields), typeof(string)) == null, "unexpected signature");
        }
        finally { Environment.SetEnvironmentVariable(option, previous); }

        foreach (var key in new[] { "itemId", "stack", "isOn", "_destroyOvernight", "signText" })
        {
            var value = ItemFieldNames.Concat("Item", ": ", new string(key.ToCharArray()));
            check(value == "Item: " + key && ReferenceEquals(value, ItemFieldNames.Concat("Item", ": ", key)),
                "immutable stock label " + key);
        }
        foreach (var (owner, separator, name) in new (string?, string?, string?)[]
                 { ("Item", ": ", "Stack"), ("Item", ": ", "Mod/内容"), ("Item", ": ", null),
                   ("item", ": ", "stack"), ("Item", ":", "stack"), (null, null, null) })
        {
            var label = ItemFieldNames.Concat(owner, separator, name);
            check(label == string.Concat(owner, separator, name), "original label text");
            if (owner != null && name != null)
                check(!ReferenceEquals(label, ItemFieldNames.Concat(owner, separator, name)), "leave other labels uncached");
        }

        var concat = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string), typeof(string)])!;
        Instruction[] Block() =>
        [
            new(OpCodes.Call, typeof(NetFields).GetProperty("Name")!.GetMethod),
            new(OpCodes.Ldstr, ": "), new(OpCodes.Ldarg_2), new(OpCodes.Call, concat),
            new(OpCodes.Callvirt, typeof(INetSerializable).GetProperty("Name")!.SetMethod)
        ];
        var body = Block();
        var result = ItemFieldNames.Replace(body).ToArray();
        check(result.SequenceEqual(body) && Equals(result[3].operand, typeof(ItemFieldNames).GetMethod(nameof(ItemFieldNames.Concat))),
            "preserve labels and branches on the original instruction objects");
        var ambiguous = Block().Concat(Block()).ToArray();
        _ = ItemFieldNames.Replace(ambiguous).ToArray();
        check(Equals(ambiguous[3].operand, concat) && Equals(ambiguous[8].operand, concat), "skip multiple assignments");
        foreach (var i in new[] { 0, 1, 2, 4 })
        {
            var edited = Block();
            edited[i] = new(OpCodes.Nop);
            check(Equals(ItemFieldNames.Replace(edited).ElementAt(3).operand, concat), "skip changed label sequence");
        }
    }
}

namespace Netcode
{
    internal interface INetSerializable { string Name { set; } }
    internal sealed class NetFields
    {
        public string Name => "Item";
        public NetFields AddField(INetSerializable field, string name) => this;
    }
}
