using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

// SpaceCore and PyTK Lite can share both SpriteBatch.Draw overloads with
// Radiance. Only these exact original images have the no-op cases below.
internal static class SpriteDrawCompatibility
{
    private const string Space = "spacechase0.SpaceCore", Toolkit = "Platonymous.Toolkit", DoubleSize = "Kree.DSS";
    private const string Preview = "MindMeltMax.GeodePreview";
    private const string Spots = "Zamiel.VisibleArtifactSpots";
    private const string Animations = "spacechase0.ContentPatcherAnimations";
    private static readonly ConditionalWeakTable<ModuleDefinition, string> Verified = new();

    internal static void RecordInput(ModuleDefinition module, byte[] original)
    {
        string id, hash;
        if (module.Name == "SpaceCore.dll" && module.Mvid == new Guid("12b5fe94-32f9-4c74-a4d2-df56f31965c1"))
        {
            id = Space;
            hash = "ECF3140F9C96B56A06C1A67D140D88153EBDD84C636F4F9C10904A8F9658B3A6";
        }
        else if (module.Name == "ContentPatcherAnimations.dll" && module.Mvid == new Guid("728f7fc6-231c-4711-82de-2f598746376a"))
        {
            id = Animations;
            hash = "955E361E13B3E86E687C313B1420F11DE3B7883700174CE25107227DFFD39FE6";
        }
        else if (module.Name == "PyTKLite.dll" && module.Mvid == new Guid("ae1bf380-4d1b-4953-87ed-4d730ae84297"))
        {
            id = Toolkit;
            hash = "36B821F00AA47B7A2F631E70B020B1DC55D06C63E95CDC3BF7957475946F803C";
        }
        else if (module.Name == "DSS.dll" && module.Mvid == new Guid("5a96c414-7bb5-4114-b3be-e2e7372d728e"))
        {
            id = DoubleSize;
            hash = "B2F67C367414486955F93658C3E9E3855CD641D481DA4221D86CC642A8C9181C";
        }
        else if (module.Name == "VisibleArtifactSpots.dll" && module.Mvid == new Guid("bc2dd9f7-06e5-4af7-a108-3055a3e1f283"))
        {
            id = Spots;
            hash = "FAE8424D0C0F5B246E6535DD64D7033C9790FCFEAAFE865F127A25DFD81D5398";
        }
        else if (module.Name == "GeodePreview.dll" && module.Mvid == new Guid("aabd5e84-3803-43f9-880c-da4de2bc519b"))
        {
            id = Preview;
            hash = "D43653E0B09DBD8D239E4B5105FF23239CCC69E601CF6B5C79FDDBE902129373";
        }
        else return;
        if (Convert.ToHexString(SHA256.HashData(original)) == hash)
            Verified.GetValue(module, _ => id);
    }

