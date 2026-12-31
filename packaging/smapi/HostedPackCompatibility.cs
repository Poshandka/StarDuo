using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using Code = Mono.Cecil.Cil.Code;
using StardewValley;

namespace StardewModdingAPI.Framework.ModLoading;

// Called only by the iOS loader, before Harmony discovers the Mod's patches.
// Require both an exact build and the expected shape. Never change Mod files.
public static class HostedPackCompatibility
{
    internal static bool Prepare(string id, string? version, ModuleDefinition m)
    {
        switch (id, version)
        {
            case ("mushymato.DISCO", "1.1.2") when m.Mvid == new Guid("3ee0926a-4eb2-45bf-b80a-e7d4402ea154"):
                return PrepareSpriteFields(m);
            case ("Spiderbuttons.BETAS", "3.6.0") when m.Assembly.Name.Name == "BETAS":
                return PrepareMonster(m) | PrepareTriggerFields(m);
            case ("Spiderbuttons.BETAS", "3.5.2") when m.Mvid == new Guid("957f0c34-2b81-4907-a05c-dd73f076c4fc"):
                return PrepareMonster(m);
            case ("Juppa.VampireSebbyCode", "1.0.4") when m.Mvid == new Guid("5673d31a-f00b-419d-9644-d8d2c255e800"):
                return PrepareDialogue(m);
            case ("Pathoschild.ContentPatcher", "2.9.1") when m.Mvid == new Guid("d26326d5-5063-4482-a4b9-474ca1d7f1b1"):
                return PrepareInteriors(m);
            case ("shekurika.EventLookup", "0.2.9") when m.Mvid == new Guid("8a0ed5db-ffa9-49f9-88ad-375626ec1ff6"):
                return PrepareEventIndex(m);
            case ("mizzion.onesprinkleronescarecrow", "2.2.0") when m.Mvid == new Guid("157aff36-4feb-4328-a0b2-6051ab2b8ff0"):
                return PrepareScarecrow(m);
            case ("ofts.jojaExp", "1.1.0") when m.Mvid == new Guid("739b738f-dd44-4b66-820f-100bf8b5b93a"):
                return PrepareShopSort(m);
            default:
                return false;
        }
    }

    private static MethodReference Helper(ModuleDefinition m, string name)
        => m.ImportReference(typeof(HostedPackCompatibility).GetMethod(name)!);

