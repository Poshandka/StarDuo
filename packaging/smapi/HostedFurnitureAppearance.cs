using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Objects;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Let a hand-held AT paint bucket choose between FF's own artwork for a single item.</summary>
public static partial class HostedFurnitureAppearance
{
    private const string Key = "Starduo.FurnitureAppearance";
    private const string TypeName = "FurnitureFramework.Data.FType.FType";
    private static MethodInfo? lookup;
    private static FieldInfo? variants;
    private static bool bucketReady;

    // Both adapters run on SMAPI's in-memory modules. An unrecognised build keeps its own behaviour.
    internal static bool PrepareBucket(ModuleDefinition image)
    {
        if (image.Mvid != new Guid("b033af9b-044e-47b1-9eab-b2e0fdc8b957")
            && image.Mvid != new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522")) return false;
        var tools = image.GetType("AlternativeTextures.Framework.Patches.Tools.ToolPatch");
        var use = tools?.Methods.SingleOrDefault(m => m.Name == "UsePaintBucket" && m.IsStatic && m.HasBody
            && m.ReturnType.MetadataType == MetadataType.Boolean && m.Parameters.Select(p => p.ParameterType.FullName)
                .SequenceEqual(new[] { "StardewValley.GameLocation", "System.Int32", "System.Int32", "StardewValley.Farmer", "System.Boolean" }));
        var cancel = tools?.Methods.SingleOrDefault(m => m.Name == "CancelUsing" && m.IsStatic && m.HasBody
            && m.ReturnType.MetadataType == MetadataType.Boolean && m.Parameters.Count == 1
            && m.Parameters[0].ParameterType.FullName == "StardewValley.Farmer");
        if (use == null || cancel == null || Calls(use, nameof(TryPaint))) return false;
        // AT otherwise resolves the desk's hidden slot container as the target.
        var start = use.Body.Instructions.First();
        Prefix(use, Instruction.Create(OpCodes.Ldarg, use.Parameters[4]), Instruction.Create(OpCodes.Brtrue, start),
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_2),
            Instruction.Create(OpCodes.Ldarg_3), Hook(image, nameof(TryPaint)), Instruction.Create(OpCodes.Brfalse, start),
            Instruction.Create(OpCodes.Ldarg_3), Instruction.Create(OpCodes.Call, cancel), Instruction.Create(OpCodes.Ret));
        PreparePaintTools(image);
        PrepareSingleSplit(image);
        PreparePackAliases(image);
        PrepareTextureLookup(image);
        bucketReady = true;
        return true;
    }