    internal static bool TryApply(string id, ModuleDefinition module, string? version = null)
    {
        if (!Verified.TryGetValue(module, out var expected) || id != expected) return false;
        if (id == Animations) return BindAnimationObserver(module);
        if (id == Preview) return PreparePreview(module);
        if (id == Spots) return SkipUnusedDescription(module);
        if (id == DoubleSize) return AddDoubleSizePredicate(module);
        if (id == Toolkit)
        {
            // DrawFix only processes AnimatedTexture2D and ScaledTexture2D.
            // The host checks for exact Texture2D, never a subclass or null.
            var type = module.GetType("PyTKLite.OvSpritebatchNew");
            const string marker = "__StarDuo_PlainSprite";
            if (type == null || type.Fields.Any(f => f.Name == marker)) return false;
            if (Environment.GetEnvironmentVariable("STARDUO_TEXTURE_SCAN") != "313")
                NarrowToolkitScan(module);
            type.Fields.Add(new FieldDefinition(marker, FieldAttributes.Assembly | FieldAttributes.Literal |
                FieldAttributes.Static | FieldAttributes.HasDefault, module.TypeSystem.Boolean) { Constant = true });
            return true;
        }

        var patcher = module.GetType("SpaceCore.Patches.SpriteBatchPatcher");
        var packs = patcher?.Fields.SingleOrDefault(f => f.Name == "packOverrides" && f.IsStatic);
        if (packs == null || patcher!.Methods.Any(m => m.Name == "__StarDuo_NoOverrides")) return false;
        OptimizeSpaceCoreCurrencyChecks(module);
        if (version == "1.28.4" && Environment.GetEnvironmentVariable("STARDUO_NPC_MARKERS") != "legacy")
            GuardMarriagePostfix(module);
        // Re-read the live map for each draw. A content pack can add or
        // replace an override at any time, including between two sprites.
        var idle = Predicate(patcher, "__StarDuo_NoOverrides");
        var il = idle.Body.GetILProcessor();
        var present = il.Create(OpCodes.Ldsfld, packs);
        il.Emit(OpCodes.Ldsfld, packs);
        il.Emit(OpCodes.Brtrue_S, present);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(present);
        il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(System.Collections.ICollection).GetProperty("Count")!.GetMethod!));
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        // SpaceCore 1.28.4 starts FixTilesheetReference with an outer
        // lookup by texture.Name. An unrelated map entry cannot affect it.
        if (packs.FieldType is GenericInstanceType dict &&
            dict.ElementType.FullName == "System.Collections.Generic.Dictionary`2" &&
            dict.GenericArguments[0].MetadataType == MetadataType.String &&
            patcher.Methods.Any(m => m.Name == "FixTilesheetReference" && m.HasBody &&
                m.Body.Instructions.Any(i => i.Operand == packs)))
        {
            var lookup = Predicate(patcher, "__StarDuo_UnmappedTexture");
            lookup.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            il = lookup.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldsfld, packs);
            il.Emit(OpCodes.Call, module.ImportReference(typeof(SpriteOverrideLookup).GetMethod(nameof(SpriteOverrideLookup.Unmapped))!));
            il.Emit(OpCodes.Ret);
        }
        return true;
    }

    // This exact Toolkit postfix ignores every file except two suffixes. Keep
    // its full loop (including ordering and exception handling) on a hit.
    private static void NarrowToolkitScan(ModuleDefinition module)
    {
        var hook = module.GetType("PyTKLite.PyTKLiteMod")?.Methods.SingleOrDefault(m =>
            m.Name == "LoadRawImageData" && m.IsStatic && m.HasBody && m.Parameters.Count == 2);
        if (hook == null) return;
        var calls = hook.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { FullName: "System.IO.FileInfo[] System.IO.DirectoryInfo::GetFiles()" }).ToArray();
        if (calls.Length != 1) return;
        var scan = typeof(ToolkitTextureFiles).GetMethod(nameof(ToolkitTextureFiles.ForImage))!;
        calls[0].OpCode = OpCodes.Call;
        calls[0].Operand = module.ImportReference(scan);
    }

    private static bool BindAnimationObserver(ModuleDefinition module)
    {
        var type = module.GetType("ContentPatcherAnimations.Patches.SpriteBatchPatcher");
        const string marker = "__StarDuo_TrackSource";
        if (type == null || type.Fields.Any(f => f.Name == marker)) return false;
        var after = type.Methods.SingleOrDefault(m => m.IsStatic && m.Name == "After_Draw" && m.HasBody &&
            m.ReturnType.MetadataType == MetadataType.Void && m.Parameters.Count == 2 &&
            m.Parameters[0].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.Texture2D&" &&
            m.Parameters[1].ParameterType.FullName == "System.Nullable`1<Microsoft.Xna.Framework.Rectangle>&");
        if (after == null || !after.Body.Instructions.Any(i => i.Operand is MethodReference
            { Name: "Track", DeclaringType.FullName: "ContentPatcherAnimations.Framework.AssetDrawTracker" })) return false;
        var parse = after.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { FullName: "StardewModdingAPI.IAssetName StardewModdingAPI.IGameContentHelper::ParseAssetName(System.String)" });
        if (parse == null) return false;
        BindRepeatedDraws(module,after,parse);
        parse.OpCode = OpCodes.Call;
        parse.Operand = module.ImportReference(typeof(AnimationDrawNames).GetMethod(nameof(AnimationDrawNames.Read))!);
        type.Fields.Add(new FieldDefinition(marker, FieldAttributes.Assembly | FieldAttributes.Literal |
            FieldAttributes.Static | FieldAttributes.HasDefault, module.TypeSystem.Boolean) { Constant = true });
        return true;
    }

    // CPA 1.2.4 Track overwrites the tick for this exact asset/area pair.
    // Leave per-screen tracker selection and all SpriteBatch calls intact.
    // Hosts without this kernel retain the original, live observer.
    private static void BindRepeatedDraws(ModuleDefinition module, MethodDefinition after, Instruction parse)
    {
        var kernel=typeof(Microsoft.Xna.Framework.Graphics.Texture2D).Assembly
            .GetType("Microsoft.Xna.Framework.Graphics.HostedAnimationDraws");
        var tracker=module.GetType("ContentPatcherAnimations.Framework.AssetDrawTracker");
        var data=module.GetType("ContentPatcherAnimations.Framework.AssetDrawData");
        var begin=kernel?.GetMethod("Seen");
        if (begin?.GetParameters().Length != 7 || AnimationDrawNames.DisableReuse) return;
        var pending=kernel?.GetNestedType("Pending");
        var commit=pending?.GetMethod("Commit");
        if (tracker==null || data==null || begin==null || commit==null || pending==null ||
            after.Body.HasExceptionHandlers || after.Body.Variables.Count!=2 ||
            after.Body.Variables[1].VariableType!=tracker) return;
        var tick=data.Methods.SingleOrDefault(m=>m.Name=="Track" && m.HasBody)?.Body.Instructions
            .FirstOrDefault(i=>i.OpCode==OpCodes.Ldsfld && i.Operand is FieldReference {Name:"ticks"})?.Operand as FieldReference;
        var invalidators=tracker.Methods.Where(m=>m.HasBody && m.Name is "ForgetExpired" or "OnLocaleChanged").ToArray();
        var store=after.Body.Instructions.SingleOrDefault(i=>i.OpCode==OpCodes.Stloc_1);
        var content=parse.Previous.Previous.Previous.Previous;
        var track=parse.Next.Next.Next;
        if (tick==null || invalidators.Length!=2 || store?.Next?.OpCode!=OpCodes.Ldloc_1 ||
            content.Operand is not MethodReference {Name:"get_GameContent"} getter ||
            parse.Previous.Operand is not MethodReference {Name:"get_Name"} ||
            parse.Next.Next.Operand is not TypeReference area ||
            track.Operand is not MethodReference {Name:"Track"} target || target.DeclaringType!=tracker) return;

        var cache = new FieldDefinition("__StarDuo_Draws",FieldAttributes.Assembly,module.ImportReference(kernel!));
        tracker.Fields.Add(cache);
        foreach (var reset in invalidators)
        {
            var clear=reset.Body.GetILProcessor();
            var first=reset.Body.Instructions.First();
            clear.InsertBefore(first,Instruction.Create(OpCodes.Ldarg_0));
            clear.InsertBefore(first,Instruction.Create(OpCodes.Ldnull));
            clear.InsertBefore(first,Instruction.Create(OpCodes.Stfld,cache));
        }

        var body=after.Body;
        var helper=new VariableDefinition(getter.ReturnType);
        var name=new VariableDefinition(module.TypeSystem.String);
        var ticket=new VariableDefinition(module.ImportReference(pending));
        body.Variables.Add(helper);
        body.Variables.Add(name);
        body.Variables.Add(ticket);
        body.SimplifyMacros();
        var state=body.Variables[1];
        var il=body.GetILProcessor();
        // Save the exact inputs already evaluated by After_Draw. The stack
        // is empty across the new branch, including in the interpreter.
        store!.Next.OpCode=OpCodes.Nop;
        store.Next.Operand=null;
        void Add(Instruction op) => il.InsertBefore(parse,op);
        Add(il.Create(OpCodes.Stloc,name));
        Add(il.Create(OpCodes.Stloc,helper));
        Add(il.Create(OpCodes.Ldloc,state));
        Add(il.Create(OpCodes.Ldflda,cache));
        Add(il.Create(OpCodes.Ldloc,helper));
        Add(il.Create(OpCodes.Ldloc,name));
        Add(il.Create(OpCodes.Ldarg,after.Parameters[1]));
        Add(il.Create(OpCodes.Ldobj,area));
        Add(il.Create(OpCodes.Ldsfld,tick));
        Add(il.Create(OpCodes.Ldsfld, module.ImportReference(
            typeof(AnimationDrawNames).GetField(nameof(AnimationDrawNames.LocaleScope))!)));
        Add(il.Create(OpCodes.Ldloca,ticket));
        Add(il.Create(OpCodes.Call,module.ImportReference(begin)));
        Add(il.Create(OpCodes.Brtrue,body.Instructions.Last()));
        Add(il.Create(OpCodes.Ldloc,state));
        Add(il.Create(OpCodes.Ldloc,helper));
        Add(il.Create(OpCodes.Ldloc,name));
        var tail=track.Next;
        il.InsertBefore(tail,il.Create(OpCodes.Ldloca,ticket));
        il.InsertBefore(tail,il.Create(OpCodes.Call,module.ImportReference(commit)));
        body.OptimizeMacros();
    }

    // Geode Preview 1.0.3. Leave the first (mystery box) call, stats,
    // offset, custom icons, stack and museum checks entirely with the Mod.
    private static bool PreparePreview(ModuleDefinition module)
    {
        var get = module.GetType("GeodePreview.Patches")?.Methods.SingleOrDefault(m => m.Name == "getTreasure");
        var read = Type.GetType("StarDuo.ModRuntime.GeodePreviewBridge, StarDuo.ModRuntime")?.GetMethod("TryRead");
        if (read == null || get is not { IsStatic:true, HasBody:true } ||
            get.ReturnType.FullName != "StardewValley.Item" || get.Parameters.Count != 1) return false;
        var calls = get.Body.Instructions.Where(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference
            { FullName:"StardewValley.Item StardewValley.Utility::getTreasureFromGeode(StardewValley.Item)" }).ToArray();
        if (calls.Length != 2 || calls[1].Previous.OpCode != OpCodes.Ldarg_0 ||
            calls[1].Previous.Previous.Operand is not MethodReference { Name:"set_GeodesCracked" }) return false;

        var icon = new VariableDefinition(module.TypeSystem.Object);
        get.Body.Variables.Add(icon);
        var il = get.Body.GetILProcessor();
        var original = calls[1];
        void Add(Instruction word) => il.InsertBefore(original, word);
        Add(il.Create(OpCodes.Dup));
        Add(il.Create(OpCodes.Ldloca,icon));
        Add(il.Create(OpCodes.Call,module.ImportReference(read)));
        Add(il.Create(OpCodes.Brfalse,original));
        Add(il.Create(OpCodes.Pop));
        Add(il.Create(OpCodes.Ldloc,icon));
        Add(il.Create(OpCodes.Castclass,get.ReturnType));
        Add(il.Create(OpCodes.Br,original.Next));
        return true;
    }

    // Visible Artifact Spots 1.2.0 formats every rock's description before
    // checking its settings. An empty description cannot change the answer if
    // every consumer is disabled. Leave all highlight and drawing code intact.
    private static bool SkipUnusedDescription(ModuleDefinition module)
    {
        var type = module.GetType("VisibleArtifactSpots.ModEntry");
        var method = type?.Methods.FirstOrDefault(m => m.Name == "ShouldHighlightObject" && m.HasBody);
        var config = type?.Fields.FirstOrDefault(f => f.Name == "config" && !f.IsStatic);
        var skip = Type.GetType("StarDuo.ModRuntime.DebrisCapacity, StarDuo.ModRuntime")?
            .GetMethod("SkipUnusedOreDescription", new[] { typeof(object) });
        if (method == null || config == null || skip == null || !skip.IsStatic ||
            skip.ReturnType != typeof(bool) || method.IsStatic || method.Parameters.Count != 1 ||
            method.Parameters[0].ParameterType.FullName != "StardewValley.Object") return false;
        var body = method.Body.Instructions;
        var first = body.FirstOrDefault();
        if (first?.OpCode != OpCodes.Ldarg_1 || first.Next?.OpCode != OpCodes.Callvirt ||
            first.Next.Operand is not MethodReference { Name: "getDescription", ReturnType.FullName: "System.String" }
            || first.Next.Next?.OpCode != OpCodes.Stloc_0) return false;
        string[] ores = { "Copper", "Iron", "Gold", "Iridium", "Radioactive", "Cinder" };
        var readers = body.Where(i => i.OpCode == OpCodes.Ldloc_0).ToArray();
        if (readers.Length != ores.Length) return false;
        var getters = new MethodReference[ores.Length];
        for (int n = 0; n < readers.Length; n++)
        {
            var word = readers[n].Next;
            var branch = word?.Next?.Next;
            if (word?.OpCode != OpCodes.Ldstr || !Equals(word.Operand, ores[n].ToLowerInvariant())
                || word.Next.Operand is not MethodReference { FullName: "System.Boolean System.String::Contains(System.String)" }
                || branch?.OpCode.Code is not (Code.Brfalse_S or Code.Brfalse)
                || branch.Next?.Next?.Operand != config || branch.Next.Next.Next?.Operand is not MethodReference get ||
                get.Name != "get_Highlight" + ores[n] + "Nodes" || get.DeclaringType != config.FieldType ||
                get.ReturnType.MetadataType != MetadataType.Boolean || get.HasParameters) return false;
            getters[n] = get;
        }
        var il = method.Body.GetILProcessor();
        void Add(Instruction i) => il.InsertBefore(first, i);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, config));
        Add(il.Create(OpCodes.Brfalse, first));
        foreach (var getter in getters)
        {
            Add(il.Create(OpCodes.Ldarg_0));
            Add(il.Create(OpCodes.Ldfld, config));
            Add(il.Create(OpCodes.Callvirt, getter));
            Add(il.Create(OpCodes.Brtrue, first));
        }
        Add(il.Create(OpCodes.Ldarg_1));
        Add(il.Create(OpCodes.Call, module.ImportReference(skip)));
        Add(il.Create(OpCodes.Brfalse, first));
        Add(il.Create(OpCodes.Ldstr, ""));
        Add(il.Create(OpCodes.Br, first.Next.Next));
        return true;
    }

    // NPC Map Locations walks all characters, including monsters. This exact
    // SpaceCore postfix can only clear the live Harmony result. Keep the
    // original NPC call, all other patches, and the asset lookup/stack check
    // whenever the result reaching SpaceCore is true.
    private static void GuardMarriagePostfix(ModuleDefinition module)
    {
        var patch = module.GetType("SpaceCore.Patches.NpcIsMarriedNotReallyInSomeCasesPatch")
            ?.Methods.FirstOrDefault(m => m.Name == "Postfix" && m.IsStatic && m.HasBody);
        if (patch == null || patch.ReturnType.MetadataType != MetadataType.Void ||
            patch.Parameters.Count != 2 || patch.Parameters[0].ParameterType.FullName != "StardewValley.NPC" ||
            patch.Parameters[1].Name != "__result" || patch.Parameters[1].ParameterType.FullName != "System.Boolean&" ||
            patch.Body.HasExceptionHandlers) return;

        var body = patch.Body.Instructions;
        if (body.Count < 4 || body[0].OpCode != OpCodes.Ldsfld ||
            body[1].Operand is not "spacechase0.SpaceCore/NpcExtensionData" ||
            body.Count(i => i.OpCode == OpCodes.Ldarg_1) != 1 ||
            !body.Any(i => i.OpCode == OpCodes.Ldarg_1 && i.Next?.OpCode == OpCodes.Ldc_I4_0 &&
                i.Next.Next?.OpCode == OpCodes.Stind_I1)) return;

        var il = patch.Body.GetILProcessor();
        var start = body[0];
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(start, il.Create(OpCodes.Ldind_U1));
        il.InsertBefore(start, il.Create(OpCodes.Brtrue_S, start));
        il.InsertBefore(start, il.Create(OpCodes.Ret));
    }

    // Reuse the verified SpaceCore image gate above. Keep the original
    // Harmony prefixes and their live dictionaries, including the two
    // different choices of qualified vs. unqualified lookup key.
    private static void OptimizeSpaceCoreCurrencyChecks(ModuleDefinition module)
    {
        var helper = Type.GetType("StarDuo.ModRuntime.DebrisCapacity, StarDuo.ModRuntime")?
            .GetMethod("HasObjectPrefix", new[] { typeof(string), typeof(string) });
        if (helper == null || !helper.IsStatic || helper.ReturnType != typeof(bool)) return;
        Instruction? Site(string suffix)
        {
            var type = module.GetType("SpaceCore.VanillaAssetExpansion.FarmerAlwaysAcceptVirtualCurrencyPatch" + suffix);
            var method = type?.Methods.FirstOrDefault(m => m.Name == "Prefix" && m.IsStatic && m.HasBody);
            return method?.Body.Instructions.FirstOrDefault(i => i.OpCode == OpCodes.Callvirt &&
                i.Operand is MethodReference { FullName: "System.Boolean System.String::StartsWith(System.String)" } &&
                i.Previous?.OpCode == OpCodes.Ldstr && i.Previous.Operand is "(O)" &&
                i.Next?.OpCode.Code is Code.Brfalse or Code.Brfalse_S);
        }
        if (Site("1") is not { } item || Site("2") is not { } id) return;
        var comparison = module.ImportReference(helper);
        item.OpCode = id.OpCode = OpCodes.Call;
        item.Operand = id.Operand = comparison;
    }

    // Both DSS prefixes start with the same lookup. On a miss it may remember
    // the texture name, so execute that exact lookup, even for empty packs.
    // On a hit the lookup is read-only and the full chain owns replacement.
    private static bool AddDoubleSizePredicate(ModuleDefinition module)
    {
        var owner = module.GetType("DSS.HarmonyPatches");
        var lookup = owner?.Methods.SingleOrDefault(m => m.Name == "TryGetDrawData" && m.IsStatic && m.HasBody);
        var registry = owner?.Fields.SingleOrDefault(f => f.Name == "registry" && f.IsStatic);
        if (owner == null || registry == null || lookup == null || lookup.Parameters.Count != 3 ||
            lookup.ReturnType.MetadataType != MetadataType.Boolean ||
            lookup.Parameters[0].ParameterType.FullName != "Microsoft.Xna.Framework.Graphics.Texture2D" ||
            lookup.Parameters[1].ParameterType is not ByReferenceType definition ||
            lookup.Parameters[2].ParameterType is not ByReferenceType scaled ||
            owner.Methods.Any(m => m.Name == "__StarDuo_DssIdle")) return false;

        var idle = Predicate(owner, "__StarDuo_DssIdle");
        idle.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        idle.Body.InitLocals = true;
        var found = new VariableDefinition(definition.ElementType);
        var texture = new VariableDefinition(scaled.ElementType);
        idle.Body.Variables.Add(found);
        idle.Body.Variables.Add(texture);
        var il = idle.Body.GetILProcessor();
        var start = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldsfld, registry);
        il.Emit(OpCodes.Brtrue_S, start);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(start);
        il.Emit(OpCodes.Castclass, lookup.Parameters[0].ParameterType);
        il.Emit(OpCodes.Ldloca, found);
        il.Emit(OpCodes.Ldloca, texture);
        il.Emit(OpCodes.Call, lookup);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        return true;
    }

    internal static MethodDefinition Predicate(TypeDefinition owner, string name)
    {
        var method = new MethodDefinition(name, MethodAttributes.Static | MethodAttributes.Assembly |
            MethodAttributes.HideBySig, owner.Module.TypeSystem.Boolean);
        owner.Methods.Add(method);
        return method;
    }
}

