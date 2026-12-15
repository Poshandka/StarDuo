using System.Reflection;
using System.Runtime.CompilerServices;
using xTile.ObjectModel;
using xTile.Tiles;

// Exercise the actual prepared xTile assembly without creating a GPU device.
// Build with -p:PreparedDir pointing to the directory containing xTile.dll.
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
var component = typeof(Component);
var check = component.GetMethod("__StarDuo_PlainProperties", flags)!.CreateDelegate<Func<Component, bool>>();
var slot = component.GetField("m_propertyCollection", flags)!;
var tile = (StaticTile)RuntimeHelpers.GetUninitializedObject(typeof(StaticTile));
var bag = new PropertyCollection();
slot.SetValue(tile, bag);
int count = 0;
void Expect(bool fast, string reason)
{
    if (check(tile) != fast)
        throw new Exception($"Unexpected path for {reason}.");
    count++;
}

Expect(true, "empty");
bag["Action"] = "Mailbox";
Expect(false, "non-transform attribute only");
bag["@Rotation"] = 0;
Expect(false, "one attribute");
bag["@Flip"] = 0;
Expect(true, "explicit identity with unrelated metadata");
foreach (string attr in new[] { "@Rotation", "@Flip" })
{
    foreach (int value in new[] { int.MinValue, -360, -90, -1, 1, 2, 3, 90, 180, 270, 360, int.MaxValue })
    {
        bag[attr] = value;
        Expect(false, attr);
        bag[attr] = 0;
        Expect(true, "reverted in the same frame");
    }
    foreach (PropertyValue? value in new PropertyValue?[] { "0", "invalid", false, 0f, null, new ModValue() })
    {
        bag[attr] = value!;
        Expect(false, "nonstandard property");
    }
    bag[attr] = 0;
}
bag.Remove("@Rotation");
Expect(false, "removed key");
slot.SetValue(tile, new ModProperties { ["@Rotation"] = 0, ["@Flip"] = 0 });
Expect(false, "custom collection");
slot.SetValue(tile, bag);
bag.Clear();
Expect(true, "cleared");
Console.WriteLine($"PASS {count} live tile transform checks.");

sealed class ModValue() : PropertyValue(0);
sealed class ModProperties : PropertyCollection;
