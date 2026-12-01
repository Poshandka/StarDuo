using System;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewValley;

namespace StardewModdingAPI.Framework.ModLoading;

public static class HostedPatchCompatibility
{
    private static readonly Guid NpcExclusions = new("f67d09f4-326c-44a4-908e-64eb69e1419b");
    private static readonly Guid FashionSense = new("917c0152-6d14-4129-94ad-dd271b1e84de");
    private static readonly Guid DialogueUnboxed = new("4d4c4699-3330-4b69-9728-bf33be3f6fa0");
    private static readonly (string TypeName, string[] Methods)[] FashionReversePatches =
    [
        ("FashionSense.Framework.Patches.Renderer.DrawPatch", ["ExecuteRecolorActionsReversePatch", "SwapColorReversePatch", "DrawReversePatch"]),
        ("FashionSense.Framework.Patches.Core.GamePatch", ["IsRainingHereReversePatch", "IsSnowingHereReversePatch"])
    ];
    private static Func<NPC, bool, bool>? excludeMovieInvitation;

    internal static bool Prepare(string modId, ModuleDefinition module)
    {
        if (!OperatingSystem.IsIOS())
            return false;

        // The desktop transpiler rewrites a 2,500-instruction method which
        // crashes the iOS Mono interpreter during optimization. Use the same
        // predicate at the identical point in the precompiled game method.
        if (modId == "Esca.CustomNPCExclusions" && module.Mvid == NpcExclusions)
        {
            var type = module.GetType("CustomNPCExclusions.HarmonyPatch_MovieInvitation");
            var apply = type.Methods.Single(method => method.Name == "ApplyPatch");
            var predicate = type.Methods.Single(method => method.Name == "ExcludeNPCFromTheaterInvitation");
            var constructor = module.ImportReference(typeof(Func<NPC, bool, bool>).GetConstructor([typeof(object), typeof(IntPtr)])!);
            var register = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(RegisterMovieInvitation))!);
            apply.Body = new MethodBody(apply);
            var il = apply.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, predicate);
            il.Emit(OpCodes.Newobj, constructor);
            il.Emit(OpCodes.Call, register);
            il.Emit(OpCodes.Ret);
            return true;
        }

        (string TypeName, string[] Methods)[] reversePatches;
        if (modId == "PeacefulEnd.FashionSense" && module.Mvid == FashionSense)
            reversePatches = FashionReversePatches;
        else if (modId == "ACharles.DialogueUnboxed" && module.Mvid == DialogueUnboxed)
            reversePatches = [("DialogueUnboxed.Runtime.DialoguePatches", ["NativeDraw"])];
        else
            return false;
        var mapping = Type.GetType("StarDuo.ModRuntime.OriginalBodyAttribute, StarDuo.ModRuntime", throwOnError: true)!;
        var attribute = module.ImportReference(mapping.GetConstructor([typeof(string), typeof(string)])!);
        var generated = module.ImportReference(typeof(CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!);
        foreach (var (typeName, methods) in reversePatches)
        {
            var type = module.GetType(typeName);
            foreach (string name in methods)
                PreparedEntry.Add(type.Methods.Single(method => method.Name == name && method.IsStatic), attribute, generated);
        }
        return true;
    }

    public static void RegisterMovieInvitation(Harmony harmony, Func<NPC, bool, bool> predicate)
    {
        var hook = AccessTools.DeclaredMethod(typeof(NPC), "StarDuo_HandleMovieInvitation", [typeof(bool)])
            ?? throw new MissingMethodException(typeof(NPC).FullName, "StarDuo_HandleMovieInvitation");
        var postfix = AccessTools.DeclaredMethod(typeof(HostedPatchCompatibility), nameof(AfterMovieInvitationCheck));
        harmony.Patch(hook, postfix: new HarmonyMethod(postfix));
        excludeMovieInvitation = predicate;
    }

    private static void AfterMovieInvitationCheck(NPC __instance, bool probe, ref bool __result)
    {
        if (!__result)
            __result = excludeMovieInvitation?.Invoke(__instance, probe) == true;
    }
}
