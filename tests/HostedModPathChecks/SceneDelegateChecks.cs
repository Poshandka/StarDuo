using Mono.Cecil;

internal static class SceneDelegateChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // UIKit registers the scene delegate before the game resolver runs.
        // A type inside a closed generic field also triggers early resolution.
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_IOS_HOST_DLL") is not { Length: > 0 } file) return;
        using var module = ModuleDefinition.ReadModule(file);
        var scene = module.GetType("CoreSceneDelegate") ?? throw new InvalidDataException("Missing CoreSceneDelegate");
        foreach (var field in scene.Fields)
            check(!RequiresRuntime(field.FieldType), $"Early game assembly reference in {field.Name}");
    }

    private static bool RequiresRuntime(TypeReference type) =>
        type.Scope?.Name is "Stardew Valley" or "StardewValley.GameData" or "xTile" or "StardewModdingAPI" ||
        (type is GenericInstanceType generic && generic.GenericArguments.Any(RequiresRuntime)) ||
        (type is TypeSpecification spec && RequiresRuntime(spec.ElementType));
}
