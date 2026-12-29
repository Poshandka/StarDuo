using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;
using StardewModdingAPI.Framework.ModLoading;
using Observer = ContentPatcherAnimations.Patches.SpriteBatchPatcher;
using SDVRadiance;
using System.Runtime.CompilerServices;
using MethodInfo = System.Reflection.MethodInfo;
using Assembly = System.Reflection.Assembly;

internal static class DrawHookChecks
{
    private record Patch(MethodInfo PatchMethod);
    private sealed class Info(Patch[] before, Patch last)
    {
        public Patch[] prefixes = before, finalizers = [last];
        public Patch[] postfixes = [], transpilers = [], innerprefixes = [], innerpostfixes = [];
    }
    private sealed class CustomTexture : Texture2D { }
    private static Patch Hook(Type type, string name) => new(type.GetMethod(name)!);

    // Exercise the real generated managed entry and its exception-safe
    // fallback, rather than just invoking a copy of the selection logic.
    private static Type Build(bool tile, bool forward = false, bool destination = false)
    {
        string name = tile ? "xTile" : "MonoGame.Framework";
        using var dll = AssemblyDefinition.CreateAssembly(new(name, new Version(1,0)), name, ModuleKind.Dll);
        var m = dll.MainModule;
        TypeDefinition Add(string ns, string id)
        {
            var type = new TypeDefinition(ns, id, TypeAttributes.Public, m.TypeSystem.Object);
            m.Types.Add(type);
            return type;
        }
        var owner = tile ? Add("xTile.Display", "XnaDisplayDevice") : Add("Microsoft.Xna.Framework.Graphics", "SpriteBatch");
        var tileType = tile ? Add("xTile.Tiles", "Tile") : null;
        var offset = tile ? Add("xTile.Dimensions", "Location") : null;
        var texture = m.ImportReference(typeof(Texture2D));
        var vec = m.ImportReference(typeof(Vector2));
        var value = m.TypeSystem.Single;
        foreach (bool vector in tile ? new[] { false } : forward ? new[] { true, false } : new[] { false, true })
        {
            TypeReference[] args = tile ? [tileType!, offset!, value] :
                [texture, vec, m.ImportReference(typeof(Rectangle?)), value, value, vec, vector ? vec : value, value, value];
            if (destination)
            {
                args = [texture, m.ImportReference(typeof(Rectangle)), m.ImportReference(typeof(Rectangle?)),
                    value, value, vec, value, value];
                if (!vector) args = args[..4];
            }
            var draw = new MethodDefinition(tile ? "DrawTile" : "Draw", MethodAttributes.Public, m.TypeSystem.Void);
            owner.Methods.Add(draw);
            draw.MetadataToken = new MetadataToken(TokenType.Method, (uint)owner.Methods.Count);
            foreach (var t in args) draw.Parameters.Add(new ParameterDefinition(t));
            var body = draw.Body.GetILProcessor();
            if (forward && vector)
            {
                var sent = new FieldDefinition("ScaleSent", FieldAttributes.Static | FieldAttributes.Public, vec);
                owner.Fields.Add(sent);
                body.Emit(OpCodes.Ldarg_S, draw.Parameters[6]);
                body.Emit(OpCodes.Stsfld, sent);
            }
            else if (forward)
            {
                var local = new VariableDefinition(vec);
                draw.Body.Variables.Add(local);
                body.Emit(OpCodes.Ldloca_S, local);
                body.Emit(OpCodes.Ldarg_S, draw.Parameters[6]);
                body.Emit(OpCodes.Ldarg_S, draw.Parameters[6]);
                body.Emit(OpCodes.Call, m.ImportReference(typeof(Vector2).GetConstructor([typeof(float), typeof(float)])!));
                body.Emit(OpCodes.Ldarg_0);
                body.Emit(OpCodes.Ldarg_1);
                body.Emit(OpCodes.Ldarg_2);
                body.Emit(OpCodes.Ldarg_3);
                for (int i = 3; i < 9; i++)
                    if (i == 6) body.Emit(OpCodes.Ldloc_0);
                    else body.Emit(OpCodes.Ldarg_S, draw.Parameters[i]);
                body.Emit(OpCodes.Call, owner.Methods.First(m => m.Name == "Draw"));
            }
            body.Emit(OpCodes.Ret);
            var hook = new MethodDefinition(vector ? "Vector" : "Scalar", MethodAttributes.Public | MethodAttributes.Static, m.TypeSystem.Void);
            owner.Methods.Add(hook);
            hook.Parameters.Add(new ParameterDefinition(owner));
            foreach (var t in args) hook.Parameters.Add(new ParameterDefinition(t));
            var il = hook.Body.GetILProcessor();
            il.Emit(OpCodes.Ldstr, "hook");
            il.Emit(OpCodes.Newobj, m.ImportReference(typeof(ApplicationException).GetConstructor([typeof(string)])!));
            il.Emit(OpCodes.Throw);
            PreparedEntry.Add(draw, m.ImportReference(typeof(OriginalBodyAttribute).GetConstructors().Single()),
                m.ImportReference(typeof(CompilerGeneratedAttribute).GetConstructors().Single()));
        }
        using var stream = new MemoryStream();
        dll.Write(stream);
        return Assembly.Load(stream.ToArray()).GetType(owner.FullName)!;
    }

