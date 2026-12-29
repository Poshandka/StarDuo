using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Adapt only the inspected mod images, in SMAPI's in-memory copy.</summary>
internal static class ExpansionCompatibility
{
    internal static readonly (string TypeName, string[] Methods)[] TextureReversePatches =
    [
        ("AlternativeTextures.Framework.Patches.Entities.CharacterPatch", ["DrawReversePatch"]),
        ("AlternativeTextures.Framework.Patches.Buildings.BuildingPatch", ["ResetTextureReversePatch", "GetSourceRectReversePatch"])
    ];

    internal static bool PrepareTextures(string id, string? version, ModuleDefinition module)
    {
        // The inspected releases have the same three Harmony reverse stubs.
        // Check all of them before changing any IL. Repacked DLLs stay on SMAPI's normal path.
        if (id != "PeacefulEnd.AlternativeTextures" || !(version switch
        {
            "8.0.0" => module.Mvid == new Guid("21e8bfa0-ee41-484c-b7f7-cc117c99c484"),
            "8.1.1" => module.Mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522")
                    || module.Mvid == new Guid("b033af9b-044e-47b1-9eab-b2e0fdc8b957"),
            _ => false
        })) return false;
        foreach (var (typeName, methods) in TextureReversePatches)
        {
            var type = module.GetType(typeName);
            if (type == null || methods.Any(n => type.Methods.Count(m => m.Name == n && m.IsStatic && m.HasBody) != 1))
                return false;
        }

        // The fifth type in the Harmony lookup is int, but the 1.6.15
        // ResourceClump constructor takes int?. Don't change the game data.
        var apply = module.GetType("AlternativeTextures.Framework.Patches.StandardObjects.ResourceClumpPatch")
            ?.Methods.SingleOrDefault(m => m.Name == "Apply" && m.HasBody);
        var lookup = apply?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference { Name: "Constructor", DeclaringType.FullName: "HarmonyLib.AccessTools" });
        if (lookup is null)
            return false;
        var signature = apply!.Body.Instructions.TakeWhile(i => i != lookup)
            .Where(i => i.OpCode == OpCodes.Ldtoken && i.Operand is TypeReference)
            .TakeLast(7).ToArray();
        if (!signature.Select(i => ((TypeReference)i.Operand).FullName).SequenceEqual(new[]
            {
                "StardewValley.TerrainFeatures.ResourceClump", "System.Int32", "System.Int32", "System.Int32",
                "Microsoft.Xna.Framework.Vector2", "System.Int32", "System.String"
            }) || signature[5].Previous?.OpCode != OpCodes.Ldc_I4_4)
            return false;
        signature[5].Operand = module.ImportReference(typeof(int?));