    // A pack which requests BigCraftables before this mod registers its
    // editor can leave the game's static table behind the SMAPI content view.
    private static bool PrepareScarecrow(ModuleDefinition module)
    {
        var entry = module.GetType("OneSprinklerOneScarecrow.ModEntry");
        if (entry?.BaseType?.FullName != "StardewModdingAPI.Mod") return false;
        var method = entry.Methods.SingleOrDefault(m => m.Name == "OnSaveLoaded" && m.HasBody
            && !m.IsStatic && m.Parameters.Count == 2
            && m.Parameters[1].ParameterType.FullName == "StardewModdingAPI.Events.SaveLoadedEventArgs");
        if (method == null) return false;
        var instructions = method.Body.Instructions;
        if (instructions.Count != 5 || instructions[0].OpCode != OpCodes.Ldarg_0 ||
            instructions[1].Operand is not MethodReference { Name: "AddRecipes" } ||
            instructions[2].OpCode != OpCodes.Ldarg_0 ||
            instructions[3].Operand is not MethodReference { Name: "FixLegacyItems" } ||
            instructions[4].OpCode != OpCodes.Ret) return false;
        var il = method.Body.GetILProcessor();
        var first = instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Call, Helper(module, nameof(RefreshScarecrow))));
        return true;
    }

    public static void RefreshScarecrow(IMod mod)
    {
        const string id = "Mizzion.HaxorScarecrow", name = "Data/BigCraftables";
        var current = Game1.bigCraftableData;
        if (current == null || current.ContainsKey(id)) return;
        var content = mod.Helper.GameContent;
        var resolved = content.Load<Dictionary<string, StardewValley.GameData.BigCraftables.BigCraftableData>>(name);
        // Let SMAPI replay every editor in its original order. Never insert
        // an item which another mod intentionally removed, or reset all data.
        if (resolved.ContainsKey(id) && !current.ContainsKey(id))
            content.InvalidateCache(name);
    }

    // On hybrid globalization, IgnoreSymbols throws inside Array.Sort. Only
    // redirect this comparison of two display names, never the shop loader.
    private static bool PrepareShopSort(ModuleDefinition module)
    {
        var comparator = module.GetType("JojaExpress.LoadingManager/<>c")?.Methods
            .SingleOrDefault(m => m.Name == "<fillShops>b__9_0" && m.HasBody && m.Parameters.Count == 2);
        var compare = comparator?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call
            && i.Operand is MethodReference { FullName: "System.Int32 System.String::Compare(System.String,System.String,System.Globalization.CultureInfo,System.Globalization.CompareOptions)" });
        if (compare == null || compare.Previous?.OpCode != OpCodes.Ldc_I4_4 || compare.Next?.OpCode != OpCodes.Ret)
            return false;
        compare.Operand = Helper(module, nameof(CompareShopNames));
        return true;
    }

    public static int CompareShopNames(string? first, string? second, CultureInfo locale, CompareOptions options)
    {
        if (options != CompareOptions.IgnoreSymbols || ShopSort.NativeSymbols)
            return string.Compare(first, second, locale, options);
        return string.Compare(ShopSort.WithoutSymbols(first), ShopSort.WithoutSymbols(second), locale, CompareOptions.None);
    }

    internal static class ShopSort
    {
        // Probe once. Do not throw per comparison or cache localized Mod strings across reloads.
        internal static readonly bool NativeSymbols = SupportsSymbols();

        private static bool SupportsSymbols()
        {
            try { return string.Compare("x-y", "xy", CultureInfo.CurrentCulture, CompareOptions.IgnoreSymbols) == 0; }
            catch (PlatformNotSupportedException) { return false; }
        }

        internal static string? WithoutSymbols(string? value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            StringBuilder? result = null;
            int start = 0, index = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                if (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune) || Rune.IsSeparator(rune))
                {
                    result ??= new StringBuilder(value.Length);
                    result.Append(value, start, index - start);
                    start = index + rune.Utf16SequenceLength;
                }
                index += rune.Utf16SequenceLength;
            }
            return result == null ? value : result.Append(value, start, value.Length - start).ToString();
        }
    }

    // Associate each accessor with its declaring type instead of the anonymous
    // dynamic module. Keep the original delegate, field lookup and emitted IL.
    private static bool PrepareSpriteFields(ModuleDefinition m)
    {
        var type = m.GetType("DynamicItemSpriteCompositor.Framework.DynamicMethods");
        if (type == null) return false;
        var sites = new List<(MethodDefinition method, Instruction ctor)>();
        foreach (string name in new[] { "MakeFieldGetter", "MakeFieldSetter" })
        {
            var method = type.Methods.SingleOrDefault(x => x.Name == name && x.IsStatic && x.HasBody
                && x.GenericParameters.Count == 2 && x.Parameters.Count == 2);
            var ctor = method?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Newobj &&
                i.Operand is MethodReference { FullName: "System.Void System.Reflection.Emit.DynamicMethod::.ctor(System.String,System.Type,System.Type[])" });
            if (method == null || ctor == null || !method.Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: "DeclaredField", DeclaringType.FullName: "HarmonyLib.AccessTools" })) return false;
            sites.Add((method, ctor));
        }
        var owned = m.ImportReference(typeof(System.Reflection.Emit.DynamicMethod).GetConstructor(
            new[] { typeof(string), typeof(Type), typeof(Type[]), typeof(Type) })!);
        foreach (var (method, ctor) in sites)
        {
            var il = method.Body.GetILProcessor();
            il.InsertBefore(ctor, il.Create(OpCodes.Ldtoken, method.GenericParameters[0]));
            il.InsertBefore(ctor, il.Create(OpCodes.Call, m.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!)));
            ctor.Operand = owned;
        }
        return true;
    }

    // The author built against publicized SMAPI and Content Patcher. Even
    // public methods on internal types can fail access checks on Mono.
    // Only adapt the original reads/calls. Leave BETAS permission checks,
    // event registration, action arguments and branch targets in place.
    private static bool PrepareTriggerFields(ModuleDefinition m)
    {
        if (m.GetType("BETAS.BETAS")?.BaseType?.FullName != "StardewModdingAPI.Mod") return false;
        const string smapi = "StardewModdingAPI.";
        const string framework = smapi + "Framework.";
        const string metadata = framework + "IModMetadata";
        const string registry = framework + "ModRegistry";
        const string core = framework + "SCore";
        bool changed = false;
        foreach (var type in m.GetTypes().Where(t => t.FullName.StartsWith("BETAS.", StringComparison.Ordinal)))
        foreach (var method in type.Methods.Where(x => x.HasBody))
        {
            bool expanded = false;
            foreach (var site in method.Body.Instructions.ToArray())
            {
                if (site.Operand is not MemberReference target) continue;
                if (site.OpCode == OpCodes.Ldfld && target.FullName == registry + " " + core + "::ModRegistry" &&
                    type.FullName == "BETAS.BETAS" && method.Name == "Entry" && site.Previous?.OpCode == OpCodes.Call &&
                    site.Previous.Operand is MethodReference getter && getter.FullName == core + " " + core + "::get_Instance()")
                {
                    site.Previous.Operand = Helper(m, nameof(ReadRegistry));
                    site.OpCode = OpCodes.Castclass;
                    site.Operand = ((FieldReference)target).FieldType;
                    changed = true;
                    continue;
                }

                // The three platform checks select desktop vs Android code.
                // Preserve the platform value from the current SMAPI build.
                if (site.OpCode == OpCodes.Call &&
                    target.FullName == smapi + "Toolkit.Utilities.Platform " + smapi + "Constants::get_Platform()" &&
                    type.FullName is "BETAS.Triggers.ForgeUsed" or "BETAS.Triggers.ItemSold" &&
                    method.Name is "TargetMethods" or "Transpiler" && site.Next?.OpCode.Code is Code.Brtrue or Code.Brtrue_S)
                {
                    site.Operand = Helper(m, nameof(ReadPlatform));
                    changed = true;
                    continue;
                }
                if (site.OpCode != OpCodes.Ldfld && site.OpCode != OpCodes.Callvirt && site.OpCode != OpCodes.Call) continue;
                string? helper = target.FullName switch
                {
                    metadata + " " + registry + "::Get(System.String)" => nameof(FindMetadata),
                    "System.Collections.Generic.IEnumerable`1<" + metadata + "> " + registry + "::GetAll(System.Boolean,System.Boolean)" => nameof(AllMetadata),
                    smapi + "IMod " + metadata + "::get_Mod()" => nameof(ReadMod),
                    smapi + "IContentPack " + metadata + "::get_ContentPack()" => nameof(ReadPack),
                    smapi + "IMonitor " + metadata + "::get_Monitor()" => nameof(ReadMonitor),
                    smapi + "Toolkit.Serialization.JsonHelper " + framework + "ModHelpers.DataHelper::JsonHelper"
                        when type.FullName == "BETAS.AdvancedPermissions.GlobalModData" => nameof(ReadJsonHelper),
                    "ContentPatcher.Framework.Commands.CommandHandler ContentPatcher.ModEntry::CommandHandler"
                        when type.FullName == "BETAS.TriggerActions.PatchUpdate" => nameof(ReadCommands),
                    "System.Boolean Pathoschild.Stardew.Common.Commands.GenericCommandHandler::Handle(System.String[])"
                        when type.FullName == "BETAS.TriggerActions.PatchUpdate" => nameof(HandleCommand),
                    _ => null
                };
                if (helper == null) continue;
                var call = Helper(m, helper);
                site.OpCode = OpCodes.Call;
                site.Operand = call;
                if (call.ReturnType.MetadataType == MetadataType.Object)
                {
                    if (!expanded) method.Body.SimplifyMacros();
                    expanded = true;
                    var result = target is FieldReference field ? field.FieldType : ((MethodReference)target).ReturnType;
                    method.Body.GetILProcessor().InsertAfter(site, Instruction.Create(OpCodes.Castclass, result));
                }
                changed = true;
            }
            if (expanded) method.Body.OptimizeMacros();
        }
        return changed;
    }

    private const System.Reflection.BindingFlags StaticProperties = System.Reflection.BindingFlags.Public |
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
    private static object? Field(object instance, string name) => instance.GetType().GetField(name,
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public |
        System.Reflection.BindingFlags.Instance)!.GetValue(instance);
    public static int ReadPlatform() => Convert.ToInt32(typeof(Constants).GetProperty("Platform", StaticProperties)!
        .GetValue(null), CultureInfo.InvariantCulture);
    public static object? ReadRegistry()
    {
        var core = typeof(Mod).Assembly.GetType("StardewModdingAPI.Framework.SCore", throwOnError: true)!;
        return Field(core.GetProperty("Instance", StaticProperties)!.GetValue(null)!, "ModRegistry");
    }
    public static object? FindMetadata(object registry, string id) =>
        registry.GetType().GetMethod("Get", new[] { typeof(string) })!.Invoke(registry, new object[] { id });
    public static object? AllMetadata(object registry, bool first, bool second) =>
        registry.GetType().GetMethod("GetAll", new[] { typeof(bool), typeof(bool) })!.Invoke(registry, new object[] { first, second });
    private static object? Metadata(object mod, string name) => typeof(Mod).Assembly
        .GetType("StardewModdingAPI.Framework.IModMetadata", throwOnError: true)!.GetProperty(name)!.GetValue(mod);
    public static object? ReadMod(object mod) => Metadata(mod, "Mod");
    public static object? ReadPack(object mod) => Metadata(mod, "ContentPack");
    public static object? ReadMonitor(object mod) => Metadata(mod, "Monitor");
    public static object? ReadJsonHelper(object data) => Field(data, "JsonHelper");
    public static object? ReadCommands(object patcher) => Field(patcher, "CommandHandler");
    public static bool HandleCommand(object handler, string[] args) => (bool)handler.GetType()
        .GetMethod("Handle", new[] { typeof(string[]) })!.Invoke(handler, new object[] { args })!;

    private static bool PrepareMonster(ModuleDefinition m)
    {
        var body = m.GetType("BETAS.Triggers.MonsterKilled")?.Methods
            .SingleOrDefault(v => v.Name == "Transpiler" && v.HasBody)?.Body;
        if (body == null) return false;
        var insert = body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt
            && i.Operand is MethodReference { Name: "Insert", DeclaringType.FullName: "HarmonyLib.CodeMatcher" } method
            && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "HarmonyLib.CodeInstruction[]");
        if (insert == null || !body.Instructions.Any(i => i.Operand is MethodReference { Name: "SetOpcodeAndAdvance" }))
            return false;
        insert.OpCode = OpCodes.Call;
        insert.Operand = Helper(m, nameof(AppendDeathTrigger));
        return true;
    }

    // Harmony 2.4 rejects Insert at Count. BETAS has already changed the last
    // return to ldarg.1. Keep its labels, earlier exits and the author's call.
    public static CodeMatcher AppendDeathTrigger(CodeMatcher matcher, CodeInstruction[] tail)
    {
        var code = matcher.Instructions();
        if (matcher.Pos != code.Count || code.Count == 0 || code[^1].opcode != System.Reflection.Emit.OpCodes.Ldarg_1
            || tail.Length != 5 || tail[3].operand is not System.Reflection.MethodInfo { Name: "Trigger",
                DeclaringType.FullName: "BETAS.Triggers.MonsterKilled" } || tail[4].opcode != System.Reflection.Emit.OpCodes.Ret)
            return matcher.Insert(tail);
        code.AddRange(tail);
        return matcher;
    }

    private static bool PrepareDialogue(ModuleDefinition m)
    {
        var t = m.GetType("ModEntry")?.NestedTypes.SingleOrDefault(v => v.Name == "Patch_Dialogue_Constructors");
        var targets = t?.Methods.SingleOrDefault(v => v.Name == "TargetMethods" && v.IsStatic && v.HasBody);
        if (targets == null || !targets.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "GetDeclaredConstructors" }))
            return false;
        var body = new MethodBody(targets);
        var il = body.GetILProcessor();
        il.Emit(OpCodes.Call, Helper(m, nameof(DialogueTargets)));
        il.Emit(OpCodes.Ret);
        targets.Body = body;
        return true;
    }

    public static IEnumerable<System.Reflection.MethodBase> DialogueTargets()
    {
        var site = AccessTools.DeclaredMethod(typeof(Dialogue), "StarDuoDialogueKey",
            [typeof(NPC), typeof(string), typeof(string)]);
        if (site == null) throw new MissingMethodException("Rebuild the local game adapter to enable Vampire Sebby dialogue.");
        return [site];
    }

    // The four distributed WAVs have uppercase extensions. Use an exact
    // sibling only, without scanning arbitrary directories or altering cues
    // owned by other packs.
    internal static void RepairSounds(string root, object data)
    {
        if (data is not IDictionary<string, StardewValley.GameData.AudioCueData> cues
            || !Path.IsPathFullyQualified(root)) return;
        // Cue IDs are namespaced by Content Patcher and do not always
        // match the filename. Never normalize arbitrary paths or other packs.
        foreach (var (id, file) in new[]
        {
            ("blood_drip", "blood_drip"), ("Juppa.VampireSebby_ColorMeBlue", "ColorMeBlue"),
            ("Juppa.VampireSebby_cloth", "clothes"), ("Juppa.VampireSebby_fruitbat", "fruitbat")
        })
        {
            if (!cues.TryGetValue(id, out var cue) || cue.Id != id || cue.FilePaths is not [string path]
                || !string.Equals(Path.Combine(root, "assets", "Sound", file + ".wav"), path, StringComparison.Ordinal)
                || File.Exists(path)) continue;
            var actual = Path.ChangeExtension(path, "WAV");
            if (File.Exists(actual)) cue.FilePaths[0] = actual;
        }
    }

    // Only resolve a pair of existing, validated, exclusive loaders. Keep the
    // other pack's edits, all later map editors and normal conflict reporting.
    public static int InteriorChoice(IAssetName asset, IContentPack first, IContentPack next, int count)
    {
        if (count != 2) return 0;
        var a = first.Manifest;
        var b = next.Manifest;
        static bool Match(IManifest m, string id, string version)
            => m.UniqueID == id && m.Version.ToString() == version;
        int Prefer(string wanted, string version, string other, string otherVersion)
        {
            if (Match(a, wanted, version) && Match(b, other, otherVersion)) return -1;
            if (Match(b, wanted, version) && Match(a, other, otherVersion)) return 1;
            return 0;
        }
        if (asset.IsEquivalentTo("Maps/JoshHouse"))
            return Prefer("IoPT.Alex", "1.0.0", "FlashShifter.StardewValleyExpandedCP", "1.15.11");
        if (asset.IsEquivalentTo("Maps/Trailer"))
            return Prefer("IoPT.Pam", "2.0.0", "FlashShifter.StardewValleyExpandedCP", "1.15.11");
        if (asset.IsEquivalentTo("Maps/FarmHouse"))
            return Prefer("DustBeauty.SeasonalGardenFarmhouse.v2", "1.6.0", "delloti.CozyFarmHouse", "0.8.0");
        return HostedSpritePair.Choose(asset.Name, a.UniqueID, a.Version.ToString(),
            b.UniqueID, b.Version.ToString(), count);
    }

    private static readonly string? Kitchen = Environment.GetEnvironmentVariable("DM_KITCHEN_STYLE");

    public static int KitchenPriority(int priority, object current, object? preferred) =>
        preferred != null && ReferenceEquals(preferred, current)
            ? Math.Max(priority, (int)StardewModdingAPI.Events.AssetEditPriority.Late + 1) : priority;

    public static object? SelectKitchen(object groups, IAssetName name)
    {
        if (!HostedKitchenOrder.Supported(Kitchen)
            || !(name.IsEquivalentTo("Maps/farmhouse_tiles") || name.IsEquivalentTo("farmhouse_tiles"))) return null;
        return HostedKitchenOrder.Select((System.Collections.IList)groups, Kitchen!, Describe);
    }

    private static (string style, int slot) Describe(object patch)
    {
        var type = patch.GetType();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        if (type.FullName != "ContentPatcher.Framework.Patches.EditImagePatch"
            || type.GetProperty("ContentPack", flags)?.GetValue(patch) is not IContentPack owner) return default;
        var id = owner.Manifest;
        string? style = HostedKitchenOrder.Style(id.UniqueID, id.Version.ToString());
        if (style == null || type.GetField("ToArea", flags)?.GetValue(patch) is not { } area) return default;
        object?[] args = [null, null];
        if (area.GetType().GetMethod("TryGetRectangle", flags)?.Invoke(area, args) is not true
            || args[0] is not Microsoft.Xna.Framework.Rectangle r) return default;
        return (style, HostedKitchenOrder.Slot(r.X, r.Y, r.Width, r.Height));
    }

    private static bool PrepareInteriors(ModuleDefinition m)
    {
        var body = m.GetType("ContentPatcher.Framework.PatchManager")?.Methods
            .SingleOrDefault(v => v.Name == "ApplyPatchesToAsset" && v.HasBody && v.Parameters.Count == 3)?.Body;
        if (body == null || body.Instructions.Any(i => i.Operand is MethodReference { Name: nameof(InteriorChoice) })) return false;
        Instruction? At(int offset) => body.Instructions.SingleOrDefault(i => i.Offset == offset);
        if (At(0x153) is not { OpCode.Code: Code.Brfalse, Operand: Instruction take } || take.Offset != 0x40c
            || At(0x158) is not { OpCode.Code: Code.Nop } conflict
            || At(0x414) is not { OpCode.Code: Code.Ldloc_2 } keep
            || At(0x10)?.Operand is not MethodReference { Name: "get_NameWithoutLocale" } name
            || At(0x44a)?.Operand is not FieldReference { Name: "loader" } loader
            || At(0x44f)?.Operand is not MethodReference { Name: "get_ContentPack" } pack
            || At(0x40d)?.OpCode != OpCodes.Ldloc_3) return false;
        // CP groups editors by owner before handing each group to SMAPI. Move only
        // the chosen, active kitchen rectangles. Leave unrelated edits in their groups.
        if (At(0x477)?.Operand is MethodReference { Name: "SortAndGroupEditPatches" }
            && At(0x47c)?.Operand is VariableDefinition groups && groups.Index == 21
            && At(0x47e) is { OpCode.Code: Code.Nop } sorted
            && At(0x4a5)?.Operand is VariableDefinition current && current.Index == 23
            && At(0x4cb)?.Operand is MethodReference { Name: "get_Priority", ReturnType.MetadataType: MetadataType.Int32 }
            && At(0x4d0) is { OpCode.Code: Code.Ldloc_S } afterPriority)
        {
            var preferred = new VariableDefinition(m.TypeSystem.Object);
            body.Variables.Add(preferred);
            var edit = body.GetILProcessor();
            edit.InsertBefore(sorted, edit.Create(OpCodes.Ldloc, groups));
            edit.InsertBefore(sorted, edit.Create(OpCodes.Ldarg_1));
            edit.InsertBefore(sorted, edit.Create(OpCodes.Callvirt, name));
            edit.InsertBefore(sorted, edit.Create(OpCodes.Call, Helper(m, nameof(SelectKitchen))));
            edit.InsertBefore(sorted, edit.Create(OpCodes.Stloc, preferred));
            edit.InsertBefore(afterPriority, edit.Create(OpCodes.Ldloc_S, current));
            edit.InsertBefore(afterPriority, edit.Create(OpCodes.Ldloc, preferred));
            edit.InsertBefore(afterPriority, edit.Create(OpCodes.Call, Helper(m, nameof(KitchenPriority))));
        }
        var choice = new VariableDefinition(m.TypeSystem.Int32);
        body.Variables.Add(choice);
        var il = body.GetILProcessor();
        void Add(Instruction i) => il.InsertBefore(conflict, i);
        Add(il.Create(OpCodes.Ldarg_1));
        Add(il.Create(OpCodes.Callvirt, name));
        Add(il.Create(OpCodes.Ldloc_0));
        Add(il.Create(OpCodes.Ldfld, loader));
        Add(il.Create(OpCodes.Callvirt, pack));
        Add(il.Create(OpCodes.Ldloc_3));
        Add(il.Create(OpCodes.Callvirt, pack));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Ldlen));
        Add(il.Create(OpCodes.Conv_I4));
        Add(il.Create(OpCodes.Call, Helper(m, nameof(InteriorChoice))));
        Add(il.Create(OpCodes.Stloc, choice));
        Add(il.Create(OpCodes.Ldloc, choice));
        Add(il.Create(OpCodes.Ldc_I4_0));
        Add(il.Create(OpCodes.Blt, keep));
        Add(il.Create(OpCodes.Ldloc, choice));
        Add(il.Create(OpCodes.Brtrue, take));
        return true;
    }
    // 0.2.9 eagerly indexes every location on SaveLoaded, DayStarted and
    // tick six. Preserve the initial build and Caroline handling. Debounce
    // subsequent rebuilds until an actual reader needs the new data.
    private static bool PrepareEventIndex(ModuleDefinition m)
    {
        var entry = m.GetType("EventTable.ModEntry");
        var index = m.GetType("EventTable.EventManager");
        if (entry == null || index == null || index.Fields.Any(f => f.Name == "StarDuoPending")) return false;
        var populate = index.Methods.SingleOrDefault(v => v.Name == "populate" && v.IsStatic && !v.HasParameters);
        var reset = index.Methods.SingleOrDefault(v => v.Name == "Reset" && v.IsStatic && v.HasBody);
        var readers = index.Methods.Where(v => v.HasBody && v.Name is "GetEventsByName" or "GetEventById" or "AvailableEvents").ToArray();
        if (populate == null || reset == null || readers.Length != 3) return false;
        var sites = entry.Methods.Where(v => v.HasBody && v.Name is "OnDayStarted" or "OnUpdateTicked")
            .SelectMany(v => v.Body.Instructions).Where(i => i.OpCode == OpCodes.Call && i.Operand == populate).ToArray();
        if (sites.Length != 2) return false;

        var pending = new FieldDefinition("StarDuoPending", FieldAttributes.Static | FieldAttributes.Private, m.TypeSystem.Boolean);
        index.Fields.Add(pending);
        var invalidate = new MethodDefinition("StarDuoInvalidate", MethodAttributes.Static | MethodAttributes.Assembly, m.TypeSystem.Void);
        index.Methods.Add(invalidate);
        var mark = invalidate.Body.GetILProcessor();
        mark.Emit(OpCodes.Ldc_I4_1);
        mark.Emit(OpCodes.Stsfld, pending);
        mark.Emit(OpCodes.Ret);
        foreach (var site in sites) site.Operand = invalidate;

        // Reset runs at the start of populate and on return to title. Clear
        // before reading to avoid recursive rebuilding in event callbacks.
        var clear = reset.Body.GetILProcessor();
        var start = reset.Body.Instructions[0];
        clear.InsertBefore(start, clear.Create(OpCodes.Ldc_I4_0));
        clear.InsertBefore(start, clear.Create(OpCodes.Stsfld, pending));
        foreach (var read in readers)
        {
            var il = read.Body.GetILProcessor();
            var first = read.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldsfld, pending));
            il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
            il.InsertBefore(first, il.Create(OpCodes.Call, populate));
        }

        // 0.2.9 traces every requested asset, even those it never handles.
        // Bypass only its diagnostic string for unrelated names.
        var handler = entry.Methods.Single(v => v.Name == "OnAssetRequested");
        var trace = handler.Body.Instructions.SingleOrDefault(i => i.Offset == 0x30
            && i.Operand is MethodReference { Name: "Log", DeclaringType.Name: "IMonitor" });
        if (trace?.Next is { OpCode.Code: Code.Ldarg_2 })
        {
            var il = handler.Body.GetILProcessor();
            var first = handler.Body.Instructions[0];
            foreach (var name in new[] { "ButtonsPath", "StatusCoverPath", "BlocklistPath" })
            {
                var field = entry.Fields.Single(v => v.Name == name);
                il.InsertBefore(first, il.Create(OpCodes.Ldarg_2));
                il.InsertBefore(first, il.Create(OpCodes.Ldsfld, field));
                il.InsertBefore(first, il.Create(OpCodes.Call, Helper(m, nameof(IsOwnAsset))));
                il.InsertBefore(first, il.Create(OpCodes.Brtrue, first));
            }
            il.InsertBefore(first, il.Create(OpCodes.Ret));
        }
        return true;
    }

    public static bool IsOwnAsset(StardewModdingAPI.Events.AssetRequestedEventArgs e, string name)
        => e.NameWithoutLocale.IsEquivalentTo(name);
}