    private static bool Patched(MethodInfo method, object? first, float? scale = null, Rectangle? area = null)
    {
        var args = new object?[method.GetParameters().Length];
        args[0] = first;
        if (area.HasValue) args[2] = area;
        if (scale.HasValue) args[6] = scale.Value;
        try { method.Invoke(RuntimeHelpers.GetUninitializedObject(method.DeclaringType!), args); return false; }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is ApplicationException { Message: "hook" })
        { return true; }
    }

    internal static void Run(Action<bool, string> check)
    {
        ToolkitFileChecks.Run(check);
        var owner = Build(false);
        var texture = new Texture2D();
        var observer = Hook(typeof(Observer), "After_Draw");
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_SPACE_DLL") is { Length: > 0 } spaceFile)
        {
            var bytes = File.ReadAllBytes(spaceFile);
            using var mod = ModuleDefinition.ReadModule(new MemoryStream(bytes));
            SpriteDrawCompatibility.RecordInput(mod, bytes);
            check(SpriteDrawCompatibility.TryApply("spacechase0.SpaceCore", mod, "1.28.4") &&
                mod.GetType("SpaceCore.Patches.SpriteBatchPatcher").Methods.Any(m => m.Name == "__StarDuo_UnmappedTexture"),
                "verified SpaceCore outer lookup");
            const string id = "spacechase0.SpaceCore";
            static MethodDefinition Marriage(ModuleDefinition m) => m
                .GetType("SpaceCore.Patches.NpcIsMarriedNotReallyInSomeCasesPatch")
                .Methods.Single(x => x.Name == "Postfix");
            bool enabled = Environment.GetEnvironmentVariable("STARDUO_NPC_MARKERS") != "legacy";
            var body = Marriage(mod).Body.Instructions;
            check(enabled
                ? body[0].OpCode == OpCodes.Ldarg_1 && body[1].OpCode == OpCodes.Ldind_U1 &&
                  body[2].OpCode == OpCodes.Brtrue_S && body[2].Operand == body[4] &&
                  body[3].OpCode == OpCodes.Ret && body[4].OpCode == OpCodes.Ldsfld
                : body[0].OpCode == OpCodes.Ldsfld, "live SpaceCore marriage result guard");
            using var old = ModuleDefinition.ReadModule(new MemoryStream(bytes));
            SpriteDrawCompatibility.RecordInput(old, bytes);
            check(SpriteDrawCompatibility.TryApply(id, old, "1.28.5") &&
                Marriage(old).Body.Instructions[0].OpCode == OpCodes.Ldsfld,
                "version mismatch preserves original marriage postfix");
            using var repack = ModuleDefinition.ReadModule(new MemoryStream(bytes));
            SpriteDrawCompatibility.RecordInput(repack, [.. bytes, 0]);
            check(!SpriteDrawCompatibility.TryApply(id, repack, "1.28.4") &&
                Marriage(repack).Body.Instructions[0].OpCode == OpCodes.Ldsfld,
                "repacked SpaceCore keeps the original even with the same MVID");
        }
        if (Environment.GetEnvironmentVariable("STARDUO_TEST_ANIMATIONS_DLL") is { Length: > 0 } input)
        {
            const string id = "spacechase0.ContentPatcherAnimations";
            var bytes = File.ReadAllBytes(input);
            using var mod = ModuleDefinition.ReadModule(new MemoryStream(bytes));
            SpriteDrawCompatibility.RecordInput(mod, bytes);
            check(SpriteDrawCompatibility.TryApply(id, mod), "verified animation observer");
            var original = mod.GetType(typeof(Observer).FullName).Methods.Single(m => m.Name == "After_Draw");
            check(original.Body.Instructions.Count(i => i.Operand is MethodReference { Name: "Track" }) == 1 &&
                original.Body.Instructions.Count(i => i.Operand is MethodReference { Name: "Read",
                    DeclaringType.FullName: "StardewModdingAPI.Framework.ModLoading.AnimationDrawNames" }) == 1,
                "live animation observer preserved");
            int expected = AnimationDrawNames.DisableReuse ? 0 : 1;
            check(original.Body.Instructions.Count(i=>i.Operand is MethodReference {Name:"Seen"})==expected &&
                original.Body.Instructions.Count(i=>i.Operand is FieldReference {Name:"LocaleScope"})==expected &&
                original.Body.Instructions.Count(i=>i.Operand is MethodReference {Name:"Commit"})==expected,
                "only successful draws are reusable");
            using var snapshot = new MemoryStream();
            mod.Write(snapshot);
            using var rewritten=ModuleDefinition.ReadModule(new MemoryStream(snapshot.ToArray()));
            var tracker=rewritten.GetType("ContentPatcherAnimations.Framework.AssetDrawTracker");
            check(tracker.Methods.Count(m=>m.HasBody && m.Body.Instructions.Any(i=>
                i.OpCode==OpCodes.Stfld && i.Operand is FieldReference {Name:"__StarDuo_Draws"}))==2*expected,
                "language and expiry invalidate pending draws");
            using var changed = ModuleDefinition.ReadModule(new MemoryStream(bytes));
            SpriteDrawCompatibility.RecordInput(changed, [.. bytes, 0]);
            check(!SpriteDrawCompatibility.TryApply(id, changed), "repack with matching MVID stays on Harmony");
        }
        var rect = new Rectangle(2, 3, 5, 6);
        var helper = new StardewModdingAPI.Framework.ModHelpers.GameContentHelper();
        HostedAnimationDraws cache=null!, other=null!;
        object? scope=null;
        bool Track(string name,Rectangle? area,int tick,bool ok=true)
        {
            bool seen=HostedAnimationDraws.Seen(ref cache,helper,name,area,tick,scope!,out var pending);
            if(ok) pending.Commit();
            return seen;
        }
        check(!Track("Sea",rect,1,false) && !Track("Sea",rect,1) && Track("Sea",rect,1),"commit only after success");
        check(!Track("Sea",null,1) && !Track("Sea",rect,2) && !Track("Sea",new Rectangle(1,3,5,6),2),
            "whole sprite, different tick and area never alias");
        check(!Track("Sea.zh",rect,2) && !Track("Sea.zh",rect,2) && !Track("sea",rect,2),"live locale and exact name");
        check(!HostedAnimationDraws.Seen(ref other,helper,"sea",rect,2,scope!,out _),"other screen");
        cache=null!;
        check(!Track("sea",rect,2),"expired state");
        var asset = AnimationDrawNames.Read(helper, "Tiles/Farm");
        check(ReferenceEquals(asset, AnimationDrawNames.Read(helper, "Tiles/Farm")), "adjacent unlocalized draws");
        check(!ReferenceEquals(asset, AnimationDrawNames.Read(helper, "Tiles/farm")), "texture name changed");
        check(!ReferenceEquals(AnimationDrawNames.Read(helper, "Farm.zh"), AnimationDrawNames.Read(helper, "Farm.zh")),
            "locale-dependent names parsed live");
        AnimationDrawNames.InvalidateLocales();
        scope = AnimationDrawNames.LocaleScope;
        bool scoped = Environment.GetEnvironmentVariable("STARDUO_ANIMATION_REUSE") is not ("310" or "off");
        check((scope != null)==scoped, "opt-out preserves legacy parser");
        const string raw = "Maps/Spring.zh-CN";
        var localized = AnimationDrawNames.Read(helper, raw);
        check(ReferenceEquals(localized,AnimationDrawNames.Read(helper,raw))==scoped, "scoped parser");
        check(!Track(raw,rect,4,false) && !Track(raw,rect,4) && Track(raw,rect,4)==scoped,
            "same exact locale, successful Track only");
        check(!Track("Maps/Spring",rect,4) && !Track("Maps/Spring.ja-JP",rect,4) &&
            !Track(raw,null,4) && !Track(raw,rect,5), "no alias across name, locale, area or tick");
        var helper2 = new StardewModdingAPI.Framework.ModHelpers.GameContentHelper();
        check(!ReferenceEquals(localized,AnimationDrawNames.Read(helper2,raw)) &&
            !HostedAnimationDraws.Seen(ref cache,helper2,raw,rect,5,scope!,out _),"content helper isolation");
        check(!HostedAnimationDraws.Seen(ref cache,helper,raw,rect,6,scope!,out var late),"uncommitted draw");
        AnimationDrawNames.InvalidateLocales();
        scope=AnimationDrawNames.LocaleScope;
        check(!Track(raw,rect,5) && !Track(raw,rect,6,false), "new language table in same tick");
        late.Commit();
        check(!Track(raw,rect,6) && Track(raw,rect,6)==scoped,"late completion discarded");
        var fresh = AnimationDrawNames.Read(helper,raw);
        AnimationDrawNames.InvalidateLocales();
        check(!ReferenceEquals(fresh,AnimationDrawNames.Read(helper,raw)), "parsed name invalidates");
        var space = typeof(SpaceCore.Patches.SpriteBatchPatcher);
        var recorder = typeof(SpriteDrawRecorder);
        Info Chain(MethodInfo draw)
        {
            bool vector = draw.GetParameters()[6].ParameterType == typeof(Vector2);
            var first = new List<Patch> {
                Hook(recorder, vector ? "DrawVectorScale_Prefix" : "DrawFloatScale_Prefix"),
                Hook(typeof(LocationDrawHook), "SpriteBatchDrawAsAsked_Prefix"),
                Hook(typeof(LocationDrawHook), vector ? "SpriteBatchDrawVectorScale_Prefix" : "SpriteBatchDraw_Prefix"),
                Hook(space, vector ? "Before_Draw_3" : "Before_Draw_4"),
                new(typeof(PyTKLite.OvSpritebatchNew).GetMethods().Single(m =>
                    m.Name == "Draw" && m.GetParameters().Length == 10 && m.GetParameters()[7].ParameterType == draw.GetParameters()[6].ParameterType))
            };
            if (vector) first.Add(Hook(typeof(SheetUpscaler), "DrawVectorScale_Prefix"));
            return new Info(first.ToArray(), Hook(recorder, "Draw_Finalizer"));
        }
        foreach (var draw in owner.GetMethods().Where(m => m.Name == "Draw"))
        {
            bool vector = draw.GetParameters()[6].ParameterType == typeof(Vector2);
            var callback = owner.GetMethod(vector ? "Vector" : "Scalar")!;
            var info = Chain(draw);
            var first = info.prefixes.ToList();
            void Install() => ManagedDetours.InstallPatched(draw, callback, info);
            Install();
            check(!Patched(draw, texture), "plain, inactive draw");
            check(Patched(draw, new CustomTexture()) && Patched(draw, null), "toolkit draw");
            LocationDrawHook.Recording = true;
            check(Patched(draw, texture), "live recorder");
            LocationDrawHook.Recording = false;
            SpaceCore.Patches.SpriteBatchPatcher.Overrides = true;
            check(Patched(draw, texture), "live content override");
            SpaceCore.Patches.SpriteBatchPatcher.Overrides = false;
            check(!Patched(draw, texture), "idle again, no reinstallation");
            info.postfixes = [observer];
            Install();
            Observer.Count = 0;
            check(!Patched(draw, texture, area: rect) && Observer.Count == 1 &&
                Observer.Area == rect && Observer.Texture == texture, "verified animation after draw");
            check(!Patched(draw, texture) && Observer.Count == 2 && Observer.Area == null, "whole sheet animation");
            var overrides = SpaceCore.Patches.SpriteBatchPatcher.Packs;
            overrides.Add("Doors", 1);
            texture.Name = "Town";
            check(!Patched(draw, texture) && Observer.Count == 3, "unrelated override");
            overrides.Remove("Doors");
            overrides.Add("town", 1);
            check(Patched(draw, texture) && Observer.Count == 3, "live replacement with custom comparer");
            texture.Name = "Town2";
            check(!Patched(draw, texture) && Observer.Count == 4, "renamed texture");
            texture.Name = null;
            overrides.Clear();
            Observer.Count = 2;
            LocationDrawHook.Recording = true;
            check(Patched(draw, texture) && Observer.Count == 2, "animated recording dispatch");
            LocationDrawHook.Recording = false;
            check(Patched(draw, new CustomTexture()) && Observer.Count == 2, "animated proxy dispatch");
            info.postfixes = [observer, observer];
            Install();
            check(Patched(draw, texture), "duplicate animation hook");
            info.postfixes = [first[0]];
            Install();
            check(Patched(draw, texture), "foreign postfix");
            info.postfixes = [];
            info.prefixes = [.. first, first[0]];
            Install();
            check(Patched(draw, texture), "duplicate or extra prefix");
            info.prefixes = first.ToArray();
            info.finalizers = [];
            Install();
            check(Patched(draw, texture), "missing guard finalizer");
        }
        var pair = Build(false, true);
        var uniform = pair.GetMethods().Single(m => m.Name == "Draw" && m.GetParameters()[6].ParameterType == typeof(float));
        var scaled = pair.GetMethods().Single(m => m.Name == "Draw" && m.GetParameters()[6].ParameterType == typeof(Vector2));
        ManagedDetours.InstallPatched(uniform, pair.GetMethod("Scalar")!, Chain(uniform));
        var infoPair = Chain(scaled);
        void UpdateVector() => ManagedDetours.InstallPatched(scaled, pair.GetMethod("Vector")!, infoPair);
        UpdateVector();
        LocationDrawHook.Tests = 0;
        check(!Patched(uniform, texture, 2.75f) && LocationDrawHook.Tests == 1 &&
            (Vector2)pair.GetField("ScaleSent")!.GetValue(null)! == new Vector2(2.75f, 2.75f), "one guard, both scale axes");
        LocationDrawHook.Watching = true;
        check(Patched(uniform, texture), "vector pixel inspector remains active");
        LocationDrawHook.Watching = false;
        check(Patched(uniform, new CustomTexture()), "paired custom texture");
        infoPair.prefixes = [.. infoPair.prefixes, infoPair.prefixes[0]];
        UpdateVector();
        check(Patched(uniform, texture), "new vector hook invalidates earlier pair");
        var tracked = Chain(uniform);
        tracked.postfixes = [observer];
        infoPair = Chain(scaled);
        infoPair.postfixes = [observer];
        ManagedDetours.InstallPatched(uniform, pair.GetMethod("Scalar")!, tracked);
        UpdateVector();
        Observer.Count = 0;
        check(!Patched(uniform, texture, 2.75f, rect) && Observer.Count == 2 && Observer.Area == rect,
            "scalar and vector both retain their animation observers");
        infoPair.transpilers = [observer];
        UpdateVector();
        check(Patched(uniform, texture) && Observer.Count == 2, "failed nested draw does not notify");

        owner = Build(false, destination: true);
        foreach (var draw in owner.GetMethods().Where(m => m.Name == "Draw"))
        {
            bool full = draw.GetParameters().Length == 8;
            var callback = owner.GetMethod(full ? "Vector" : "Scalar")!;
            var info = new Info([
                Hook(space, full ? "Before_Draw_1" : "Before_Draw_2"),
                Hook(typeof(SheetUpscaler), full ? "DrawDestination_Prefix" : "DrawShortDestination_Watch"),
                new(typeof(PyTKLite.OvSpritebatchNew).GetMethods().Single(m =>
                    m.Name == "Draw" && m.GetParameters().Length == draw.GetParameters().Length + 1))
            ], Hook(recorder, "Draw_Finalizer"));
            if (full) info.prefixes = [.. info.prefixes, Hook(recorder, "DrawDestination_Prefix")];
            else info.finalizers = [];
            void Install() => ManagedDetours.InstallPatched(draw, callback, info);
            Install();
            check(!Patched(draw, texture), "idle destination");
            check(Patched(draw, new CustomTexture()), "custom texture on destination");
            LocationDrawHook.Watching = true;
            check(Patched(draw, texture), "destination inspector");
            LocationDrawHook.Watching = false;
            if (full)
            {
                LocationDrawHook.Recording = true;
                check(Patched(draw, texture), "destination recorder");
                LocationDrawHook.Recording = false;
            }
            SpaceCore.Patches.SpriteBatchPatcher.Overrides = true;
            check(Patched(draw, texture), "destination tilesheet override");
            SpaceCore.Patches.SpriteBatchPatcher.Overrides = false;
            check(!Patched(draw, texture), "destination override cleared");
            info.postfixes = [observer];
            Install();
            Observer.Count = 0;
            check(!Patched(draw, texture, area: rect) && Observer.Count == 1 && Observer.Area == rect, "destination animation");
            info.postfixes = [];
            info.finalizers = full ? [] : [Hook(recorder, "Draw_Finalizer")];
            Install();
            check(Patched(draw, texture), "wrong finalizer chain for destination");
        }

        owner = Build(true);
        var method = owner.GetMethod("DrawTile")!;
        var tileType = method.GetParameters()[0].ParameterType;
        var tile = RuntimeHelpers.GetUninitializedObject(tileType);
        var neighbors = typeof(MapTileNeighbours);
        var filter = Hook(typeof(DynamicShader.Core.Patches.MapTileDrawPatches), "Prefix");
        var tileInfo = new Info([Hook(neighbors, "DrawTile_Prefix"), filter], Hook(neighbors, "DrawTile_Finalizer"));
        void Repatch() => ManagedDetours.InstallPatched(method, owner.GetMethod("Scalar")!, tileInfo);
        Repatch();
        check(!Patched(method, tile) && Patched(method, null), "ordinary tile only");
        MapTileNeighbours.Busy = true;
        check(Patched(method, tile), "tile inspection");
        MapTileNeighbours.Busy = false;
        tileType.GetField("__StarDuo_MayOcclude")!.SetValue(tile, true);
        check(Patched(method, tile), "building occluder");
        tileType.GetField("__StarDuo_MayOcclude")!.SetValue(tile, false);
        tileType.GetField("__StarDuo_ShorePass")!.SetValue(null, true);
        check(Patched(method, tile), "ocean shore pass");
        tileType.GetField("__StarDuo_ShorePass")!.SetValue(null, false);
        tileInfo.prefixes = [filter];
        Repatch();
        check(Patched(method, tile), "orphan finalizer");
        tileInfo.finalizers = [];
        Repatch();
        check(!Patched(method, tile), "single marked filter still supported");
    }
}

