using System.Reflection;

namespace StarDuo.ModRuntime;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
public sealed class OriginalBodyAttribute : Attribute
{
    public OriginalBodyAttribute(string methodName, string slotName)
    {
        MethodName = methodName;
        SlotName = slotName;
    }

    public string MethodName { get; }
    public string SlotName { get; }
}

// Prepared methods dispatch through a typed managed delegate. This replaces only
// native code detouring; Harmony still builds and executes its real replacement.
public static class ManagedDetours
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public static MethodBase OriginalSource(MethodBase method)
    {
        var mapping = method.GetCustomAttribute<OriginalBodyAttribute>()
            ?? throw new PlatformNotSupportedException($"Method has no prepared managed entry point: {method.DeclaringType?.FullName}.{method.Name}");
        return FindOriginalBody(method, mapping);
    }

    public static MethodBase OriginalSourceForInspection(MethodBase method)
        => !method.IsConstructor && method.GetCustomAttribute<OriginalBodyAttribute>() is { } mapping ? FindOriginalBody(method, mapping) : method;

    private static MethodInfo FindOriginalBody(MethodBase method, OriginalBodyAttribute mapping)
        => method.DeclaringType!.GetMethod(mapping.MethodName, Members)
            ?? throw new MissingMethodException(method.DeclaringType.FullName, mapping.MethodName);

    public static void Install(MethodBase method, MethodBase replacement)
    {
        var mapping = method.GetCustomAttribute<OriginalBodyAttribute>()
            ?? throw new PlatformNotSupportedException($"Method has no prepared managed entry point: {method.DeclaringType?.FullName}.{method.Name}");
        var slot = method.DeclaringType!.GetField(mapping.SlotName, Members)
            ?? throw new MissingFieldException(method.DeclaringType.FullName, mapping.SlotName);
        if (replacement is not MethodInfo target)
            throw new ArgumentException("Replacement must be a managed method.", nameof(replacement));
        Console.WriteLine($"[StarDuo detour] {method.DeclaringType?.FullName}.{method.Name} -> {target.Name}");
        var callback = target.CreateDelegate(slot.FieldType);
        slot.SetValue(null, callback);
    }
}
