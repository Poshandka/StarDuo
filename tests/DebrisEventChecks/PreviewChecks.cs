#if CHECK_DEBRIS_PATHS
using System.Reflection;
using System.Runtime.CompilerServices;
using StarDuo.ModRuntime;
using StardewValley;

internal static class PreviewChecks
{
    internal static void Run()
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
        var roll = typeof(Utility).GetMethod("__StarDuo_RollPreview", any)!;
        var init = typeof(StardewValley.Object).GetMethod("__StarDuo_RefreshPreview", any)!;
        if (roll is not { IsPrivate:true, IsStatic:true } || init is not { IsPrivate:true, IsStatic:false })
            throw new InvalidOperationException("Unexpected display entry points.");
        if (roll.GetParameters().Length != 1 || init.GetParameters().Length != 5 ||
            roll.GetParameters().Concat(init.GetParameters()).Any(p =>
                p.IsOptional || p.HasDefaultValue || (p.Attributes & ParameterAttributes.HasDefault) != 0))
            throw new InvalidOperationException("The iOS preview delegates require explicit arguments with no default metadata.");
        RuntimeHelpers.PrepareMethod(roll.MethodHandle);
        RuntimeHelpers.PrepareMethod(init.MethodHandle);
        if (GeodePreviewBridge.TryRead(new object(), out _))
            throw new InvalidOperationException("Bridge must be inactive on an unregistered host.");
        GeodePreviewDraw.Install();
        var value = new StardewValley.Object();
        value.itemId.Value = "MysteryBox";
        if (GeodePreviewBridge.TryRead(value, out _))
            throw new InvalidOperationException("Special item escaped native path.");
        value.itemId.Value = "749";
        if (Task.Run(() => GeodePreviewBridge.TryRead(value, out _)).Result)
            throw new InvalidOperationException("Worker thread entered display optimization.");
        Console.WriteLine("PASS private geode roll and icon entry points, missing host, mystery box");
    }
}
#endif