    // 8.1.1. In this build GetId() reads the auto-property TextureId, and
    // GetSpecificTextureModel checks the installed ID set before First(...).
    // Keep the gate, patch order and all sprite updates.
    private static void PrepareTextureLookup(ModuleDefinition image)
    {
        if (image.Mvid != new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522")) return;
        var model = image.GetType("AlternativeTextures.Framework.Models.AlternativeTextureModel");
        var setter = model?.Properties.SingleOrDefault(p => p.Name == "TextureId")?.SetMethod;
        var method = image.GetType("AlternativeTextures.Framework.Managers.TextureManager")?.Methods
            .SingleOrDefault(m => m.Name == "GetSpecificTextureModel" && m.HasBody && !m.IsStatic &&
                m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.String);
        if (model == null || setter?.HasBody != true || method?.ReturnType != model ||
            setter.Body.Instructions.Count != 4 || setter.Body.Instructions[2].OpCode != OpCodes.Stfld ||
            setter.Body.Instructions[2].Operand is not FieldReference { Name: "<TextureId>k__BackingField" } ||
            setter.Body.Instructions[3].OpCode != OpCodes.Ret) return;
        var scan = method.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is GenericInstanceMethod { Name: "First", DeclaringType.FullName: "System.Linq.Enumerable" } call &&
            call.Parameters.Count == 2 && call.GenericArguments.SingleOrDefault() == model);
        if (scan?.Previous?.OpCode != OpCodes.Newobj ||
            scan.Previous.Previous?.Operand is not MethodDefinition predicate ||
            predicate.Name != "<GetSpecificTextureModel>b__0" || !predicate.HasBody ||
            !predicate.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_I4_5) ||
            !method.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "DoesObjectHaveAlternativeTextureById" })) return;

        PrepareOffsiteDefault(image, method);
        DelayTexturePredicate(image, method, model, predicate);
        PrepareEmptyVariations(image);
        var replacement = new GenericInstanceMethod(image.ImportReference(
            typeof(HostedFurnitureAppearance).GetMethod(nameof(FirstTexture))!));
        replacement.GenericArguments.Add(model);
        method.Body.GetILProcessor().InsertBefore(scan, Instruction.Create(OpCodes.Ldarg_1));
        scan.Operand = replacement;
        setter.Body.GetILProcessor().InsertBefore(setter.Body.Instructions.Last(), Hook(image, nameof(TextureIdChanged)));
    }

    // Verified AT 8.1.1 only. The name guard, dangerous-sprite conversion and
    // random variant assignment all run before the manager lookup. Both a
    // missing model and variation -1 take the same loadedTexture reset.
    private static void PrepareOffsiteDefault(ModuleDefinition image, MethodDefinition lookup)
    {
        var update=image.GetType("AlternativeTextures.Framework.Patches.Entities.MonsterPatch")?.Methods
            .SingleOrDefault(m=>m.Name=="UpdatePostfix" && m.HasBody && m.IsStatic && m.Parameters.Count==3 &&
                m.Parameters[0].ParameterType.FullName=="StardewValley.Monsters.Monster" &&
                m.Parameters[2].ParameterType.FullName=="StardewValley.GameLocation");
        if (update==null || update.Body.HasExceptionHandlers) return;
        var ops=update.Body.Instructions;
        // Match the two reset arms and the normal entry from both paths.
        var start=ops.SingleOrDefault(i=>i.Offset==0x18d);
        var reset=ops.SingleOrDefault(i=>i.Offset==0x1b3);
        if (start?.OpCode!=OpCodes.Ldsfld || start.Operand is not FieldReference {Name:"textureManager"} ||
            reset?.OpCode!=OpCodes.Ldarg_0 || !ops.Any(i=>i.Offset==0x5f && i.Operand==start) ||
            !ops.Any(i=>i.Offset==0x1a2 && i.Operand==lookup) ||
            !ops.Any(i=>i.Offset==0x1cb && i.Operand is "AlternativeTextureVariation") ||
            !ops.Any(i=>i.Offset==0x1dc && i.OpCode==OpCodes.Ldc_I4_M1) ||
            ops.Count(i=>i.OpCode==OpCodes.Stfld && i.Operand is FieldReference {Name:"loadedTexture"} &&
                i.Previous.Operand is FieldReference {Name:"Empty"})!=2 || ops.Last().Offset!=0x23d) return;

        // Keep the original branch destination, including the fall-through
        // after AssignDefaultModData. No result survives this single call.
        var il=update.Body.GetILProcessor();
        var original=Instruction.Create(start.OpCode,(FieldReference)start.Operand);
        start.OpCode=OpCodes.Ldarg_0;
        start.Operand=null;
        il.InsertAfter(start,original);
        il.InsertBefore(original,Instruction.Create(OpCodes.Ldarg_2));
        il.InsertBefore(original,Hook(image,nameof(OffsiteDefault)));
        il.InsertBefore(original,Instruction.Create(OpCodes.Brtrue,reset));
    }

    public static bool OffsiteDefault(Character monster, GameLocation location)
    {
        if (location==null || ReferenceEquals(location,Game1.currentLocation) || Game1.IsMultiplayer) return false;
        return monster.modData.TryGetValue("AlternativeTextureVariation",out var text) && IsDefaultVariation(text);
    }

    // Don't reinterpret custom signs, numeric aliases or malformed values.
    internal static bool IsDefaultVariation(string? text) =>
        text=="-1" && int.TryParse(text,out int value) && value==-1;

    // Even the 308 index hit constructed a display class and a delegate. On the
    // inspected AT build the initial five instructions only capture textureId.
    // Move them to the slow path, leaving the manager's live ID test in place.
    private static void DelayTexturePredicate(ModuleDefinition image, MethodDefinition method,
        TypeDefinition model, MethodDefinition predicate)
    {
        var body = method.Body;
        var ops = body.Instructions.ToArray();
        var match = predicate.Body.Instructions;
        if (body.HasExceptionHandlers || ops.Length != 29 || body.Variables.Count != 3 ||
            body.Variables[2].VariableType != model ||
            ops[0].OpCode != OpCodes.Newobj || ops[1].OpCode != OpCodes.Stloc_0 ||
            ops[2].OpCode != OpCodes.Ldloc_0 || ops[3].OpCode != OpCodes.Ldarg_1 ||
            ops[4].OpCode != OpCodes.Stfld || ops[4].Operand is not FieldDefinition { Name: "textureId" } capture ||
            ops[6].OpCode != OpCodes.Ldarg_0 || ops[7].OpCode != OpCodes.Ldloc_0 ||
            ops[8].OpCode != OpCodes.Ldfld || ops[8].Operand != capture ||
            ops[9].Operand is not MethodReference { Name: "DoesObjectHaveAlternativeTextureById" } ||
            ops[14].OpCode != OpCodes.Brfalse_S || ops[14].Operand != ops[19] ||
            ops[19].OpCode != OpCodes.Ldarg_0 || ops[20].OpCode != OpCodes.Ldfld ||
            ops[20].Operand is not FieldDefinition { Name: "_alternativeTextures" } list ||
            match.Count != 7 || match[1].Operand is not MethodReference { Name: "GetId" } getId ||
            match[3].Operand != capture || match[4].OpCode != OpCodes.Ldc_I4_5 ||
            match[5].Operand is not MethodReference { Name: "Equals", DeclaringType.FullName: "System.String" } equals)
            return;

        var il = body.GetILProcessor();
        il.Replace(ops[7], il.Create(OpCodes.Ldarg_1));
        il.Remove(ops[8]);
        foreach (var op in ops.Take(5)) il.Remove(op);
        var start = il.Create(OpCodes.Ldarg_0);
        ops[14].Operand = start;
        // Recheck the candidate with AT's GetId and OrdinalIgnoreCase. A miss
        // or an invalidated list runs AT's original selection and exception path.
        foreach (var op in new[] {
            start, il.Create(OpCodes.Ldfld, list), il.Create(OpCodes.Ldarg_1), Hook(image, nameof(IndexedTexture)),
            il.Create(OpCodes.Isinst, model), il.Create(OpCodes.Stloc_2), il.Create(OpCodes.Ldloc_2),
            il.Create(OpCodes.Brfalse, ops[0]), il.Create(OpCodes.Ldloc_2), il.Create(OpCodes.Callvirt, getId),
            il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldc_I4_5), il.Create(OpCodes.Call, equals),
            il.Create(OpCodes.Brfalse, ops[0]), il.Create(OpCodes.Ldloc_2), il.Create(OpCodes.Ret)
        }.Concat(ops.Take(5)))
            il.InsertBefore(ops[19], op);
    }

    private static void PrepareEmptyVariations(ModuleDefinition image)
    {
        var type = image.GetType("AlternativeTextures.Framework.External.GenericModConfigMenu.ModConfig");
        var test = type?.Methods.SingleOrDefault(m => m.Name == "IsTextureVariationDisabled" && m.HasBody &&
            !m.IsStatic && m.Parameters.Count == 2 && m.ReturnType.MetadataType == MetadataType.Boolean);
        var getter = type?.Properties.SingleOrDefault(p => p.Name == "DisabledTextures")?.GetMethod;
        if (test == null || getter?.HasBody != true || getter.Body.Instructions.Count != 3 ||
            getter.Body.Instructions[1].Operand is not FieldReference { Name: "<DisabledTextures>k__BackingField" } ||
            getter.ReturnType is not GenericInstanceType list || list.ElementType.FullName != "System.Collections.Generic.List`1" ||
            !test.Body.Instructions.Any(i => i.Operand == getter) ||
            !test.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "Any", DeclaringType.FullName: "System.Linq.Enumerable" }))
            return;
        // Read the live list every time. AT can add disabled variations mid-tick.
        var empty = new GenericInstanceMethod(image.ImportReference(
            typeof(HostedFurnitureAppearance).GetMethod(nameof(EmptyVariations))!));
        empty.GenericArguments.Add(list.GenericArguments[0]);
        Prefix(test, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, getter),
            Instruction.Create(OpCodes.Call, empty), Instruction.Create(OpCodes.Brfalse, test.Body.Instructions[0]),
            Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Ret));
    }

    public static bool EmptyVariations<T>(List<T>? list) => list is { Count: 0 } && list.GetType() == typeof(List<T>);

    private static int textureEpoch;
    public static void TextureIdChanged() => System.Threading.Interlocked.Increment(ref textureEpoch);

    private sealed class TextureIndex
    {
        internal readonly Dictionary<string, object> ById = new(StringComparer.OrdinalIgnoreCase);
        internal IEnumerator? Stamp;
        internal int Count, Epoch;

        internal bool Current(IList list, int epoch)
        {
            if (Stamp == null || Count != list.Count || Epoch != epoch) return false;
            // List<T>.Enumerator.Reset checks the list's version, including
            // same-count replacement, sorting and clear followed by refill.
            try { Stamp.Reset(); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IList, TextureIndex> TextureIndexes = new();

    public static object? IndexedTexture(IList? list, string? id)
    {
        if (list == null || id == null || !TextureIndexes.TryGetValue(list, out var index)) return null;
        lock (index)
        {
            if (!index.Current(list, System.Threading.Volatile.Read(ref textureEpoch))) return null;
            return index.ById.TryGetValue(id, out var value) ? value : null;
        }
    }

    public static T FirstTexture<T>(IEnumerable<T> source, Func<T, bool> matches, string id) where T : class
    {
        if (id == null || source is not List<T> list || list.Count == 0 || list.GetType() != typeof(List<T>))
            return source.First(matches);
        var index = TextureIndexes.GetValue(list, static _ => new TextureIndex());
        lock (index)
        {
            int epoch = System.Threading.Volatile.Read(ref textureEpoch);
            if (!index.Current(list, epoch))
            {
                index.ById.Clear();
                index.Stamp = list.GetEnumerator();
                index.Count = list.Count;
                index.Epoch = epoch;
            }
            // Revalidate the hit against AT's actual predicate. Never cache
            // a miss, a variation, a texture or any decision to skip an update.
            if (index.ById.TryGetValue(id, out object? value) && value is T hit && matches(hit)) return hit;
            T first = list.First(matches);
            if (first != null && index.ById.Count < list.Count) index.ById[id] = first;
            return first!;
        }
    }

    // The 8.1.1 split-file loader registers only Textures[0] when the pack shipped
    // a single PNG. GetTexture silently returns that same image for every missing
    // index. Correct the runtime count only on that branch of the known pack.
    private static void PrepareSingleSplit(ModuleDefinition image)
    {
        var model = image.GetType("AlternativeTextures.Framework.Models.AlternativeTextureModel");
        var stitch = image.GetType("AlternativeTextures.AlternativeTextures")?.Methods.SingleOrDefault(m =>
            m.Name == "StitchTexturesToModel" && m.HasBody && !m.IsStatic && m.Parameters.Count == 4
            && m.Parameters[0].ParameterType == model && m.ReturnType.MetadataType == MetadataType.Boolean);
        if (model == null || stitch == null || Calls(stitch, nameof(SplitCount))) return;
        var id = model.Properties.SingleOrDefault(p => p.Name == "TextureId" && p.PropertyType.MetadataType == MetadataType.String);
        var count = model.Properties.SingleOrDefault(p => p.Name == "Variations" && p.PropertyType.MetadataType == MetadataType.Int32);
        var manual = model.Properties.SingleOrDefault(p => p.Name == "ManualVariations"
            && p.PropertyType.FullName.StartsWith("System.Collections.Generic.List`1<", StringComparison.Ordinal));
        var store = stitch.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name: "set_Item", DeclaringType.FullName:
                "System.Collections.Generic.Dictionary`2<System.Int32,Microsoft.Xna.Framework.Graphics.Texture2D>" }
            && i.Previous?.Previous?.OpCode == OpCodes.Ldc_I4_0 &&
            i.Previous.Previous.Previous?.Operand is MethodReference { Name: "get_Textures" });
        if (store?.Next == null || id?.GetMethod == null || count?.GetMethod == null || count.SetMethod == null || manual?.GetMethod == null) return;
        var il = stitch.Body.GetILProcessor();
        var next = store.Next;
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_1));
        foreach (var get in new[] { id.GetMethod, count.GetMethod, manual.GetMethod })
        {
            il.InsertBefore(next, il.Create(OpCodes.Ldarg_1));
            il.InsertBefore(next, il.Create(OpCodes.Callvirt, get));
        }
        il.InsertBefore(next, Hook(image, nameof(SplitCount)));
        il.InsertBefore(next, il.Create(OpCodes.Callvirt, count.SetMethod));
    }

    public static int SplitCount(string textureId, int declared, IList? manual) =>
        declared == 2 && manual is { Count: 0 }
        && string.Equals(textureId, "AT.Gintyann_Sunflowerfurniture.Furniture_Blue Armchair", StringComparison.OrdinalIgnoreCase)
            ? 1 : declared;

    // AT 8.1.1 normalises several desktop names *before* using them as unique
    // dictionary keys. Give known colliding assets distinct slots before tokens
    // and the paint menus are built. Scope temporary state to one load invocation.
    private static void PreparePackAliases(ModuleDefinition image)
    {
        if (image.Mvid != new Guid("b033af9b-044e-47b1-9eab-b2e0fdc8b957")) return;
        var entry = image.GetType("AlternativeTextures.AlternativeTextures");
        var load = entry?.Methods.SingleOrDefault(m => m.Name == "LoadContentPacks" && m.HasBody);
        var manager = entry?.Fields.SingleOrDefault(f => f.Name == "textureManager" && f.IsStatic);
        var known = image.GetType("AlternativeTextures.Framework.Managers.TextureManager")?.Methods.SingleOrDefault(m =>
            m.Name == "DoesObjectHaveAlternativeTextureById" && !m.IsStatic && m.Parameters.Count == 1
            && m.Parameters[0].ParameterType.MetadataType == MetadataType.String && m.ReturnType.MetadataType == MetadataType.Boolean);
        var character = image.GetType("AlternativeTextures.Framework.Patches.PatchTemplate")?.Methods.SingleOrDefault(m =>
            m.Name == "GetCharacterName" && m.HasBody && m.IsStatic && m.Parameters.Count == 1
            && m.Parameters[0].ParameterType.FullName == typeof(Character).FullName);
        if (load == null || manager == null || known == null || character == null || Calls(load, nameof(RegisterVariant))) return;
        var add = load.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name: "AddAlternativeTexture", DeclaringType.FullName: "AlternativeTextures.Framework.Managers.TextureManager" });
        var read = load.Body.Instructions.SingleOrDefault(i => i.Operand is GenericInstanceMethod { Name: "ReadJsonFile" } g
            && g.GenericArguments.SingleOrDefault()?.FullName == "AlternativeTextures.Framework.Models.AlternativeTextureModel");
        var duck = character.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr && i.Operand is "White Chicken"
            && i.Next?.Operand is MethodReference { Name: "Concat" });
        if (add?.Previous?.Operand is not VariableDefinition model || read?.Previous?.Operand is not VariableDefinition path
            || read.Previous.Previous.OpCode != OpCodes.Ldloc_2 || load.Body.Variables[2].VariableType.FullName != typeof(IContentPack).FullName
            || duck?.Next == null || !load.Body.InitLocals) return;
        var scratch = new VariableDefinition(image.TypeSystem.Object);
        load.Body.Variables.Add(scratch);
        // Widen the two short jumps over this insertion before Cecil writes offsets.
        foreach (var branch in load.Body.Instructions)
            if (branch.OpCode == OpCodes.Br_S && branch.Operand is Instruction dest &&
                branch.Offset < add.Offset && dest.Offset > add.Offset) branch.OpCode = OpCodes.Br;
        var il = load.Body.GetILProcessor();
        il.InsertBefore(add, il.Create(OpCodes.Ldloc_2));
        il.InsertBefore(add, il.Create(OpCodes.Ldloc, path));
        il.InsertBefore(add, il.Create(OpCodes.Ldloc, model));
        il.InsertBefore(add, il.Create(OpCodes.Ldloca, scratch));
        il.InsertBefore(add, Hook(image, nameof(RegisterVariant)));

        // AT normally uses BabyWhite Chicken for ducks too. Only change the
        // duck branch if the actual dedicated atlas was successfully registered.
        var next = duck.Next;
        il = character.Body.GetILProcessor();
        il.InsertBefore(next, il.Create(OpCodes.Ldsfld, manager));
        il.InsertBefore(next, il.Create(OpCodes.Brfalse_S, next));
        il.InsertBefore(next, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(next, il.Create(OpCodes.Ldsfld, manager));
        il.InsertBefore(next, il.Create(OpCodes.Ldstr, Animals + ".Character_BabyDuck"));
        il.InsertBefore(next, il.Create(OpCodes.Callvirt, known));
        il.InsertBefore(next, Hook(image, nameof(DuckName)));
    }

    private const string Animals = "RivalRabbit.EmsFarmAnimalsAT";

    public static string DuckName(string original, Character animal, bool registered)
    {
        if (!registered) return original;
        if (animal.modData.TryGetValue("AlternativeTextureOwner", out string? owner)
            && !string.IsNullOrEmpty(owner) && !string.Equals(owner, "Stardew.Default", StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, Animals, StringComparison.OrdinalIgnoreCase))
            return original;
        if (animal.modData.TryGetValue("AlternativeTextureVariation", out string? value))
        {
            if (!int.TryParse(value, out int index) || index is < -1 or >= 12) return original;
            // A duck with an explicit pre-upgrade selection keeps that appearance
            // until its owner resets it to the default in AT.
            if (index >= 0 && animal.modData.TryGetValue("AlternativeTextureName", out string? id)
                && string.Equals(id, Animals + ".Character_BabyWhite Chicken", StringComparison.OrdinalIgnoreCase)) return original;
        }
        return "Duck";
    }

    public static void RegisterVariant(IContentPack pack, string path, object model, ref object? batch)
    {
        string owner = pack.Manifest.UniqueID;
        if (owner != Animals && owner != "Yellog.YWB") return;
        path = path.Replace('\\', '/');
        bool duck = owner == Animals && path.Equals("Textures/BabyDuck/texture.json", StringComparison.OrdinalIgnoreCase)
            && pack.Manifest.Version.ToString() == "1.3.0";
        if (!duck && (owner != "Yellog.YWB" || pack.Manifest.Version.ToString() != "1.0.3"
            || !path.StartsWith("Textures/Buildings/", StringComparison.OrdinalIgnoreCase))) return;

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = model.GetType();
        PropertyInfo? Property(string name) => type.GetProperty(name, flags);
        if (Property("TextureId")?.GetValue(model) is not string id ||
            Property("ManualVariations")?.GetValue(model) is not IList { Count: 0 } ||
            Property("Textures")?.GetValue(model) is not Dictionary<int, Texture2D> textures ||
            Property("Variations")?.GetValue(model) is not int count || count != textures.Count) return;
        if (duck)
        {
            if (id != Animals + ".Character_BabyWhite Chicken" || count != 12
                || !textures.Values.All(t => t is { Width: 64, Height: 224, IsDisposed: false })) return;
            Property("ItemName")!.SetValue(model, "BabyDuck");
            Property("ModelName")!.SetValue(model, "Character_BabyDuck");
            Property("TextureId")!.SetValue(model, Animals + ".Character_BabyDuck");
            return;
        }

        // Only the measured 1.0.3 layouts below have oversized or transposed
        // metadata. Other buildings can include a second panel for paint masks.
        if (count == 1 && textures.TryGetValue(0, out var png) && !png.IsDisposed
            && Property("TextureWidth")?.GetValue(model) is int width
            && Property("TextureHeight")?.GetValue(model) is int height)
        {
            bool mismatched = (width, height, png.Width, png.Height) switch
            {
                (192,128,96,128) => id.StartsWith("Yellog.YWB.Building_Deluxe Coop_", StringComparison.OrdinalIgnoreCase),
                (224,128,112,128) => id.StartsWith("Yellog.YWB.Building_Deluxe Barn_", StringComparison.OrdinalIgnoreCase),
                (1112,128,112,128) => id.Equals("Yellog.YWB.Building_Big Shed_Spring", StringComparison.OrdinalIgnoreCase),
                (144,192,192,144) => id.StartsWith("Yellog.YWB.Building_FlashShifter.StardewValleyExpandedCP_Winery_", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
            if (mismatched)
            {
                Property("TextureWidth")!.SetValue(model, png.Width);
                Property("TextureHeight")!.SetValue(model, png.Height);
                return;
            }
        }

        // Slot 0 was Stone in the shipped pack. Make the order independent of
        // directory enumeration and reuse already loaded textures without copying.
        string[] parts = path.Split('/');
        if (parts.Length != 5 || parts[0] != "Textures" || parts[1] != "Buildings" || parts[4] != "texture.json"
            || parts[3] is not ("Spring" or "Summer" or "Fall" or "Winter")
            || parts[2] is not ("Log_Cabin" or "Plank_Cabin" or "Stone_Cabin")
            || !id.Equals("Yellog.YWB.Building_Cabin_" + parts[3], StringComparison.OrdinalIgnoreCase)
            || count != 1 || !textures.TryGetValue(0, out var art) || art.IsDisposed || art.Width != 240 || art.Height != 112) return;
        batch ??= new Dictionary<string, Dictionary<string, Texture2D>>(StringComparer.OrdinalIgnoreCase);
        var seasons = (Dictionary<string, Dictionary<string, Texture2D>>)batch;
        if (!seasons.TryGetValue(id, out var group)) seasons[id] = group = new(StringComparer.Ordinal);
        group[parts[2]] = art;
        if (group.Count != 3 || group.Values.Any(t => t.IsDisposed || t.Width != art.Width || t.Height != art.Height)) return;
        textures[0] = group["Stone_Cabin"];
        textures[1] = group["Log_Cabin"];
        textures[2] = group["Plank_Cabin"];
        Property("Variations")!.SetValue(model, textures.Count);
    }

    internal static bool PrepareFramework(ModuleDefinition image)
    {
        if (image.Mvid != new Guid("621ade53-2cf7-4038-af76-3151ec89ef0e")) return false;
        var type = image.GetType(TypeName);
        var host = image.GetType("FurnitureFramework.ModEntry");
        var init = host?.Methods.SingleOrDefault(m => m.Name == "Entry" && m.HasBody && !m.IsStatic);
        var input = host?.Methods.SingleOrDefault(m => m.Name == "OnButtonPressed" && m.HasBody && !m.IsStatic
            && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == typeof(ButtonPressedEventArgs).FullName);
        var field = type?.Fields.SingleOrDefault(f => f.Name == "Variants" && f.FieldType.FullName.StartsWith("System.Collections.Generic.Dictionary`2<System.String,", StringComparison.Ordinal));
        if (init == null || input == null || type == null || field == null || Calls(init, nameof(Register))) return false;
        var sites = new List<(MethodDefinition method, Instruction id)>();
        foreach (string name in new[] { "GetSourceImage", "GetOffset" })
        {
            var method = type.Methods.SingleOrDefault(m => m.Name == name && m.HasBody && !m.IsStatic &&
                m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == typeof(Furniture).FullName);
            var id = method?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
                i.Operand is MethodReference { Name: "get_ItemId", DeclaringType.FullName: "StardewValley.Item" });
            if (method == null || id == null || id.Previous?.OpCode != OpCodes.Ldarg_1 ||
                id.Previous.Previous?.Operand != field || id.Next?.Operand is not MethodReference { Name: "get_Item" }) return false;
            sites.Add((method, id));
        }
        var seatQueries = new List<MethodDefinition>();
        foreach (string name in new[] { "GetSittingDirection", "GetSittingDepth" })
        {
            var seat = type.Methods.SingleOrDefault(m => m.Name == name && m.HasBody && !m.IsStatic
                && m.ReturnType.MetadataType == MetadataType.Void && m.Parameters.Count == 3
                && m.Parameters[0].ParameterType.FullName == typeof(Furniture).FullName
                && m.Parameters[1].ParameterType.FullName == typeof(Farmer).FullName
                && m.Parameters[2].ParameterType.FullName == (name == "GetSittingDirection" ? "System.Int32&" : "System.Single&"));
            if (seat == null || !seat.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldfld
                && i.Operand is FieldReference { Name: "sittingFarmers", DeclaringType.FullName: "StardewValley.Objects.Furniture" }))
                return false;
            seatQueries.Add(seat);
        }
        // StopSitting can remove the local farmer before FF's postfix queries direction.
        // Leave the original game's ref result intact once the seat assignment has gone.
        foreach (var seat in seatQueries)
            Prefix(seat, Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_2), Hook(image, nameof(HasSeat)),
                Instruction.Create(OpCodes.Brtrue, seat.Body.Instructions.First()), Instruction.Create(OpCodes.Ret));

        // Substitute only the lookup key for artwork. FF still owns drawing, seats, slots and collision.
        foreach (var (method, id) in sites)
        {
            var il = method.Body.GetILProcessor();
            var next = id.Next;
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldarg_1));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldarg_0));
            il.InsertBefore(next, Instruction.Create(OpCodes.Ldfld, field));
            il.InsertBefore(next, Hook(image, nameof(Artwork)));
        }
        PrepareSheets(image, type);
        Prefix(init, Instruction.Create(OpCodes.Ldarg_0), Hook(image, nameof(Register)));
        Prefix(input, Instruction.Create(OpCodes.Ldarg_2), Hook(image, nameof(ReserveBucket)),
            Instruction.Create(OpCodes.Brfalse, input.Body.Instructions.First()), Instruction.Create(OpCodes.Ret));
        return true;
    }

    private static bool Calls(MethodDefinition method, string name) => method.Body.Instructions.Any(i =>
        i.Operand is MethodReference call && call.Name == name && call.DeclaringType.FullName == typeof(HostedFurnitureAppearance).FullName);
    private static Instruction Hook(ModuleDefinition image, string name) => Instruction.Create(OpCodes.Call,
        image.ImportReference(typeof(HostedFurnitureAppearance).GetMethod(name)!));
    private static void Prefix(MethodDefinition method, params Instruction[] ops)
    {
        var il = method.Body.GetILProcessor();
        var first = method.Body.Instructions.First();
        foreach (var op in ops) il.InsertBefore(first, op);
    }

    public static void Register(Mod owner)
    {
        var assembly = owner.GetType().Assembly;
        var type = assembly.GetType(TypeName);
        variants = type?.GetField("Variants");
        lookup = type == null ? null : assembly.GetType("FurnitureFramework.Data.FPack.FPack")?
            .GetMethod("TryGetType", new[] { typeof(Furniture), type.MakeByRefType() });
    }

    public static bool HasSeat(Furniture item, Farmer? who) =>
        who != null && item.sittingFarmers.ContainsKey(who.UniqueMultiplayerID);

    public static string Artwork(string id, Furniture item, IDictionary family)
    {
        // No per-frame reflection, menu work or changes to the inventory item.
        if (family.Count > 1 && item.modData.TryGetValue(Key, out string? chosen)
            && !string.IsNullOrEmpty(chosen) && family.Contains(chosen)) return chosen;
        return id;
    }

    private static IDictionary? Family(Furniture item)
    {
        if (lookup == null || variants == null) return null;
        object?[] args = [item, null];
        if (lookup.Invoke(null, args) is true && args[1] != null && variants.GetValue(args[1]) is IDictionary group
            && group.Count > 0 && group.Contains(item.ItemId)
            && (group.Count > 1 || SavedSheet(item) != null || Sheets(item).Count > 0)) return group;
        return null;
    }

    private static bool UsingBucket(Farmer? who) => bucketReady && lookup != null && who?.CurrentTool is { } tool &&
        tool.modData.ContainsKey("AlternativeTextures.PaintBucketFlag");

    // FF processes its slot keys before game tools. Never take an object while painting its table.
    public static bool ReserveBucket(ButtonPressedEventArgs e)
    {
        if (!Context.IsWorldReady || Game1.activeClickableMenu != null || (!UsingBucket(Game1.player) && !UsingBrush(Game1.player))) return false;
        var pixel = e.Cursor.AbsolutePixels;
        return Target(Game1.currentLocation, (int)pixel.X, (int)pixel.Y, out _) != null;
    }

    private static Furniture? Target(GameLocation location, int x, int y, out IDictionary? options)
    {
        options = null;
        Furniture? hit = null;
        foreach (var item in location.furniture)
        {
            if (!item.boundingBox.Value.Contains(x, y) || item.isTemporarilyInvisible) continue;
            if (hit != null && item.boundingBox.Value.Bottom < hit.boundingBox.Value.Bottom) continue;
            if (Family(item) is not { } family) continue;
            hit = item;
            options = family;
        }
        return hit;
    }

    private static string Label(string id, bool chinese)
    {
        const string prefix = "cranie.FF.pastorallife.";
        string? title = chinese && id.StartsWith(prefix, StringComparison.Ordinal) ? id[prefix.Length..] switch
        {
            "SZ_desk" => "普通书桌",
            "SZ_desk (with cushion)" => "坐垫书桌",
            "ZS_potted plants" => "盆栽",
            "ZS_a book" => "一本书",
            "ZS_twos books" => "两本书",
            "ZS_old books" => "旧书",
            "ZS_a pile of books" => "一摞书",
            "ZS_another pile of books" => "另一摞书",
            "ZS_flower baskets" => "花篮",
            "ZS_gift boxes" => "礼盒",
            "ZS_small gift boxes" => "小礼盒",
            "ZS_storage baskets" => "收纳篮",
            "ZS_handbags" => "手提包",
            "ZS1_feather pen" => "羽毛笔",
            "ZS1_cup" => "杯子",
            "ZS3_vase" => "花瓶",
            "ZS3_rabbit doll" => "兔子玩偶",
            "ZS4_little rabbit doll" => "小兔玩偶",
            "ZS4_shoes" => "鞋子",
            _ => null
        } : null;
        return title ?? ItemRegistry.GetData("(F)" + id)?.DisplayName ?? id;
    }

    public static bool TryPaint(GameLocation location, int x, int y, Farmer who)
    {
        if (who != Game1.player || Game1.currentLocation != location || !UsingBucket(who)
            || Game1.activeClickableMenu != null || Game1.eventUp || Game1.currentMinigame != null) return false;
        var item = Target(location, x, y, out var family);
        if (item == null || family == null) return false;
        var records = Game1.content.Load<Dictionary<string,string>>("Data/Furniture");
        var styles = family.Keys.Cast<string>().Where(records.ContainsKey).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var skins = Sheets(item);
        string? saved = SavedSheet(item);
        int total = styles.Length + skins.Count;
        if ((total < 2 && saved == null) || !styles.Contains(item.ItemId)) return false;
        var tool = who.CurrentTool;
        string originalId = item.ItemId;
        string current = Artwork(originalId, item, family);
        bool chinese = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.zh;
        IDictionary? ActiveFamily()
        {
            if (who != Game1.player || Game1.currentLocation != location || who.CurrentTool != tool || !UsingBucket(who)
                || Game1.eventUp || Game1.currentMinigame != null || !location.furniture.Contains(item)
                || item.ItemId != originalId || SavedSheet(item) != saved || Family(item) is not { } latest || Artwork(originalId, item, latest) != current)
                return null;
            return latest;
        }
        void Page(int first)
        {
            const int pageSize = 4;
            var answers = new List<Response>();
            for (int i = first; i < Math.Min(total, first + pageSize); i++)
            {
                var skin = i < styles.Length ? null : skins[i - styles.Length];
                string label = skin?.Label ?? Label(styles[i], chinese);
                if (skin == null && styles[i] == originalId && (current != originalId || saved != null))
                    label += chinese ? "（原款）" : " (original)";
                if (skin == null ? saved == null && current == styles[i] : saved == skin.Id)
                    label += chinese ? "（当前）" : " (active)";
                answers.Add(new Response("Style" + i, label));
            }
            if (first > 0) answers.Add(new Response("Prev", chinese ? "上一页" : "Previous"));
            if (first + pageSize < total) answers.Add(new Response("Next", chinese ? "下一页" : "Next"));
            answers.Add(new Response("Cancel", chinese ? "取消" : "Cancel"));
            string prompt = chinese ? "选择家具外观" : "Choose furniture style";
            if (total > pageSize) prompt += $"  {first / pageSize + 1}/{(total + pageSize - 1) / pageSize}";
            location.createQuestionDialogue(prompt, answers.ToArray(), (player, answer) =>
            {
                if (answer == "Cancel" || player != who || ActiveFamily() is not { } latest) return;
                if (answer is "Prev" or "Next")
                {
                    int page = first + (answer == "Prev" ? -pageSize : pageSize);
                    if (page < 0 || page >= total) return;
                    // answerDialogue clears location.afterQuestion *after* our handler.
                    // Open the next page only after the old dialogue finishes closing.
                    Game1.afterDialogues += () =>
                    {
                        if (Game1.activeClickableMenu == null && location.afterQuestion == null && ActiveFamily() != null)
                            Page(page);
                    };
                    return;
                }
                for (int i = first; i < Math.Min(total, first + pageSize); i++)
                {
                    if (answer != "Style" + i) continue;
                    if (i < styles.Length)
                    {
                        if (latest.Contains(styles[i])) ApplyStyle(item, styles[i], null);
                    }
                    else
                    {
                        var choice = skins[i - styles.Length];
                        if (Sheets(item).Any(t => t.Id == choice.Id)) ApplyStyle(item, originalId, choice.Id);
                    }
                    break;
                }
            });
        }
        Page(0);
        return true;
    }
}
