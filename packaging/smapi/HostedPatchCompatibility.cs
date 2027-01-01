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
    private static readonly Guid FashionSense750 = new("917c0152-6d14-4129-94ad-dd271b1e84de");
    // 7.6.0 has the same five renderer/weather stand-ins and Apply sites.
    private static readonly Guid FashionSense760 = new("d6aa580a-b4fd-4e65-b0e6-f6db1c582940");
    private static readonly Guid DialogueUnboxed = new("4d4c4699-3330-4b69-9728-bf33be3f6fa0");
    private static readonly (string TypeName, string[] Methods)[] FashionReversePatches =
    [
        ("FashionSense.Framework.Patches.Renderer.DrawPatch", ["ExecuteRecolorActionsReversePatch", "SwapColorReversePatch", "DrawReversePatch"]),
        ("FashionSense.Framework.Patches.Core.GamePatch", ["IsRainingHereReversePatch", "IsSnowingHereReversePatch"])
    ];
    private static Func<NPC, bool, bool>? excludeMovieInvitation;

    // Steam 1.6.15 stores the outside location in local 1 and discards the
    // bool returned by TryAdd. Preserve the author's own updateHappiness call.
    public static CodeMatch[] AnimalExitPattern(CodeMatch[] original)
    {
        if (original.Length != 10) throw new InvalidOperationException("Unexpected Better Pigs exit pattern.");
        return [new CodeMatch(System.Reflection.Emit.OpCodes.Ldloc_1),
            original[1], original[2], original[3], original[4], original[5], original[6],
            new CodeMatch(System.Reflection.Emit.OpCodes.Pop), original[7], original[8], original[9]];
    }

    // Keep the normal constructor guard. These two patches need a specific
    // argument or the layout phase, never the whole initialization sequence.
    private static bool RedirectConstructor(ModuleDefinition module, string typeName, string prefix)
    {
        var apply = module.GetType(typeName)?.Methods.SingleOrDefault(m => m.Name == "Apply");
        var marker = apply?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr &&
            i.Operand is string name && name == prefix);
        var site = marker?.Previous?.Previous;
        if (site?.OpCode != OpCodes.Ldtoken || site.Previous == null ||
            (prefix == "ItemGrabMenuCtor_Prefix" ? site.Previous.OpCode != OpCodes.Ldloc_0 :
            site.Previous.Operand is not MethodReference { Name: "Constructor", DeclaringType.FullName: "HarmonyLib.AccessTools" }))
            throw new InvalidOperationException("Unknown constructor lookup in " + typeName);
        var il = apply!.Body.GetILProcessor();
        il.InsertBefore(site, il.Create(OpCodes.Call, module.ImportReference(
            typeof(HostedPatchCompatibility).GetMethod(nameof(ConstructionSite))!)));
        return true;
    }

    private const string PrismaticRex = "JollyLlama.PrismaticDinosaur.Prismatic Pepper Rex";
    private const string PrismaticEgg = "JollyLlama.PrismaticDinosaur.PrismaticDinosaurEgg";

    // 1.0.1 ships the code separately from the data. Guard the two *taken*
    // branches only, leaving the author's RNG and the vanilla path untouched.
    private static bool PreparePrismaticDinosaur(ModuleDefinition module)
    {
        // The author's Nexus binary keeps debug locals/nops; the matching
        // source build folds the same tests directly into branch instructions.
        bool nexus = module.Mvid == new Guid("cac5b459-8967-4606-9fb2-7036575f37f6");
        if (!nexus && module.Mvid != new Guid("3b26843d-81cb-4c5e-853c-688876e01f33"))
            return false;
        const string type = "PrismaticDinosaur.Patches.MonsterPatcher";
        const string prefix = "MonsterConstructor_Prefix";
        var spawn = module.GetType(type).Methods.Single(m => m.Name == prefix);
        var drop = module.GetType("PrismaticDinosaur.Patches.DinoMonsterPatcher").Methods.Single(m => m.Name == "getExtraDropItems_Prefix");
        var assign = spawn.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && i.Operand is PrismaticRex);
        var match = drop.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && i.Operand is PrismaticRex);
        var spawnSkip = assign.Previous.Previous;
        var spawnEnd = assign.Next.Next;
        var dropSkip = match.Next.Next;
        if (nexus)
        {
            if (spawnSkip.OpCode != OpCodes.Nop || spawnEnd.OpCode != OpCodes.Nop ||
                dropSkip.OpCode != OpCodes.Stloc_0 || dropSkip.Next.OpCode != OpCodes.Ldloc_0)
                throw new InvalidOperationException("Unknown Prismatic Dinosaur debug layout.");
            spawnSkip = spawnSkip.Previous;
            spawnEnd = spawnEnd.Next;
            dropSkip = dropSkip.Next.Next;
        }
        if (assign.Previous.OpCode != OpCodes.Ldarg_1 || assign.Next.OpCode != OpCodes.Stind_Ref ||
            spawnSkip.OpCode != (nexus ? OpCodes.Brfalse_S : OpCodes.Bge_Un_S) || spawnSkip.Operand != spawnEnd ||
            match.Next.Operand is not MethodReference { Name: "op_Equality", DeclaringType.FullName: "System.String" } ||
            dropSkip.OpCode != OpCodes.Brfalse)
            throw new InvalidOperationException("Unknown Prismatic Dinosaur replacement or drop branch.");

        void Guard(MethodDefinition method, Instruction skip)
        {
            var il = method.Body.GetILProcessor();
            var body = skip.Next;
            var monitor = method.DeclaringType.Fields.Single(f => f.IsStatic && f.Name == "Monitor" &&
                f.FieldType.FullName == "StardewModdingAPI.IMonitor");
            il.InsertBefore(body, il.Create(OpCodes.Ldsfld, monitor));
            il.InsertBefore(body, il.Create(OpCodes.Call, module.ImportReference(
                typeof(HostedPatchCompatibility).GetMethod(nameof(HasPrismaticContent))!)));
            il.InsertBefore(body, il.Create(OpCodes.Brfalse, (Instruction)skip.Operand));
        }

        Guard(spawn, spawnSkip);
        Guard(drop, dropSkip);
        return RedirectConstructor(module, type, prefix);
    }

    // Check the live assets, not package names. Content Patcher may invalidate
    // either table between a spawn and a drop. Don't cache a negative result.
    public static bool HasPrismaticContent(IMonitor monitor)
    {
        string missing;
        try
        {
            if (!DataLoader.Monsters(Game1.content).TryGetValue(PrismaticRex, out var data) || string.IsNullOrWhiteSpace(data))
                missing = "Data/Monsters/" + PrismaticRex;
            else if (Game1.objectData == null || !Game1.objectData.TryGetValue(PrismaticEgg, out var egg) || egg == null ||
                     !ItemRegistry.Exists("(O)" + PrismaticEgg))
                missing = "Data/Objects/" + PrismaticEgg;
            else if (!Game1.content.DoesAssetExist<Microsoft.Xna.Framework.Graphics.Texture2D>("Characters/Monsters/" + PrismaticRex))
                missing = "Characters/Monsters/" + PrismaticRex;
            else if (!string.IsNullOrWhiteSpace(egg.Texture) && !Game1.content.DoesAssetExist<Microsoft.Xna.Framework.Graphics.Texture2D>(egg.Texture))
                missing = egg.Texture;
            else
                return true;
        }
        catch (Exception ex)
        {
            missing = ex.GetType().Name;
        }
        monitor?.LogOnce($"棱彩恐龙所需资源缺失或不可用（{missing}），本次使用原版恐龙逻辑。请安装并启用配套内容包。", LogLevel.Warn);
        return false;
    }

    public static System.Reflection.MethodBase ConstructionSite(System.Reflection.ConstructorInfo original)
    {
        Type? owner = original.DeclaringType;
        string name = (owner?.FullName, original.GetParameters().Length) switch
        {
            ("StardewValley.Menus.ItemGrabMenu", 18) => "StarDuoStorageLayout",
            ("StardewValley.Monsters.Monster", 2) => "StarDuoMonsterName",
            _ => throw new NotSupportedException("Unexpected constructor signature.")
        };
        return AccessTools.DeclaredMethod(owner, name, original.GetParameters().Select(p => p.ParameterType).ToArray())
            ?? throw new MissingMethodException(owner!.FullName, name);
    }

    // Item Every Second populates this dictionary only while registering its
    // optional GMCM UI. The author's default for a missing category is false.
    public static bool ChanceEnabled(System.Collections.Generic.Dictionary<string, bool> settings, string category)
        => settings.TryGetValue(category, out bool enabled) && enabled;

    // A localized InputButton label (e.g. Tab in Chinese) isn't an SButton
    // enum name. Let SMAPI handle keyboard and mouse bindings identically.
    public static bool IsToolbarSwap(SButton pressed)
    {
        if (pressed == SButton.None) return false;
        foreach (var binding in Game1.options.toolbarSwap)
            if (binding.ToSButton() == pressed) return true;
        return false;
    }

    // Only adapt the reviewed module and method shape. A different build
    // continues through the normal SMAPI loader without rewriting its body.
    internal static bool PrepareLocalizedMods(string modId, ModuleDefinition module)
    {
        switch (modId)
        {
            case "Zamiel.ShiftToolbarWhenPaused" when module.Mvid == new Guid("2f43b432-3482-4e09-864e-475f4af98dbe"):
            {
                var match = module.GetType("ShiftToolbarWhenPaused.ModEntry")?.Methods.FirstOrDefault(m =>
                    m.Name == "ButtonPressedMatchesConfiguredToolbarSwapButton" && m.HasThis && m.HasBody &&
                    m.ReturnType.MetadataType == MetadataType.Boolean && m.Parameters.Count == 1 &&
                    m.Parameters[0].ParameterType.FullName == "StardewModdingAPI.SButton");
                if (match == null || match.Body.HasExceptionHandlers ||
                    !match.Body.Instructions.Any(i => i.Operand is FieldReference
                        { Name: "toolbarSwap", DeclaringType.FullName: "StardewValley.Options" }) ||
                    match.Body.Instructions.Count(i => i.Operand is MethodReference { Name: "ToString" }) != 2)
                    return false;
                match.Body = new MethodBody(match);
                var il = match.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(IsToolbarSwap))!));
                il.Emit(OpCodes.Ret);
                return true;
            }

            case "siliconmodding.NPCTokens" when module.Mvid == new Guid("8630e7e5-1ec2-411a-b647-606a53de28a8") ||
                                                module.Mvid == new Guid("a61cce38-662e-4055-99ec-2307cda31407"):
            {
                // 1.0.2 yields displayName, then falls through to the separate
                // gender/else chain on the next MoveNext, yielding a second null.
                // After returning the name, leave the iterator in its completed
                // state. Other yields (including unknown fields) are untouched.
                var move = module.GetType("NPCTokens.TokenImplement/<GetValues>d__4")?.Methods
                    .FirstOrDefault(m => m.Name == "MoveNext" && m.HasBody);
                if (move == null) return false;
                var body = move.Body.Instructions;
                var dispatch = body.FirstOrDefault(i => i.OpCode == OpCodes.Switch);
                var name = body.FirstOrDefault(i => i.Operand is MethodReference
                    { Name: "get_displayName", DeclaringType.FullName: "StardewValley.Character" });
                var resume = name?.Next?.Next?.Next?.Next;
                // The second 1.0.2 build has a single unconditional branch at
                // each switch exit. Validate both destinations before editing.
                static Instruction? Destination(Instruction? site)
                    => site != null && (site.OpCode == OpCodes.Br || site.OpCode == OpCodes.Br_S)
                        ? site.Operand as Instruction : site;
                if (dispatch?.Operand is not Instruction[] targets || targets.Length <= 2 ||
                    Destination(dispatch.Next) is not { } done ||
                    done.OpCode != OpCodes.Ldc_I4_0 || done.Next?.OpCode != OpCodes.Ret ||
                    name?.Next?.Next?.Operand is not FieldReference { Name: "<>2__current" } ||
                    resume?.OpCode != OpCodes.Ldc_I4_2 ||
                    resume.Next?.Operand is not FieldReference { Name: "<>1__state" } ||
                    resume.Next.Next?.OpCode != OpCodes.Ldc_I4_1 || resume.Next.Next.Next?.OpCode != OpCodes.Ret ||
                    Destination(targets[2]) is not { } resumed || resume.Next.Next.Next.Next != resumed ||
                    resumed.Next?.OpCode != OpCodes.Ldc_I4_M1)
                    return false;
                resume.OpCode = OpCodes.Ldc_I4_M1;
                return true;
            }

            case "binarynova.instanttoolupgrades" when module.Mvid == new Guid("10276149-e1de-4d51-8ce5-b118516449c6") ||
                                                     module.Mvid == new Guid("161bc546-d5f3-40d5-a2a0-ec06e85b1657"):
            {
                // Match the base asset while applying the author's own edit
                // to the requested locale. No replacement strings in the host.
                var edit = module.GetType("InstantToolUpgrades.ModEntry")?.Methods.FirstOrDefault(m =>
                    m.Name == "OnAssetRequested" && m.HasBody);
                var getter = edit?.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Callvirt &&
                    i.Operand is MethodReference { Name: "get_Name", DeclaringType.FullName: "StardewModdingAPI.Events.AssetRequestedEventArgs" } &&
                    i.Next?.Operand is "Strings/StringsFromCSFiles" &&
                    i.Next.Next?.Next?.Operand is MethodReference { Name: "IsEquivalentTo" });
                if (getter == null) return false;
                getter.Operand = module.ImportReference(typeof(StardewModdingAPI.Events.AssetRequestedEventArgs)
                    .GetProperty(nameof(StardewModdingAPI.Events.AssetRequestedEventArgs.NameWithoutLocale))!.GetMethod!);
                return true;
            }
            default:
                return false;
        }
    }

    // Split only the verified World Atlas patch. Its transpiler looks for
    // ldloc.0 / call GetPositionData and the postfix needs the completed menu.
    public static System.Reflection.MethodInfo PatchMapPage(Harmony harmony, System.Reflection.MethodBase ctor,
        HarmonyMethod? prefix, HarmonyMethod postfix, HarmonyMethod transpiler, HarmonyMethod? finalizer)
    {
        if (ctor.DeclaringType != typeof(StardewValley.Menus.MapPage) || !ctor.IsConstructor
            || prefix != null || finalizer != null || transpiler?.method?.Name != "ctorTranspiler"
            || postfix?.method?.Name != "ctorPostfix")
            throw new NotSupportedException("Unexpected World Atlas constructor patch.");
        var lookup = AccessTools.DeclaredMethod(ctor.DeclaringType, "StarDuoMapPosition")
            ?? throw new MissingMethodException("Rebuild the iOS game core for World Atlas 1.2.1.");
        harmony.Patch(lookup, transpiler: transpiler);
        return harmony.Patch(ctor, postfix: postfix);
    }

    private static bool PrepareAtlas(ModuleDefinition module)
    {
        var source = module.GetType("WorldAtlas.VanillaLoader")?.Methods.SingleOrDefault(m => m.Name == "VanillaPatches");
        if (source?.HasBody != true) return false;
        var site = source.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name: "Patch", DeclaringType.FullName: "HarmonyLib.Harmony", Parameters.Count: 5 });
        if (site == null || !source.Body.Instructions.TakeWhile(i => i != site)
            .Any(i => i.OpCode == OpCodes.Ldstr && i.Operand is "ctorTranspiler")) return false;
        site.OpCode = OpCodes.Call;
        site.Operand = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(PatchMapPage))!);
        return true;
    }

    // Furniture Framework 3.3.0 puts Vector2 into local 20 in the
    // replacement IL. This is Fence on the supported Steam build. Consume
    // the vector by value, leaving the original coordinate calculation,
    // click filter, labels and IsClicked call intact.
    public static Microsoft.Xna.Framework.Point FurniturePoint(Microsoft.Xna.Framework.Vector2 pixel)
        => pixel.ToPoint();

    private static bool PrepareFurnitureClick(ModuleDefinition module)
    {
        var patch = module.GetType("FurnitureFramework.FFHarmony.Patches.LocationTranspilers")
            ?.Methods.SingleOrDefault(m => m.Name == "checkAction" && m.HasBody);
        if (patch == null) return false;
        var code = patch.Body.Instructions;
        var pair = code.Where(i => i.OpCode == OpCodes.Ldsfld &&
            i.Operand is FieldReference { Name: "Stloc_S" or "Ldloca_S", DeclaringType.FullName: "System.Reflection.Emit.OpCodes" }
            && i.Next?.OpCode == OpCodes.Ldc_I4_S && i.Next.Operand is sbyte slot && slot == 20 && i.Next.Next?.OpCode == OpCodes.Box).ToArray();
        var convert = code.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr && i.Operand is "ToPoint");
        if (pair.Length != 2 || convert?.Previous?.Previous?.OpCode != OpCodes.Ldtoken
            || convert.Previous.Previous.Operand is not TypeReference { FullName: "Microsoft.Xna.Framework.Vector2" }
            || pair[1].Offset >= convert.Offset || !code.Any(i => i.OpCode == OpCodes.Ldstr && i.Operand is "IsClicked"))
            return false;
        foreach (var op in pair)
        {
            op.Operand = module.ImportReference(typeof(System.Reflection.Emit.OpCodes).GetField("Nop")!);
            op.Next.OpCode = OpCodes.Ldnull;
            op.Next.Operand = null;
            op.Next.Next.OpCode = OpCodes.Nop;
            op.Next.Next.Operand = null;
        }
        convert.Previous.Previous.Operand = module.ImportReference(typeof(HostedPatchCompatibility));
        convert.Operand = nameof(FurniturePoint);
        return true;
    }

    // UIKit owns composition and candidates. Only the verified desktop
    // version needs a replacement for SDL_Init/Win32 callbacks. Keep the
    // author's config and localization, then opt in non-TextBox subscribers.
    public static void EnableNativeInputMethod(Mod mod)
    {
        AppContext.SetSwitch("StarDuo.NativeModInput", true);
        mod.Monitor.Log("iOS 使用系统输入法和候选栏，桌面 SDL 输入法界面不可用。", LogLevel.Info);
    }

    private static bool PrepareInputMethod(ModuleDefinition module)
    {
        var entry = module.GetType("InputMethodFix.ModEntry")?.Methods.SingleOrDefault(m => m.Name == "Entry" && m.HasBody);
        if (entry == null || entry.Body.HasExceptionHandlers) return false;
        var code = entry.Body.Instructions;
        var init = code.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference { Name: "InitIME", DeclaringType.FullName: "InputMethodFix.ModEntry" });
        if (init?.Previous?.OpCode != OpCodes.Ldarg_0 ||
            init.Previous.Previous?.Operand is not MethodReference { Name: "Init", DeclaringType.FullName: "InputMethodFix.Localization" })
            return false;
        init.Operand = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(EnableNativeInputMethod))!);
        while (code.Last() != init) code.RemoveAt(code.Count - 1);
        code.Add(Instruction.Create(OpCodes.Ret));
        return true;
    }

    internal static bool Prepare(string modId, string? modVersion, ModuleDefinition module)
    {
        if (!OperatingSystem.IsIOS())
            return false;

        if (modId == "Annosz.UiInfoSuite2")
            return InfoSuiteHud.Prepare(module, modVersion);

        if (HostedPackCompatibility.Prepare(modId, modVersion, module))
            return true;

        if (modId == "Esca.TransparencySettings")
            return HostedTreeTransparency.Prepare(modId, modVersion, module);

        if (modId == "leroymilo.FurnitureFramework" && modVersion == "3.3.0"
            && module.Mvid == new Guid("621ade53-2cf7-4038-af76-3151ec89ef0e"))
        {
            bool click = PrepareFurnitureClick(module);
            return HostedFurnitureAppearance.PrepareFramework(module) || click;
        }
        if (modId == "Cyrilly.InputMethodFix" && modVersion == "1.0.7"
            && module.Mvid == new Guid("56e2d755-3422-49da-9d55-a62379f77d9d"))
            return PrepareInputMethod(module);

        if (modId == "AlanBF.WorldAtlas" && modVersion == "1.2.1"
            && module.Mvid == new Guid("4a19ae34-fad1-4983-9395-13f646fb827b"))
            return PrepareAtlas(module);

        if (ExpansionCompatibility.PrepareRidgeside(modId, modVersion, module))
            return true;

        if (PrepareLocalizedMods(modId, module) || VirtualKeyboardCompatibility.Prepare(modId, module) || HostedMovePreview.Prepare(modId, module) ||
            SpriteDrawCompatibility.TryApply(modId, module, modVersion))
            return true;

        if (modId == "RafiaBee.BiggerAutoGrabber" && module.Mvid == new Guid("573c3fe7-4ef9-4554-a68e-1f01986d8005"))
            return RedirectConstructor(module, "BiggerAutoGrabber.Framework.ChestPatches", "ItemGrabMenuCtor_Prefix");
        if (modId == "JollyLlama.PrismaticDinosaurMonster" && modVersion == "1.0.1")
            return PreparePrismaticDinosaur(module);

        if (modId == "lolmaj.AutoToolSelect" && module.Mvid == new Guid("2dd0bc00-2f5a-4dee-abf9-cee0ebb0a69d"))
        {
            // OnLaunched has already read the config. Only the optional GMCM
            // registration follows this lookup; input and HUD handlers stay live.
            var launch = module.GetType("AutoToolSelect.AutoToolSelectMod").Methods.Single(m => m.Name == "OnLaunched");
            var use = launch.Body.Instructions.Single(i => i.Operand is MethodReference
                { Name: "GetApi", DeclaringType.FullName: "StardewModdingAPI.IModRegistry" }).Next;
            if (use.OpCode != OpCodes.Dup || launch.Body.HasExceptionHandlers)
                throw new InvalidOperationException("Unknown AutoToolSelect menu registration.");
            var il = launch.Body.GetILProcessor();
            il.InsertBefore(use, il.Create(OpCodes.Dup));
            il.InsertBefore(use, il.Create(OpCodes.Brtrue, use));
            il.InsertBefore(use, il.Create(OpCodes.Pop));
            il.InsertBefore(use, il.Create(OpCodes.Ret));
            return true;
        }

        if (modId == "CrimsonIsStupid.ItemEverySecond" && module.Mvid == new Guid("76411058-2c58-4681-890a-43f966dd5529"))
        {
            var generate = module.GetType("Item_Every_Second.ModEntry").Methods.Single(m => m.Name == "GenerateItem");
            var lookup = generate.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "get_AllowChances" })
                .Next.Next.Next;
            if (lookup.OpCode != OpCodes.Callvirt || lookup.Operand is not MethodReference { Name: "get_Item" })
                throw new InvalidOperationException("Unknown item chance lookup.");
            lookup.OpCode = OpCodes.Call;
            lookup.Operand = module.ImportReference(typeof(HostedPatchCompatibility).GetMethod(nameof(ChanceEnabled))!);
            return true;
        }

        if (modId == "Darkmushu.MineOnDay1" && module.Mvid == new Guid("68c51157-50d3-4bf7-8390-8c811d39d2ec"))
        {
            // iOS resolves XNB names case-sensitively, including localized mail.
            int count = 0;
            foreach (var m in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
                foreach (var i in m.Body.Instructions)
                    if (i.OpCode == OpCodes.Ldstr && i.Operand is @"Data\Mail" &&
                        i.Next?.Operand is MethodReference { Name: "Load" })
                    {
                        i.Operand = "Data/mail";
                        count++;
                    }
            return count != 0;
        }

        if (modId == "MindMeltMax.WinterPigs" && module.Mvid == new Guid("08dbc486-b5e6-42ed-a8bd-79e8bb0c092d"))
        {
            var patch = module.GetType("BetterPigs.Patches")?.Methods.SingleOrDefault(m =>
                m.Name == "FarmAnimal_UpdateWhenNotCurrentLocation_Transpiler");
            var site = patch?.Body.Instructions.SingleOrDefault(i => i.Operand is MethodReference
                { DeclaringType.FullName: "HarmonyLib.CodeMatcher", Name: "MatchStartForward" }
                && i.Next?.OpCode == OpCodes.Ldc_I4_3 && i.Next.Next?.OpCode == OpCodes.Newarr
                && i.Next.Next.Operand is TypeReference { FullName: "HarmonyLib.CodeInstruction" });
            if (site == null)
                throw new InvalidOperationException("Unsupported Better Pigs happiness matcher.");
            var il = patch!.Body.GetILProcessor();
            il.InsertBefore(site, il.Create(OpCodes.Call, module.ImportReference(
                typeof(HostedPatchCompatibility).GetMethod(nameof(AnimalExitPattern))!)));
            return true;
        }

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
        if (modId == "PeacefulEnd.FashionSense" && (module.Mvid == FashionSense750 || module.Mvid == FashionSense760))
            reversePatches = FashionReversePatches;
        else if (ExpansionCompatibility.PrepareTextures(modId, modVersion, module))
        {
            HostedFurnitureAppearance.PrepareBucket(module);
            reversePatches = ExpansionCompatibility.TextureReversePatches;
        }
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

    public static bool NeedsHostMarkers()
    {
        if (!Context.IsMainPlayer) return false;
        if (Context.IsMultiplayer ||
            AppContext.GetData("Stardew.CompanionMapVisible") is not Func<bool> visible || visible()) return true;

        // The original UpdateMarkers also checks IsModMapOpen. This is only
        // the extra host force-refresh, not the minimap or broadcast gate.
        var menu = Game1.activeClickableMenu;
        if (menu == null) return false;
        if (menu.GetType() == typeof(StardewValley.Menus.GameMenu))
        {
            var game = (StardewValley.Menus.GameMenu)menu;
            if (game.currentTab == StardewValley.Menus.GameMenu.mapTab ||
                (uint)game.currentTab >= (uint)game.pages.Count) return true;
            var child = game.GetChildMenu();
            while (child != null)
            {
                if (child.GetType().FullName is not ("GenericModConfigMenu.Framework.ModConfigMenu"
                    or "GenericModConfigMenu.Framework.SpecificModConfigMenu")) return true;
                child = child.GetChildMenu();
            }
            var page = game.pages[game.currentTab];
            // A custom tab may use the markers even if its index isn't mapTab.
            return page == null || page.GetType().Assembly != typeof(Game1).Assembly ||
                page is StardewValley.Menus.MapPage;
        }
        return menu.GetType() != typeof(StardewValley.Menus.DialogueBox) || menu.GetChildMenu() != null;
    }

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
