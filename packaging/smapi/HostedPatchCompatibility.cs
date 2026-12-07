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
    private static readonly Guid NpcMapLocations = new("2ebc189a-c32d-4662-b645-373390cd9ff8");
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

        if (VirtualKeyboardCompatibility.Prepare(modId, module))
            return true;

        if (modId == "Bouhm.NPCMapLocations" && module.Mvid == NpcMapLocations)
        {
            var tick = module.GetType("NPCMapLocations.ModEntry").Methods.Single(m => m.Name == "OnUpdateTicked");
            var updates = tick.Body.Instructions.Where(i => i.Operand is MethodReference
                { Name: "get_IsMainPlayer", DeclaringType.FullName: "StardewModdingAPI.Context" }).ToArray();
            var markers = tick.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "UpdateMarkers" });
            if (updates.Length != 2 || updates[0].Offset >= markers.Offset || updates[1].Offset <= markers.Offset)
                return false;
            // The first check forces a full marker refresh even on a solo farmer's
            // closed map. Leave the minimap, map-open flag and network broadcast intact.
            updates[0].Operand = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(NeedsHostMarkers))!);
            return true;
        }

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
        {
            SizeUnboxedDialogue(module);
            reversePatches = [("DialogueUnboxed.Runtime.DialoguePatches", ["NativeDraw"])];
        }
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

    public static bool NeedsHostMarkers() => Context.IsMainPlayer &&
        (Context.IsMultiplayer || Game1.activeClickableMenu is not null ||
         AppContext.GetData("Stardew.CompanionMapVisible") is not Func<bool> visible || visible());

    private static void SizeUnboxedDialogue(ModuleDefinition module)
    {
        var controller = module.GetType("DialogueUnboxed.Runtime.PresentationController");
        var pixels = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(UnboxedPixels))!);
        var font = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(UnboxedFontPercent))!);
        var configure = module.GetType("DialogueUnboxed.Presentation.GameText").Methods.Single(m => m.Name == "Configure");
        var il = configure.Body.GetILProcessor();
        var first = configure.Body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Call, font));
        il.InsertBefore(first, il.Create(OpCodes.Starg_S, configure.Parameters[0]));

        // Change the authored dimensions before the mod wraps text, places bubbles,
        // and publishes response hit boxes. Its edge and collision checks run normally.
        var measure = controller.Methods.Single(m => m.Name == "Measure" && m.Parameters.Count == 6);
        il = measure.Body.GetILProcessor();
        foreach (var ins in measure.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_I4 && i.Operand is 128 or 240 or 336 or 536).ToArray())
            il.InsertAfter(ins, il.Create(OpCodes.Call, pixels));
        var portrait = controller.Methods.Single(m => m.Name == "PortraitSelection");
        il = portrait.Body.GetILProcessor();
        var done = portrait.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
        var bubble = portrait.ReturnType.Resolve();
        var size = bubble.Fields.Single(f => f.Name == "PortraitSize");
        // The portrait provider can replace the stock size while resolving an expression.
        // HDSize already applies the scale, including when a portrait changes mid-page.
        il.InsertBefore(done, il.Create(OpCodes.Dup));
        il.InsertBefore(done, il.Create(OpCodes.Ldfld, bubble.Fields.Single(f => f.Name == "IsHD")));
        il.InsertBefore(done, il.Create(OpCodes.Brtrue_S, done));
        il.InsertBefore(done, il.Create(OpCodes.Dup));
        il.InsertBefore(done, il.Create(OpCodes.Dup));
        il.InsertBefore(done, il.Create(OpCodes.Ldfld, size));
        il.InsertBefore(done, il.Create(OpCodes.Call, pixels));
        il.InsertBefore(done, il.Create(OpCodes.Stfld, size));
        var hd = controller.Methods.Single(m => m.Name == "HDSize");
        il = hd.Body.GetILProcessor();
        il.InsertBefore(hd.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret), il.Create(OpCodes.Call, pixels));
    }

    private static float UnboxedScale => Math.Clamp(Math.Min((Game1.uiViewport.Width - 48) / 1120f,
        (Game1.uiViewport.Height - 112) / 640f), 1f, 1.25f);

    public static int UnboxedPixels(int pixels) => (int)MathF.Round(pixels * UnboxedScale / 4f) * 4;
    public static int UnboxedFontPercent(int percent) => Math.Min(150, (int)MathF.Round(percent * UnboxedScale / 5f) * 5);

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
