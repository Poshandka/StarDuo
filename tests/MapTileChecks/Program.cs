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
if (component.GetMethod("__StarDuo_CreateProperties", flags) is not null)
{
    if (!check(tile) || slot.GetValue(tile) is not null)
        throw new Exception("Plain drawing allocated an empty collection");
    var parallel = new IPropertyCollection[16];
    Parallel.For(0, parallel.Length, i => parallel[i] = tile.Properties);
    if (parallel.Any(p => !ReferenceEquals(p, parallel[0])) || parallel[0].Count != 0)
        throw new Exception("First empty collection was not uniquely published");
    var second = (StaticTile)RuntimeHelpers.GetUninitializedObject(typeof(StaticTile));
    parallel[0]["Action"] = "Mailbox";
    if (check(tile) || !check(second) || second.Properties.Count != 0)
        throw new Exception("Independent empty tile properties were shared");
}
if (component.GetMethod("__StarDuo_CopyUnopened") is { } method)
{
    var copy = method.CreateDelegate<Func<Component, Component, bool>>();
    var unopened = component.GetMethod("__StarDuo_Unopened")!.CreateDelegate<Func<Component, bool>>();
    var mark = (component.GetMethod("PrepareZeroTransforms") ?? component.GetMethod("__StarDuo_PrepareTmxIdentity"))!
        .CreateDelegate<Action<Component>>();
    foreach (Type type in new[] { typeof(StaticTile), typeof(AnimatedTile) })
    foreach (bool identity in new[] { false, true })
    {
        Component New() => (Component)RuntimeHelpers.GetUninitializedObject(type);
        var src = New();
        var dst = New();
        if (identity) mark(src);
        var changed = New();
        changed.Properties["Water"] = "T";
        if (copy(src, src) || copy(src, changed) || copy(changed, dst) || !copy(src, dst)
            || !unopened(dst) || !unopened(src) || unopened(changed))
            throw new Exception("Invalid lazy map patch state");
        if (identity && copy(New(), dst)) throw new Exception("Replaced unmaterialized transforms");
        var chained = New();
        if (!copy(dst, chained)) throw new Exception("Second map patch lost the unopened state");
        src.Properties["Water"] = "T";
        if (dst.Properties.Count != (identity ? 2 : 0) || dst.Properties.ContainsKey("Water") ||
            (identity && (!check(dst) || ReferenceEquals(src.Properties["@Flip"], dst.Properties["@Flip"]))))
            throw new Exception("Non-independent patch copy");
        dst.Properties.Clear();
        if (unopened(dst) || copy(dst, New()) || !unopened(chained) || chained.Properties.Count != (identity ? 2 : 0))
            throw new Exception("Clear invalidation failed");
    }
    Console.WriteLine("PASS lazy map copies, transforms, aliasing, live writes, Clear and chained patches.");
}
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
