using System.Reflection;
using Mono.Cecil;
using StardewValley.GameData.Objects;

namespace StardewModdingAPI.Framework.ModLoading;

// Keep the production rewriter intact. Only the platform gate, the unrelated
// adapters and the game content lookups are substituted in this test build.
internal static class OperatingSystem { internal static bool IsIOS() => true; }
internal static class InfoSuiteHud { internal static bool Prepare(ModuleDefinition module, string? version) => false; }
internal static class VirtualKeyboardCompatibility { internal static bool Prepare(string id, ModuleDefinition module) => false; }
internal static class HostedMovePreview { internal static bool Prepare(string id, ModuleDefinition module) => false; }
internal static class HostedPackCompatibility { internal static bool Prepare(string id, string? version, ModuleDefinition module) => false; }
internal static class SpriteDrawCompatibility { internal static bool TryApply(string id, ModuleDefinition module, string? version = null) => false; }
// Furniture uses the real game content manager. Its own suite tests those
// hooks. Fail loudly if the dinosaur rewrite unexpectedly reaches either.
internal static class HostedFurnitureAppearance
{
    internal static bool PrepareBucket(ModuleDefinition module) => throw new NotSupportedException();
    internal static bool PrepareFramework(ModuleDefinition module) => throw new NotSupportedException();
}
internal static class PreparedEntry
{
    internal static void Add(MethodDefinition method, MethodReference attr, MethodReference generated) => throw new NotSupportedException();
}

internal static class Game1
{
    internal static readonly Assets content = new();
    internal static readonly Dictionary<string, ObjectData> objectData = new();
    internal static StardewValley.Options options => throw new NotSupportedException();
    internal static StardewValley.Menus.IClickableMenu activeClickableMenu => throw new NotSupportedException();
    internal static (int Width, int Height) uiViewport => throw new NotSupportedException();
}

internal sealed class Assets
{
    internal readonly HashSet<string> Textures = new();
    internal readonly Dictionary<string, string> Monsters = new();
    internal bool Fail;
    internal bool DoesAssetExist<T>(string path) => typeof(T) == typeof(Microsoft.Xna.Framework.Graphics.Texture2D) && Textures.Contains(path);
}

internal static class DataLoader
{
    internal static Dictionary<string, string> Monsters(Assets assets) =>
        assets.Fail ? throw new InvalidDataException() : assets.Monsters;
}

internal static class ItemRegistry
{
    internal static string? Registered;
    internal static bool Exists(string id) => id == Registered;
}

public class Diagnostic : DispatchProxy
{
    public string? Last;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != "LogOnce" || !Equals(args![1], LogLevel.Warn))
            throw new Exception("Unexpected diagnostic: " + method?.Name);
        Last = (string)args[0]!;
        return null;
    }
}

public sealed class FixedRandom : Random
{
    public static double Roll;
    public override double NextDouble() => Roll;
}
