using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class LaunchSettings
{
    internal static readonly bool IntegrationTest = Flag("STARDUO_INTEGRATION_TEST");
    internal static readonly bool CompanionTest = Flag("STARDUO_COMPANION_UI_TEST");
    internal static readonly bool EditorTest = Flag("STARDUO_EDITOR_UI_TEST");
    internal static readonly bool MobileResumeTest = Flag("STARDUO_MOBILE_RESUME_TEST");
    internal static readonly bool WorldTouchFixture = Flag("STARDUO_WORLD_TOUCH_FIXTURE");
    internal static readonly bool NativeUi = Environment.GetEnvironmentVariable("STARDUO_NATIVE_UI") != "0";
    private static bool Flag(string key) => Environment.GetEnvironmentVariable(key) == "1";

    // The launcher can explicitly select safe mode after process startup.
    internal static bool Recovery { get; private set; } = Flag("STARDUO_RECOVERY_MODE");
    internal static void SelectRecovery(bool value)
    {
        Environment.SetEnvironmentVariable("STARDUO_RECOVERY_MODE", value ? "1" : "0");
        Recovery = value;
    }

    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<(string, bool), FieldInfo?>> fields = new();
    internal static T? Read<T>(object owner, string name, bool includeStatic)
    {
        var type = owner.GetType();
        var cache = fields.GetOrCreateValue(type);
        var field = cache.GetOrAdd((name,includeStatic), static (key,ownerType) =>
            ownerType.GetField(key.Item1, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                | (key.Item2 ? BindingFlags.Static : 0)), type);
        return field?.GetValue(owner) is T value ? value : default;
    }
}