        // This prompt and its width sample are both literals, not i18n keys.
        var draw = module.GetType("AlternativeTextures.Framework.UI.PaintBucketMenu")
            ?.Methods.SingleOrDefault(m => m.Name == "draw" && m.HasBody);
        if (draw != null)
        {
            var samples = draw.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr &&
                i.Operand is "Hover over an item to see its texture name!").ToArray();
            if (samples.Length == 2)
            {
                var il = draw.Body.GetILProcessor();
                var label = module.ImportReference(typeof(HostedTextureText).GetMethod(nameof(HostedTextureText.Hint))!);
                foreach (var sample in samples) il.InsertAfter(sample, il.Create(OpCodes.Call, label));
            }
        }
        var spray = module.GetType("AlternativeTextures.Framework.UI.SprayCanMenu")
            ?.Methods.SingleOrDefault(m => m.Name == "draw" && m.HasBody);
        if (spray != null)
        {
            var il = spray.Body.GetILProcessor();
            var label = module.ImportReference(typeof(HostedTextureText).GetMethod(nameof(HostedTextureText.SprayLabel))!);
            foreach (var text in spray.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr &&
                         i.Operand is string value && HostedTextureText.ChineseSprayLabel(value) != value).ToArray())
                il.InsertAfter(text, il.Create(OpCodes.Call, label));
        }
        if (module.Mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522"))
            PrepareSlices(module);
        return true;
    }

    private static void PrepareSlices(ModuleDefinition module)
    {
        if (AppContext.GetData("StarDuo.AtUpload") is not Action<Texture2D, Color[]> uploaded
            || AppContext.GetData("StarDuo.AtSlice") is not Func<Texture2D, Rectangle, Color[], bool> copy) return;
        var split = module.GetType("AlternativeTextures.AlternativeTextures")?.Methods
            .SingleOrDefault(m => m.Name == "SplitVerticalTexturesToModel" && m.HasBody);
        if (split == null) return;
        var reads = split.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is GenericInstanceMethod { Name: "GetData", DeclaringType.FullName: "Microsoft.Xna.Framework.Graphics.Texture2D",
                HasThis: true, ReturnType.FullName: "System.Void" } read &&
            read.GenericArguments.Count == 1 && read.GenericArguments[0].FullName == "Microsoft.Xna.Framework.Color" &&
            read.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(new[] {
                "System.Int32", "System.Nullable`1<Microsoft.Xna.Framework.Rectangle>", "!!0[]", "System.Int32", "System.Int32"
            })).ToArray();
        if (reads.Length != 1) return;
        var bridge = module.ImportReference(typeof(HostedTextureText).GetMethod(nameof(HostedTextureText.ReadSlice))!);
        reads[0].OpCode = OpCodes.Call;
        reads[0].Operand = bridge;
        HostedTextureText.Copy = copy;
        HostedTextureText.Uploaded = uploaded;
    }

    internal static bool PrepareRidgeside(string id, string? version, ModuleDefinition module)
    {
        if (id != "Rafseazz.RidgesideVillage" || version is not ("2.5.17" or "2.5.18")
            || module.Mvid != new Guid("29343b77-ed0f-4987-aecd-ea2d66d44acd"))
            return false;

        // The bundled development DLL predates two fixes in the accompanying
        // sources. Do not rewrite a newer build just because its version matches.
        var quest = module.GetType("RidgesideVillage.Questing.QuestFactory")?.Methods
            .SingleOrDefault(m => m.Name == "GetRandomHandCraftedQuest" && m.HasBody);
        var path = quest?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr &&
            i.Operand is "data/quests" && i.Next?.Operand is MethodReference
                { Name: "NormalizeAssetName", DeclaringType.FullName: "StardewModdingAPI.Utilities.PathUtilities" }
            && i.Next.Next?.Operand is MethodReference { Name: "Load", DeclaringType.FullName: "StardewModdingAPI.IGameContentHelper" });
        if (path is null)
            return false;
        path.Operand = "Data/Quests";
        // The inspected 2.5.17 and 2.5.18 DLLs are identical. Only the
        // newer CP content declares the portrait option.
        if (version == "2.5.18") AddPortraitToken(module);
        return true;
    }

    // This build's content pack already consumes PortraitStyle. Expose the
    // matching config field and token via its own CP registration and API.
    private static void AddPortraitToken(ModuleDefinition module)
    {
        var config = module.GetType("RidgesideVillage.ModConfig");
        var tokens = module.GetType("RidgesideVillage.CustomCPTokens");
        var init = config?.Methods.SingleOrDefault(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        var register = tokens?.Methods.SingleOrDefault(m => m.Name == "RegisterTokens" && m.HasBody);
        var getter = tokens?.Methods.SingleOrDefault(m => m.Name == "get_Config" && !m.IsStatic && !m.HasParameters);
        var manifest = tokens?.Fields.SingleOrDefault(f => f.Name == "ModManifest" && !f.IsStatic);
        if (config is null || tokens is null || init is null || register is null || getter?.ReturnType != config || manifest is null
            || config.Fields.Any(f => f.Name == "PortraitStyle") || register.Body.Instructions.Any(i => i.Operand is "PortraitStyle"))
            return;
        var end = register.Body.Instructions.Last();
        var configEnd = init.Body.Instructions.Last();
        var callback = register.Body.Instructions.LastOrDefault(i => i.OpCode == OpCodes.Newobj);
        if (end.OpCode != OpCodes.Ret || configEnd.OpCode != OpCodes.Ret ||
            register.Body.Variables.FirstOrDefault()?.VariableType.FullName != "RidgesideVillage.IContentPatcherApi" ||
            end.Previous?.Operand is not MethodReference { Name: "RegisterToken", DeclaringType.FullName: "RidgesideVillage.IContentPatcherApi" } api ||
            callback?.Operand is not MethodReference { DeclaringType: GenericInstanceType func } ctor ||
            func.FullName != "System.Func`1<System.Collections.Generic.IEnumerable`1<System.String>>")
            return;

        var style = new FieldDefinition("PortraitStyle", FieldAttributes.Public, module.TypeSystem.String);
        config.Fields.Add(style);
        var il = init.Body.GetILProcessor();
        il.InsertBefore(configEnd, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(configEnd, il.Create(OpCodes.Ldstr, "Original"));
        il.InsertBefore(configEnd, il.Create(OpCodes.Stfld, style));

        var values = new MethodDefinition("StarDuoPortraitStyle", MethodAttributes.HideBySig | MethodAttributes.Private,
            func.GenericArguments[0]);
        tokens.Methods.Add(values);
        il = values.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Newarr, module.TypeSystem.String);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, getter);
        il.Emit(OpCodes.Ldfld, style);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Ret);

        il = register.Body.GetILProcessor();
        il.InsertBefore(end, il.Create(OpCodes.Ldloc_0));
        il.InsertBefore(end, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(end, il.Create(OpCodes.Ldfld, manifest));
        il.InsertBefore(end, il.Create(OpCodes.Ldstr, style.Name));
        il.InsertBefore(end, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(end, il.Create(OpCodes.Ldftn, values));
        il.InsertBefore(end, il.Create(OpCodes.Newobj, ctor));
        il.InsertBefore(end, il.Create(OpCodes.Callvirt, api));
    }
}

