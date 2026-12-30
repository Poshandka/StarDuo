using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewValley;
using StardewValley.Objects;

namespace StardewModdingAPI.Framework.ModLoading;

// FF supplies a complete atlas with its own layers, offsets and rotations. Keep
// the FF renderer in charge and replace only the source of a compatible sheet.
public static partial class HostedFurnitureAppearance
{
    private const string SheetKey = "Starduo.FurnitureSheet";
    private const string BrushFlag = "AlternativeTextures.PaintBrushFlag";
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private static Type? paintHost;
    private static bool sheetDrawReady;

    private static void PreparePaintTools(ModuleDefinition image)
    {
        if (image.Mvid != new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522")) return;
        var host = image.GetType("AlternativeTextures.AlternativeTextures");
        var entry = host?.Methods.SingleOrDefault(m => m.Name == "Entry" && m.HasBody && !m.IsStatic);
        if (host == null || entry == null || Calls(entry, nameof(RegisterPaint))) return;
        var brushes = host.Methods.Where(m => m.Name is "LeftClickPaintBrush" or "RightClickPaintBrush"
            && m.HasBody && !m.IsStatic && m.ReturnType.MetadataType == MetadataType.Void
            && m.Parameters.Count == 3 && m.Parameters[0].ParameterType.Name == "GenericTool"
            && m.Parameters[1].ParameterType.MetadataType == MetadataType.Int32
            && m.Parameters[2].ParameterType.MetadataType == MetadataType.Int32).ToArray();
        if (brushes.Length != 2) return;
        Prefix(entry, Instruction.Create(OpCodes.Ldarg_0), Hook(image, nameof(RegisterPaint)));
        foreach (var m in brushes)
            Prefix(m, Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_2),
                Instruction.Create(OpCodes.Ldarg_3),
                Instruction.Create(m.Name == "RightClickPaintBrush" ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
                Hook(image, nameof(TryBrush)), Instruction.Create(OpCodes.Brfalse, m.Body.Instructions[0]),
                Instruction.Create(OpCodes.Ret));

        // Invalidate cached bindings when a player disables a variation or
        // an AT content token replaces its image without changing the ID.
        foreach (var type in image.Types.Where(t => t.Name is "ModConfig" or "TextureManager"))
        foreach (var m in type.Methods.Where(m => m.HasBody && m.Name is "SetTextureStatus" or "UpdateTexture" or "AddAlternativeTexture"))
            Prefix(m, Hook(image, nameof(TextureIdChanged)));
    }

    private static void PrepareSheets(ModuleDefinition image, TypeDefinition owner)
    {
        var data = image.GetType("FurnitureFramework.Data.FType.DrawData");
        var tex = data?.Fields.FirstOrDefault(f => f.Name == "texture" && f.FieldType.FullName == typeof(Texture2D).FullName);
        var mod = data?.Fields.FirstOrDefault(f => f.Name == "mod_id" && f.FieldType.MetadataType == MetadataType.String);
        var path = data?.Fields.FirstOrDefault(f => f.Name == "texture_path" && f.FieldType.MetadataType == MetadataType.String);
        if (data?.IsValueType != true || tex == null || mod == null || path == null) return;
        var sites = new List<(MethodDefinition m, Instruction next, VariableDefinition local)>();
        foreach (var m in owner.Methods.Where(m => m.HasBody && !m.IsStatic && m.Name is "draw" or "drawAtNonTileSpot"))
        {
            var ctor = m.Body.Instructions.FirstOrDefault(i => i.Offset == 0x11 && i.OpCode == OpCodes.Call
                && i.Operand is MethodReference { Name: ".ctor" } c && c.DeclaringType == data);
            if (ctor?.Next == null || ctor.Previous?.Operand is not MethodReference { Name: "GetSourceImage" }
                || m.Body.Instructions[1].Operand is not VariableDefinition local || local.VariableType != data
                || m.Parameters.FirstOrDefault()?.ParameterType.FullName != typeof(Furniture).FullName) continue;
            sites.Add((m, ctor.Next, local));
        }
        if (sites.Count != 2) return;
        foreach (var (m, next, local) in sites)
        {
            var il = m.Body.GetILProcessor();
            void Put(Instruction i) => il.InsertBefore(next, i);
            Put(il.Create(OpCodes.Ldloca, local));
            Put(il.Create(OpCodes.Ldarg_1));
            Put(il.Create(OpCodes.Ldloca, local));
            Put(il.Create(OpCodes.Ldfld, mod));
            Put(il.Create(OpCodes.Ldloca, local));
            Put(il.Create(OpCodes.Ldfld, path));
            Put(Hook(image, nameof(SelectedSheet)));
            Put(il.Create(OpCodes.Stfld, tex));
        }
        sheetDrawReady = true;
    }

    public static void RegisterPaint(Mod mod)
    {
        paintHost = mod.GetType();
        TextureIdChanged();
    }

    private sealed record Skin(string Id, string Label, Texture2D Texture);
    private sealed record Bound(string Id, string Item, string Pack, string Path, int Epoch, WeakReference<Texture2D>? Texture);
    private static readonly ConditionalWeakTable<Furniture, Bound> BoundSheets = new();
    private static readonly Dictionary<string,List<WeakReference<object>>> ByItem = new(StringComparer.Ordinal);
    private static int indexedEpoch = -1;

    // Match registered IDs only. Display names repeat between packs and languages.
    // Neither this index nor the per-instance binding owns or disposes AT textures.
    private static object? Read(object instance, string name) =>
        instance.GetType().GetProperty(name, Members)?.GetValue(instance);
    private static void IndexSheets(object manager)
    {
        int epoch = System.Threading.Volatile.Read(ref textureEpoch);
        if (indexedEpoch == epoch) return;
        ByItem.Clear();
        if (manager.GetType().GetMethod("GetAllTextures", Members)?.Invoke(manager,null) is not IEnumerable models) return;
        foreach (object model in models)
        {
            if (Read(model,"Type")?.ToString() != "Furniture") continue;
            string? id = Read(model,"ItemId") as string;
            if (string.IsNullOrWhiteSpace(id)) id = Read(model,"ItemName") as string;
            if (string.IsNullOrEmpty(id)) continue;
            if (id.StartsWith("(F)",StringComparison.Ordinal)) id = id.Substring(3);
            if (!ByItem.TryGetValue(id,out var group)) ByItem.Add(id, group = new());
            group.Add(new WeakReference<object>(model));
        }
        indexedEpoch = epoch;
    }

    private static List<Skin> Sheets(Furniture item, string? pack = null, string? path = null)
    {
        var result = new List<Skin>();
        if (!sheetDrawReady || paintHost == null || lookup == null || variants == null) return result;
        try
        {
            if (paintHost.GetField("textureManager",Static)?.GetValue(null) is not { } manager ||
                paintHost.GetField("modConfig",Static)?.GetValue(null) is not { } config) return result;
            IndexSheets(manager);
            if (!ByItem.TryGetValue(item.ItemId,out var models)) return result;
            if (pack == null)
            {
                object?[] args = [item,null];
                if (lookup.Invoke(null,args) is not true || args[1] is not { } kind
                    || variants.GetValue(kind) is not IDictionary table || table[item.ItemId] is not { } variant) return result;
                pack = kind.GetType().GetField("ModID",Members)?.GetValue(kind) as string;
                path = variant.GetType().GetField("SourceImage",Members)?.GetValue(variant) as string;
            }
            if (string.IsNullOrEmpty(pack) || string.IsNullOrEmpty(path)) return result;
            var disabled = config.GetType().GetMethod("IsTextureVariationDisabled",Members);
            if (disabled == null) return result;
            var art = Game1.content.Load<Texture2D>("FF/" + pack + "/" + path);
            foreach (var reference in models)
            {
                if (!reference.TryGetTarget(out var model) || Read(model,"TextureId") is not string key
                    || string.IsNullOrEmpty(key) || Read(model,"Owner") is not string owner
                    || Read(model,"Season") is string { Length: >0 }
                    || Read(model,"Animation") is IList { Count: >0 }
                    || Read(model,"ManualVariations") is IList { Count: >0 }
                    || Read(model,"Textures") is not Dictionary<int,Texture2D> textures
                    || Read(model,"Variations") is not int count || count != textures.Count
                    || count < 1 || count > 256 || art.IsDisposed) continue;
                for (int n = 0; n < count; n++)
                {
                    if (!textures.TryGetValue(n,out var t) || t == null || t.IsDisposed
                        || t.Width != art.Width || t.Height != art.Height
                        || disabled.Invoke(config,[key,n]) is not false) continue;
                    string id = key + "/" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (!result.Any(o=>o.Id==id)) result.Add(new Skin(id, "AT · " + owner + " #" + (n+1), t));
                }
            }
        }
        catch (Exception e) when (e is TargetInvocationException or ArgumentException or InvalidOperationException
            or Microsoft.Xna.Framework.Content.ContentLoadException or System.IO.IOException or MemberAccessException)
        {
            // Invalid or unavailable pack. Let FF draw its own source.
            result.Clear();
        }
        return result;
    }

    private static string? SavedSheet(Furniture item) =>
        item.modData.TryGetValue(SheetKey,out var value) && !string.IsNullOrEmpty(value) ? value : null;

    public static Texture2D? SelectedSheet(Furniture item, string pack, string path)
    {
        if (paintHost == null || SavedSheet(item) is not { } id) return null;
        int epoch = System.Threading.Volatile.Read(ref textureEpoch);
        if (BoundSheets.TryGetValue(item,out var hit))
        {
            if (hit.Epoch == epoch && hit.Id == id && hit.Item == item.ItemId && hit.Pack == pack && hit.Path == path)
            {
                if (hit.Texture == null) return null;
                if (hit.Texture.TryGetTarget(out var t) && !t.IsDisposed) return t;
            }
            BoundSheets.Remove(item);
        }
        var sheet = Sheets(item,pack,path).FirstOrDefault(s=>s.Id == id);
        BoundSheets.AddOrUpdate(item,new Bound(id,item.ItemId,pack,path,epoch,
            sheet == null ? null : new WeakReference<Texture2D>(sheet.Texture)));
        return sheet?.Texture;
    }

    private static void ApplyStyle(Furniture item, string style, string? sheet)
    {
        if (style == item.ItemId) item.modData.Remove(Key);
        else item.modData[Key] = style;
        if (sheet == null) item.modData.Remove(SheetKey);
        else item.modData[SheetKey] = sheet;
        BoundSheets.Remove(item);
    }

    // AT right-click copies, left-click paints. The brush holds no save references
    // and never writes AT's ordinary furniture IDs onto FF's hidden slot container.
    private sealed record Sample(string Style, string? Sheet);
    private static readonly ConditionalWeakTable<Tool, Sample> Samples = new();
    private static bool UsingBrush(Farmer? farmer) => paintHost != null && lookup != null
        && farmer?.CurrentTool?.modData.ContainsKey(BrushFlag) == true;

    public static bool TryBrush(Tool brush, int xTile, int yTile, bool copy)
    {
        var who = Game1.player;
        if (!UsingBrush(who) || who.CurrentTool != brush || !Context.IsWorldReady
            || Game1.activeClickableMenu != null || Game1.eventUp || Game1.currentMinigame != null) return false;
        if (copy) Samples.Remove(brush);
        var item = Target(Game1.currentLocation, xTile*64+32, yTile*64+32, out var family);
        if (item == null || family == null) return false;
        bool cn = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.zh;
        void Tell(string zh,string en) => Game1.addHUDMessage(new HUDMessage(cn ? zh : en));
        if (copy)
        {
            Samples.Add(brush, new Sample(Artwork(item.ItemId,item,family),SavedSheet(item)));
            Tell("已复制家具外观", "Furniture style copied");
        }
        else if (Samples.TryGetValue(brush, out var choice) && family.Contains(choice.Style)
            && (choice.Sheet == null || (choice.Style == item.ItemId && Sheets(item).Any(s=>s.Id == choice.Sheet))))
        {
            ApplyStyle(item, choice.Style, choice.Sheet);
            Tell("已应用家具外观", "Furniture style applied");
        }
        else Tell("请先复制同系列家具的外观", "Copy a matching furniture style first");
        return true;
    }
}