namespace Microsoft.Xna.Framework
{
    public readonly record struct Rectangle(int X, int Y, int Width, int Height);
}
namespace SDVRadiance
{
    public static class LocationDrawHook
    {
        public static bool Recording, Watching;
        public static int Tests;
        public static bool __StarDuo_FloatDrawIdle() { Tests++; return !Recording; }
        public static bool __StarDuo_VectorDrawIdle() => __StarDuo_FloatDrawIdle() && !Watching;
        public static void SpriteBatchDrawAsAsked_Prefix() { }
        public static void SpriteBatchDraw_Prefix() { }
        public static void SpriteBatchDrawVectorScale_Prefix() { }
    }
    public static class SpriteDrawRecorder
    {
        public static void DrawDestination_Prefix() { }
        public static void DrawFloatScale_Prefix() { }
        public static void DrawVectorScale_Prefix() { }
        public static void Draw_Finalizer() { }
    }
    public static class SheetUpscaler
    {
        public static bool __StarDuo_SheetsIdle() => !LocationDrawHook.Watching;
        public static void DrawShortDestination_Watch() { }
        public static void DrawDestination_Prefix() { }
        public static void DrawVectorScale_Prefix() { }
    }
    public static class MapTileNeighbours
    {
        public static bool Busy;
        public static bool __StarDuo_TileIdle() => !Busy;
        public static void DrawTile_Prefix() { }
        public static void DrawTile_Finalizer() { }
    }
}
namespace DynamicShader.Core.Patches
{
    public static class MapTileDrawPatches
    {
        public const bool __StarDuo_HasTileCandidates = true;
        public static void Prefix() { }
    }
}
namespace SpaceCore.Patches
{
    public static class SpriteBatchPatcher
    {
        public static bool Overrides;
        public static readonly Dictionary<string, int> Packs = new(StringComparer.OrdinalIgnoreCase);
        public static bool __StarDuo_NoOverrides() => !Overrides && Packs.Count == 0;
        public static bool __StarDuo_UnmappedTexture(object t) => !Overrides && SpriteOverrideLookup.Unmapped(t, Packs);
        public static void Before_Draw_1() { }
        public static void Before_Draw_2() { }
        public static void Before_Draw_3() { }
        public static void Before_Draw_4() { }
    }
}
namespace PyTKLite
{
    public static class OvSpritebatchNew
    {
        public const bool __StarDuo_PlainSprite = true;
        public static void Draw(int a, int b, Rectangle c, int d, int e) { }
        public static void Draw(int a, int b, Rectangle c, int d, int e, int f, int g, int h, int i) { }
        public static void Draw(int a, int b, int c, int d, int e, int f, int g, float h, int i, int j) { }
        public static void Draw(int a, int b, int c, int d, int e, int f, int g, Vector2 h, int i, int j) { }
    }
}
namespace ContentPatcherAnimations.Patches
{
    public static class SpriteBatchPatcher
    {
        public const bool __StarDuo_TrackSource = true;
        public static int Count;
        public static Texture2D? Texture;
        public static Rectangle? Area;
        public static void After_Draw(ref Texture2D texture, ref Rectangle? area)
        {
            Count++;
            Texture = texture;
            Area = area;
        }
    }
}
namespace StardewModdingAPI
{
    public interface IAssetName { }
    public interface IGameContentHelper { IAssetName ParseAssetName(string text); }
}
namespace StardewModdingAPI.Framework.ModHelpers
{
    internal sealed class GameContentHelper : IGameContentHelper
    {
        private sealed class Name : IAssetName { }
        public IAssetName ParseAssetName(string text) => new Name();
    }
}
namespace Microsoft.Xna.Framework.Graphics
{
    public partial class Texture2D { public string? Name { get; set; } }
}