/// <summary>Called from the verified texture picker without caching the user's language.</summary>
public static class HostedTextureText
{
    internal static Action<Texture2D, Color[]>? Uploaded;
    internal static Func<Texture2D, Rectangle, Color[], bool>? Copy;

    /// <summary>Keep the exact original call for cache misses, reloads and non-startup work.</summary>
    public static void ReadSlice(Texture2D source, int level, Rectangle? rect, Color[] destination, int start, int count)
    {
        if (level == 0 && start == 0 && rect is { } area && destination != null && count == destination.Length
            && Copy?.Invoke(source, area, destination) == true) return;
        source.GetData(level, rect, destination!, start, count);
    }

    /// <summary>Keep the original hover prompt outside the Chinese locale.</summary>
    public static string Hint(string original) =>
        StardewValley.LocalizedContentManager.CurrentLanguageCode == StardewValley.LocalizedContentManager.LanguageCode.zh
            ? StardewValley.Game1.activeClickableMenu?.GetType().Name == "SprayCanMenu"
                ? "点选外观，按 B 保存，再轻点目标喷涂" : "点选外观，轻触放大镜旁的输入框搜索"
            : original;

    /// <summary>Translate the verified spray menu's fixed labels at draw time.</summary>
    public static string SprayLabel(string original) =>
        StardewValley.LocalizedContentManager.CurrentLanguageCode == StardewValley.LocalizedContentManager.LanguageCode.zh
            ? ChineseSprayLabel(original) : original;

    internal static string ChineseSprayLabel(string original) => original switch
    {
        "Radius" => "半径",
        "  ---\nQuick\nSelect" => "  ---\n快速\n选择",
        "All" => "全选",
        "None" => "清空",
        "Selected\nTextures" => "已选\n外观",
        _ => original
    };
}
