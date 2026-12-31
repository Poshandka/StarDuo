using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

// Use the same typed managed dispatch as the precompiled game. Only prepare targets
// identified by local patch declarations, explicit lookup sites or verified Mod builds.
internal static class HostedHarmonyCompatibility
{
    private const string Mapping = "StarDuo.ModRuntime.OriginalBodyAttribute";

    internal static int Prepare(ModuleDefinition module, string? modId = null, string? version = null)
    {
        if (module.Assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
            return 0;

        var known = KnownTarget(module, modId, version);
        bool local = module.AssemblyReferences.Any(a => a.Name == "0Harmony" && a.Version.Major == 2);
        bool external = module.Mvid == new Guid("87be113b-5804-40fe-a7fd-32595d2b3191")
            && modId == "Annosz.UiInfoSuite2" && version == "2.3.7";
        bool automate = modId == "Pathoschild.Automate" && version == "2.6.1"
            && module.Mvid == new Guid("0b9efb57-e7cf-4217-a7e6-70c6e8aa88fd");
        bool tractor = modId == "Pathoschild.TractorMod" && version == "4.24.4"
            && module.Mvid == new Guid("3158874e-1920-4654-85d5-82d2807c0ae9");
        if (!local && known == null && !external && !automate && !tractor)
            return 0;

        var targets = new HashSet<MethodDefinition>();
        if (known != null)
            targets.Add(known);
        if (local)
            CollectLocalTargets(module, targets);

        // GMCM Layered Groups patches the menu after construction and
        // refreshes the scrollbar. Never admit arbitrary Mod constructors.
        MethodDefinition? menuCtor = null;
        if (known?.Name == "get_ModName")
        {
            menuCtor = module.GetType("GenericModConfigMenu.Framework.ModConfigMenu")?.Methods
                .SingleOrDefault(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 6 && m.HasBody);
            if (menuCtor != null && menuCtor.Body.Instructions.Count(i => i.OpCode == OpCodes.Ret) == 1
                && menuCtor.Body.Instructions.Last().OpCode == OpCodes.Ret)
                targets.Add(menuCtor);
            var scroll = module.GetType("SpaceShared.UI.Table")?.Methods
                .SingleOrDefault(m => m.Name == "UpdateScrollbar" && !m.HasParameters && !m.IsStatic);
            if (scroll != null)
                targets.Add(scroll);
        }

        // A patch owned by a second Mod isn't discoverable by inspecting
        // local Harmony attributes. Keep foreign targets pinned to known DLLs.
        void Include(string type, params string[] methods)
        {
            var host = module.GetType(type);
            if (host == null) return;
            foreach (var method in host.Methods)
                if (methods.Contains(method.Name)) targets.Add(method);
        }
        if (known?.Name == "get_ModName")
        {
            Include("GenericModConfigMenu.Framework.ModConfigMenu", "gameWindowSizeChanged", "draw", "update", "receiveLeftClick", "receiveScrollWheelAction", "performHoverAction");
            Include("GenericModConfigMenu.Framework.SpecificModConfigMenu", "draw");
        }
        // Extra Machine Config and Item Extensions register these patches
        // from a different DLL. Match the exact signature even on known builds.
        void Instance(string type, string signature)
        {
            var method = module.GetType(type)?.Methods.SingleOrDefault(m => !m.IsStatic &&
                m.HasBody && m.FullName == signature);
            if (method != null) targets.Add(method);
        }
        if (automate)
        {
            const string ns = "Pathoschild.Stardew.Automate.";
            const string machine = ns + "Framework.Machines.DataBasedObjectMachine";
            const string pot = ns + "Framework.Machines.Objects.CrabPotMachine";
            const string result = ns + "ITrackedStack ";
            Instance(machine, result + machine + "::GetOutput()");
            Instance(pot, result + pot + "::GetOutput()");
            Instance(ns + "TrackedItem", "StardewValley.Item " + ns + "TrackedItem::Take(System.Int32)");
        }
        if (tractor)
        {
            const string ns = "Pathoschild.Stardew.TractorMod.Framework.";
            const string seed = ns + "Attachments.SeedAttachment";
            Instance(ns + "TractorManager", "System.Void " + ns + "TractorManager::UpdateAttachmentEffects()");
            Instance(seed, "System.Boolean " + seed + "::Apply(Microsoft.Xna.Framework.Vector2,StardewValley.Object,StardewValley.TerrainFeatures.TerrainFeature,StardewValley.Farmer,StardewValley.Tool,StardewValley.Item,StardewValley.GameLocation)");
        }
        if (external)
        {
            Include("UIInfoSuite2.UIElements.LocationOfTownsfolk", "GetMapCoordinatesForNPC", "DrawNPC");
            // Menus opened after UpdateTicked may render once before the Mod
            // creates the per-screen button. Defer only this button for that
            // frame. The normal menu hook owns creation, resize and disposal.
            var draw = module.GetType("UIInfoSuite2.Options.ModOptionsPageHandler")?.Methods
                .SingleOrDefault(m => m.Name == "DrawButton" && m.HasBody && m.Parameters.Count == 1);
            if (draw?.Body.Instructions is { Count: > 5 } code &&
                code[0].OpCode == OpCodes.Ldarg_0 && code[1].OpCode == OpCodes.Ldfld &&
                code[1].Operand is FieldReference { Name: "_modOptionsPageButton" } &&
                code[2].OpCode == OpCodes.Callvirt && code[2].Operand is MethodReference { Name: "get_Value" } &&
                code[3].OpCode == OpCodes.Stloc_0 && code[4].OpCode == OpCodes.Ldloc_0 &&
                code[5].OpCode == OpCodes.Ldarg_1 && draw.ReturnType.MetadataType == MetadataType.Void)
            {
                var il = draw.Body.GetILProcessor();
                var ready = code[4];
                il.InsertBefore(ready, il.Create(OpCodes.Ldloc_0));
                il.InsertBefore(ready, il.Create(OpCodes.Brtrue_S, ready));
                il.InsertBefore(ready, il.Create(OpCodes.Ret));
            }
            // Only the tooltip on this verified tab shares the host label.
            // Preserve UI Info Suite's own settings page and its translations.
            var rendered = module.GetType("UIInfoSuite2.Options.ModOptionsPageHandler")?.Methods
                .SingleOrDefault(m => m.Name == "OnRenderedMenu" && m.HasBody);
            if (rendered != null)
            {
                var call = rendered.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Call &&
                    i.Operand is MethodReference { FullName: "System.String UIInfoSuite2.I18n::OptionsTabTooltip()" });
                if (call != null && call.Next?.Operand is FieldReference { Name: "smallFont" })
                {
                    // The short hover branch in 2.3.7 spans 124 bytes before the five-byte call.
                    rendered.Body.SimplifyMacros();
                    rendered.Body.GetILProcessor().InsertAfter(call, Instruction.Create(OpCodes.Call,
                        module.ImportReference(typeof(HostedModTab).GetMethod(nameof(HostedModTab.Label))!)));
                    rendered.Body.OptimizeMacros();
                }
            }
        }
        if (modId == "PeacefulEnd.AlternativeTextures" && version == "8.1.1"
            && (module.Mvid == new Guid("b033af9b-044e-47b1-9eab-b2e0fdc8b957") ||
                module.Mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522")))
        {
            const string standard = "AlternativeTextures.Framework.Patches.StandardObjects.";
            Include(standard + "ObjectPatch", "DrawPlacementBoundsPrefix", "PlacementActionPostfix");
            Include(standard + "FurniturePatch", "DrawPrefix", "DrawInMenuPrefix");
            Include(standard + "BedFurniturePatch", "DrawPrefix");
        }
        // HHD interposes on these two patches in Precise Furniture.
        if (modId == "Espy.PreciseFurniture" && version == "1.1.1"
            && module.Mvid == new Guid("cf709aad-fd00-4fee-92e9-1e7e73ae923c"))
        {
            const string ns = "PreciseFurniture.Framework.Patches.StandardObjects.";
            Include(ns + "FishTankFurniturePatch", "GetTankBoundsPostfix");
            Include(ns + "FurniturePatch", "GetSeatPositionsPrefix");
        }
        if (modId == "tlitookilakin.HappyHomeDesigner" && version == "2.7.1"
            && module.Mvid == new Guid("9708b56a-29d0-4229-a38a-dee5fd2d66fc"))
            Include("HappyHomeDesigner.Patches.AltTex", "ObjectDraw");

        if (modId == "leroymilo.FurnitureFramework" && version == "3.3.0"
            && module.Mvid == new Guid("621ade53-2cf7-4038-af76-3151ec89ef0e"))
            Include("FurnitureFramework.Data.FType.FType", "IsClicked");

        int prepared = 0;
        MethodReference? attribute = null, generated = null;
        foreach (var method in targets)
        {
            if (!Eligible(method, method == menuCtor))
                continue;
            attribute ??= module.ImportReference(Type.GetType(Mapping + ", StarDuo.ModRuntime", true)!
                .GetConstructor([typeof(string), typeof(string)])!);
            generated ??= module.ImportReference(typeof(CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!);
            PreparedEntry.Add(method, attribute, generated, constructorPostfix: method == menuCtor);
            prepared++;
        }
        return prepared;
    }

    // On the verified iOS loadout the optional lookup creates a second
    // interpreted detour in IsNoSpawnTile during the first NewDay. Omit just
    // that registration in SMAPI's private copy, as with MMAP's own opt-out.
    internal static bool UseOriginalTileLookup(ModuleDefinition module, string modId, string version)
    {
        if (modId != "mushymato.MMAP" || version != "1.15.1"
            || module.Assembly.Name.Name != "MiscMapActionsProperties"
            || module.Mvid != new Guid("1234a739-296b-4b6e-a73f-7b86e97d1094")
            || module.Assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
            return false;
        var entry = module.GetType("MiscMapActionsProperties.ModEntry")?.Methods
            .FirstOrDefault(m => m.Name == "Entry" && m.HasBody && m.Parameters.Count == 1);
        if (entry == null) return false;
        var sites = entry.Body.Instructions.Where(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference { HasThis: false,
                FullName: "System.Void MiscMapActionsProperties.Framework.Wheels.Optimization::Setup()" } &&
            i.Previous?.OpCode.FlowControl == FlowControl.Cond_Branch &&
            i.Previous.Previous?.Operand is FieldReference {
                FullName: "System.Boolean MiscMapActionsProperties.ModConfig::Enable_doesTileHaveProperty_Optimization" })
            .ToArray();
        if (sites.Length != 1) return false;
        sites[0].OpCode = OpCodes.Nop;
        sites[0].Operand = null;
        return true;
    }

    private static MethodDefinition? KnownTarget(ModuleDefinition module, string? modId, string? version)
    {
        // GMCM has no Harmony reference. GMCMModNameI18n resolves the getter
        // by name after GMCM has loaded, too late to prepare its assembly.
        if (modId == "spacechase0.GenericModConfigMenu" && version == "1.16.0"
            && module.Assembly.Name.Name == "GenericModConfigMenu"
            && module.Mvid == new Guid("567d4091-c2e8-4a12-ad8c-85234d6b25af"))
        {
            var getter = module.GetType("GenericModConfigMenu.Framework.ModConfig")?.Properties
                .FirstOrDefault(p => p.Name == "ModName")?.GetMethod;
            if (getter is { Name: "get_ModName", IsGetter: true, IsStatic: false, HasParameters: false }
                && getter.ReturnType.MetadataType == MetadataType.String)
                return getter;
        }

        // Only the string overload is patched by Item Extensions.
        if (modId == "Esca.FarmTypeManager" && version == "1.26.1"
            && module.Mvid == new Guid("0e524ade-dda9-4512-8a9b-f938767bc775"))
            return module.GetType("FarmTypeManager.ModEntry/Utility")?.Methods.SingleOrDefault(m =>
                m.IsStatic && m.HasBody && m.FullName == "System.Boolean FarmTypeManager.ModEntry/Utility::SpawnForage(System.String,StardewValley.GameLocation,Microsoft.Xna.Framework.Vector2,System.Boolean)");

        // World Atlas 1.2.1 finds this method in NPC Map Locations by name
        // after its own UI Info Suite patches. Prepare only the verified overload.
        if (modId == "Bouhm.NPCMapLocations" && version == "3.5.2"
            && module.Assembly.Name.Name == "NPCMapLocations"
            && module.Mvid == new Guid("2ebc189a-c32d-4662-b645-373390cd9ff8"))
        {
            return module.GetType("NPCMapLocations.ModEntry")?.Methods
                .FirstOrDefault(m => m.Name == "GetWorldMapPosition" &&
                    m.ReturnType.FullName == "NPCMapLocations.Framework.WorldMapPosition" &&
                    m.Parameters.Count == 4 && m.Parameters[0].ParameterType.MetadataType == MetadataType.String &&
                    m.Parameters[1].ParameterType.MetadataType == MetadataType.Int32 &&
                    m.Parameters[2].ParameterType.MetadataType == MetadataType.Int32 &&
                    m.Parameters[3].ParameterType.FullName == "System.Collections.Generic.HashSet`1<System.String>");
        }

        // MMAP calls Harmony.ReversePatch with a dynamically constructed
        // HarmonyMethod instead of decorating its local stand-in.
        if (modId == "mushymato.MMAP" && module.Assembly.Name.Name == "MiscMapActionsProperties"
            && ((version == "1.15.1" && module.Mvid == new Guid("1234a739-296b-4b6e-a73f-7b86e97d1094"))
             || (version == "1.15.2" && module.Mvid == new Guid("afcb94a4-2ba0-4b40-ad69-6b74d67cdc85"))))
        {
            return module.GetType("MiscMapActionsProperties.Framework.Location.LightRays")?.Methods
                .FirstOrDefault(m => m.Name == "IslandForestLocation_DrawRays_ReversePatch" && m.IsStatic
                    && m.ReturnType.MetadataType == MetadataType.Void && m.Parameters.Count == 2
                    && m.Parameters[0].ParameterType.FullName == "StardewValley.GameLocation"
                    && m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.SpriteBatch");
        }

        return null;
    }

    private static void CollectLocalTargets(ModuleDefinition module, HashSet<MethodDefinition> targets)
    {
        foreach (var type in module.GetTypes())
        {
            ReadLocalTargets(type, module, targets);
            foreach (var method in type.Methods)
            {
                ReadLocalTargets(method, module, targets);
                ReadPatchSites(method, module, targets);
                if (method.IsStatic && method.HasCustomAttributes &&
                    method.CustomAttributes.Any(a => IsHarmony(a, "HarmonyReversePatch")))
                    targets.Add(method);
            }
        }
    }

    private static bool IsHarmony(CustomAttribute a, string name) =>
        a.AttributeType.Name == name && a.AttributeType.Namespace == "HarmonyLib"
        && a.AttributeType.Scope is AssemblyNameReference { Name: "0Harmony", Version.Major: 2 };

    private static void ReadLocalTargets(ICustomAttributeProvider provider, ModuleDefinition module,
        HashSet<MethodDefinition> targets)
    {
        if (!provider.HasCustomAttributes)
            return;
        foreach (var a in provider.CustomAttributes)
        {
            if (!IsHarmony(a, "HarmonyPatch") || a.Constructor.Parameters.Count is < 1 or > 4)
                continue;
            try
            {
                var args = a.ConstructorArguments;
                int index = 0;
                TypeReference? owner;
                if (args[0].Type.FullName == "System.Type")
                    owner = args[index++].Value as TypeReference;
                else if (args.Count == 3 && args[0].Value is string fullName &&
                    args[1].Type.MetadataType == MetadataType.String && args[2].Type.FullName == "HarmonyLib.MethodType")
                {
                    // HarmonyPatch(string typeName, string methodName, MethodType).
                    // Never search loaded assemblies or infer a short class name.
                    owner = LocalType(module, fullName);
                    index++;
                }
                else if (args[0].Type.MetadataType == MetadataType.String)
                    owner = SplitOwner(provider);
                else continue;
                if (owner == null || owner.Scope != module || index >= args.Count
                    || args[index++].Value is not string name || module.GetType(owner.FullName) is not { } type)
                    continue;
                CustomAttributeArgument[]? signature = null, modifiers = null;
                if (index < args.Count)
                {
                    var extra = args[index++];
                    if (extra.Type.FullName == "System.Type[]" && extra.Value is CustomAttributeArgument[] types)
                        signature = types;
                    else if (extra.Type.FullName == "HarmonyLib.MethodType" && extra.Value is int kind && kind is 0 or 1 or 2)
                        name = kind == 1 ? "get_" + name : kind == 2 ? "set_" + name : name;
                    else continue;
                }
                if (index < args.Count)
                {
                    if (signature == null || index+1 != args.Count || args[index].Type.FullName != "HarmonyLib.ArgumentType[]"
                        || args[index].Value is not CustomAttributeArgument[] mods || mods.Length != signature.Length)
                        continue;
                    modifiers = mods;
                }
                // Harmony allows the declaring type, member name and overload
                // signature in separate annotations, in any order. Never pick
                // an overload when more than one signature is in scope.
                if (signature == null && !ReadSplitSignature(provider, out signature, out modifiers))
                    continue;
                var matches = type.Methods.Where(m => m.Name == name && Matches(m, signature, modifiers)).Take(2).ToArray();
                if (matches.Length == 1) targets.Add(matches[0]);
            }
            catch (AssemblyResolutionException) { /* Unresolved enum metadata: leave it to SMAPI. */ }
        }
    }

    private static bool ReadSplitSignature(ICustomAttributeProvider provider,
        out CustomAttributeArgument[]? types, out CustomAttributeArgument[]? variations)
    {
        types = variations = null;
        for (ICustomAttributeProvider? scope = provider; scope != null; scope = (scope as MethodDefinition)?.DeclaringType)
        {
            foreach (var attribute in scope.CustomAttributes)
            {
                if (!IsHarmony(attribute, "HarmonyPatch") || attribute.Constructor.Parameters.Count == 0
                    || attribute.Constructor.Parameters[0].ParameterType.FullName != "System.Type[]")
                    continue;
                var args = attribute.ConstructorArguments;
                if (types != null || args.Count is < 1 or > 2 || args[0].Value is not CustomAttributeArgument[] signature)
                    return false;
                types = signature;
                if (args.Count == 2)
                {
                    if (args[1].Type.FullName != "HarmonyLib.ArgumentType[]"
                        || args[1].Value is not CustomAttributeArgument[] modes || modes.Length != types.Length)
                        return false;
                    variations = modes;
                }
            }
        }
        return true;
    }

    private static TypeReference? SplitOwner(ICustomAttributeProvider provider)
    {
        // [HarmonyPatch(typeof(T))] may live on the enclosing patch class.
        // Don't combine declarations when multiple owners are specified.
        var scope = provider is MethodDefinition method ? method.DeclaringType : provider;
        TypeReference? result = null;
        foreach (var a in scope.CustomAttributes)
        {
            if (!IsHarmony(a, "HarmonyPatch") || a.Constructor.Parameters.Count == 0
                || a.Constructor.Parameters[0].ParameterType.FullName != "System.Type") continue;
            if (result != null || a.Constructor.Parameters.Count != 1) return null;
            result = a.ConstructorArguments[0].Value as TypeReference;
        }
        return result;
    }

    private static bool Matches(MethodDefinition method, CustomAttributeArgument[]? types, CustomAttributeArgument[]? variations)
    {
        if (types == null) return true;
        if (method.Parameters.Count != types.Length) return false;
        for (int i = 0; i < types.Length; i++)
        {
            var actual = method.Parameters[i].ParameterType;
            // Harmony ArgumentType.Normal, Ref, Out. Pointer signatures stay unsupported.
            if (variations != null)
            {
                if (variations[i].Value is not int kind || kind is < 0 or > 2) return false;
                if (kind != 0)
                {
                    if (actual is not ByReferenceType reference) return false;
                    actual = reference.ElementType;
                }
            }
            if (types[i].Value is not TypeReference t || t.FullName != actual.FullName || t.Scope?.Name != actual.Scope?.Name)
                return false;
        }
        return true;
    }

    // Harmony builds replacements at run time, after the Mod DLL has been
    // loaded. Reserve typed entries for the named candidates now. Actual
    // overload resolution, patch priority and installation stay with Harmony.
    private static void ReadPatchSites(MethodDefinition method, ModuleDefinition module, HashSet<MethodDefinition> targets)
    {
        if (!method.HasBody || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal))
            return;
        bool provider = method.CustomAttributes.Any(a => IsHarmony(a, "HarmonyTargetMethod") || IsHarmony(a, "HarmonyTargetMethods"))
            || (method.Name is "TargetMethod" or "TargetMethods" && method.DeclaringType.CustomAttributes.Any(a => IsHarmony(a, "HarmonyPatch")));
        if (provider && method.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName ==
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute") is { } iterator
            && iterator.ConstructorArguments[0].Value is TypeReference state && state.Scope == module
            && module.GetType(state.FullName)?.Methods.FirstOrDefault(m => m.Name == "MoveNext" && m.HasBody) is { } move)
            ReadLookups(move, module, targets, true);
        if (provider || method.Body.Instructions.Any(i => i.Operand is MethodReference
            { DeclaringType.FullName: "HarmonyLib.Harmony", DeclaringType.Scope: AssemblyNameReference
                { Name: "0Harmony", Version.Major: 2 }, Name: "Patch" or "ReversePatch" or "CreateReversePatcher" }))
            ReadLookups(method, module, targets, provider);
    }

    private static TypeDefinition? LocalType(ModuleDefinition module, string name) =>
        name.Contains('.') && name.IndexOfAny([',','[',']',':','/']) < 0
            ? module.GetType(name.Replace('+','/')) : null;

    private static bool AccessToolsCall(Instruction? instruction, out MethodReference call)
    {
        if (instruction?.OpCode == OpCodes.Call && instruction.Operand is MethodReference
            { HasThis: false, DeclaringType.FullName: "HarmonyLib.AccessTools",
              DeclaringType.Scope: AssemblyNameReference { Name: "0Harmony", Version.Major: 2 } } method &&
            method.Parameters.Count > 0 && method.Parameters[0].ParameterType.MetadataType == MetadataType.String)
        {
            call = method;
            return true;
        }
        call = null!;
        return false;
    }

    private static bool Handler(Instruction lookup) =>
        lookup.Next?.OpCode.Code is Code.Stsfld or Code.Stfld ||
        lookup.Next?.Operand is MethodReference { DeclaringType.FullName: "HarmonyLib.HarmonyMethod" }
            or MethodReference { DeclaringType.FullName: "HarmonyLib.Harmony", Name: "ReversePatch" };

    private static void ReadNamedMember(Instruction first, string text, ModuleDefinition module,
        HashSet<MethodDefinition> targets, bool provider)
    {
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length-1 || colon != text.LastIndexOf(':')) return;
        var next = first.Next;
        bool defaults = next?.OpCode == OpCodes.Ldnull && next.Next?.OpCode == OpCodes.Ldnull;
        if (defaults) next = next!.Next?.Next;
        if (!AccessToolsCall(next,out var lookup) || (!provider && Handler(next!)) ||
            LocalType(module,text[..colon]) is not { } type) return;
        string name = text[(colon+1)..];
        if (defaults && lookup.Name is ("Method" or "DeclaredMethod"))
        {
            if (lookup.Parameters.Count != 3 || lookup.Parameters[1].ParameterType.FullName != "System.Type[]" ||
                lookup.Parameters[2].ParameterType.FullName != "System.Type[]") return;
        }
        else if (defaults || lookup.Parameters.Count != 1) return;
        else if (lookup.Name is "PropertyGetter" or "DeclaredPropertyGetter") name = "get_" + name;
        else if (lookup.Name is "PropertySetter" or "DeclaredPropertySetter") name = "set_" + name;
        else return;
        var matches = type.Methods.Where(m => m.Name == name).Take(2).ToArray();
        if (matches.Length == 1) targets.Add(matches[0]);
    }

    private static void ReadLookups(MethodDefinition site, ModuleDefinition module, HashSet<MethodDefinition> targets, bool provider)
    {
        foreach (var first in site.Body.Instructions)
        {
            // Match typeof(LocalType), "Member", [parameter types]. No assembly
            // resolution, execution of selectors or analysis across branches.
            TypeDefinition? type;
            if (first.OpCode == OpCodes.Ldstr && first.Operand is string text)
            {
                if (!AccessToolsCall(first.Next,out var call) || call.Name != "TypeByName" || call.Parameters.Count != 1)
                {
                    ReadNamedMember(first,text,module,targets,provider);
                    continue;
                }
                type = LocalType(module,text);
            }
            else if (first.OpCode == OpCodes.Ldtoken && first.Operand is TypeReference owner && owner.Scope == module
                && first.Next?.Operand is MethodReference { Name: "GetTypeFromHandle", DeclaringType.FullName: "System.Type" })
                type = module.GetType(owner.FullName);
            else continue;
            if (type == null || first.Next?.Next is not { } member) continue;
            // A TargetMethods iterator often loops through a short array of
            // member names. Bound variable lookups to names in this selector.
            string? name = member.OpCode == OpCodes.Ldstr ? member.Operand as string : null;
            if (name == null && (!provider || member.OpCode.Code is not
                (Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3)))
                continue;
            int remaining = 48;
            for (var cursor = member.Next; cursor != null && remaining-- > 0; cursor = cursor.Next)
            {
                if (cursor.OpCode.Code is Code.Nop or Code.Ldnull or Code.Dup or Code.Ldtoken or Code.Newarr
                    or Code.Stelem_Ref or Code.Ldsfld or Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1
                    or Code.Ldloc_2 or Code.Ldloc_3 || cursor.OpCode.Name.StartsWith("ldc.i4", StringComparison.Ordinal))
                    continue;
                if (cursor.OpCode.Code is not (Code.Call or Code.Callvirt) || cursor.Operand is not MethodReference lookup)
                    break;
                if (lookup is { DeclaringType.FullName: "System.Type", Name: "GetTypeFromHandle" }
                    or { DeclaringType.FullName: "System.Array", Name: "Empty" }) continue;
                string prefix = "";
                if (lookup.DeclaringType.FullName == "HarmonyLib.AccessTools"
                    && lookup.DeclaringType.Scope is AssemblyNameReference { Name: "0Harmony", Version.Major: 2 }
                    && lookup.Parameters.Count >= 2 && lookup.Parameters[0].ParameterType.FullName == "System.Type"
                    && lookup.Parameters[1].ParameterType.MetadataType == MetadataType.String)
                {
                    if (lookup.Name is "PropertyGetter" or "DeclaredPropertyGetter") prefix = "get_";
                    else if (lookup.Name is "PropertySetter" or "DeclaredPropertySetter") prefix = "set_";
                    else if (lookup.Name is not ("Method" or "DeclaredMethod")) break;
                }
                else if (lookup is not { DeclaringType.FullName: "System.Type", Name: "GetMethod", HasThis: true })
                    break;
                // Looking up a prefix/postfix in the same installer is common.
                // Its MethodInfo goes into a HarmonyMethod, not the original slot.
                // ReversePatch's final argument is a transpiler, also not a target.
                if (!provider && Handler(cursor))
                    break;
                var names = name != null ? [prefix + name] : site.Body.Instructions
                    .Where(i => i.OpCode == OpCodes.Ldstr).Select(i => prefix + (string)i.Operand)
                    .Distinct(StringComparer.Ordinal).Take(33).ToArray();
                if (names.Length <= 32)
                    foreach (var candidate in type.Methods)
                        if (names.Contains(candidate.Name)) targets.Add(candidate);
                break;
            }
        }
    }

    private static bool Eligible(MethodDefinition method, bool constructorPostfix)
    {
        if (!method.HasBody || (method.IsConstructor && !constructorPostfix) || method.HasGenericParameters || method.IsAbstract
            || method.IsPInvokeImpl || (method.IsSpecialName && !constructorPostfix && !method.IsGetter && !method.IsSetter)
            || method.CallingConvention != MethodCallingConvention.Default
            || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal)
            || method.ReturnType.IsByReference || !SafeType(method.ReturnType)
            || method.Parameters.Any(p => !SafeType(p.ParameterType))
            || method.CustomAttributes.Any(a => a.AttributeType.FullName == Mapping))
            return false;

        for (var owner = method.DeclaringType; owner != null; owner = owner.DeclaringType)
            if (owner.HasGenericParameters || owner.IsInterface || owner.IsValueType)
                return false;
        string token = method.MetadataToken.ToInt32().ToString("x8");
        return !method.DeclaringType.Methods.Any(m => m.Name == "__StarDuo_Original_" + token)
            && !method.DeclaringType.Fields.Any(f => f.Name == "__StarDuo_Detour_" + token)
            && !method.DeclaringType.NestedTypes.Any(t => t.Name == "__StarDuo_Delegate_" + token);
    }

    private static bool SafeType(TypeReference type)
    {
        if (type is ByReferenceType byReference)
            type = byReference.ElementType;
        return !type.ContainsGenericParameter && type.MetadataType is not
            (MetadataType.Pointer or MetadataType.FunctionPointer or MetadataType.TypedByReference)
            && type.FullName is not ("System.IntPtr&" or "System.TypedReference")
            && !type.FullName.StartsWith("System.Span`1", StringComparison.Ordinal)
            && !type.FullName.StartsWith("System.ReadOnlySpan`1", StringComparison.Ordinal);
    }
}


public static class HostedModTab
{
    public static string Label(string original) =>
        AppContext.GetData("StarDuo.ModTabLabel") is Func<string,string> adapt ? adapt(original) : original;
}