public static class ToolkitTextureFiles
{
    // Keep the per-name predicate in the compiled host. Other hosts use
    // the original API, as does a directory with any possible sidecar.
    public static FileInfo[] ForImage(DirectoryInfo directory) =>
        AppContext.GetData("StarDuo.ToolkitSidecars") is Func<DirectoryInfo, bool> scan && !scan(directory)
            ? Array.Empty<FileInfo>()
            : directory.GetFiles();
}

public static class SpriteOverrideLookup
{
    public static bool Unmapped(object texture, System.Collections.IDictionary? overrides)
    {
        if (overrides == null || texture is not Microsoft.Xna.Framework.Graphics.Texture2D sheet ||
            sheet.GetType() != typeof(Microsoft.Xna.Framework.Graphics.Texture2D)) return false;
        if (overrides.Count == 0) return true;
        var name = sheet.Name;
        // Use the live dictionary's own comparer. Never cache a negative
        // result, even within one tick or when the item count is unchanged.
        return name == null || !overrides.Contains(name);
    }
}

// Content Patcher Animations still observes every completed draw. Only reuse
// the last immutable asset name, never a texture, helper, tracker, tick or area.
public static class AnimationDrawNames
{
    // Read once at launch. "310" keeps the old undotted-only path, "off"
    // disables duplicate Track suppression without changing the draw chain.
    private static readonly string? Mode = Environment.GetEnvironmentVariable("STARDUO_ANIMATION_REUSE");
    internal static bool DisableReuse => Mode == "off";

    // Referenced by the verified observer's IL. A fresh opaque token means
    // pending draws and parsed names cannot leak across language maps.
    public static object? LocaleScope;
    internal static void InvalidateLocales()
    {
        if (Mode is not ("310" or "off")) LocaleScope = new object();
    }

    [ThreadStatic] private static WeakReference<IGameContentHelper>? lastHelper;
    [ThreadStatic] private static object? lastScope;
    [ThreadStatic] private static string? lastName;
    [ThreadStatic] private static IAssetName? lastParsed;

    public static IAssetName Read(IGameContentHelper helper, string raw)
    {
        // The pinned parser only consults the mutable locale table after '.'.
        var scope = LocaleScope;
        if (helper.GetType() != typeof(ModHelpers.GameContentHelper) ||
            string.IsNullOrWhiteSpace(raw) || raw.Length > 256 || (scope == null && raw.Contains('.')))
            return helper.ParseAssetName(raw);
        if (lastScope == scope && raw == lastName && lastParsed != null &&
            (scope == null || (lastHelper != null && lastHelper.TryGetTarget(out var source) && source == helper)))
            return lastParsed;
        var parsed = helper.ParseAssetName(raw);
        if (scope != null)
        {
            if (lastHelper == null) lastHelper = new(helper);
            else lastHelper.SetTarget(helper);
        }
        lastScope = scope;
        lastName = raw;
        lastParsed = parsed;
        return parsed;
    }
}
