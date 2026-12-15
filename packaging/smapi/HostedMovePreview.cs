using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

internal static class HostedMovePreview
{
    // RenderedWorld is raised *inside* Game1.DrawWorld. Swap only the tile
    // argument to Selection.Draw. Other listeners and keyboard selection
    // must still see the game's real cursor throughout the frame.
    internal static bool Prepare(string id, ModuleDefinition module)
    {
        const string fieldName = "StarDuoPreviewTile";
        if (id != "Exblosis.LetsMoveIt" ||
            module.Assembly.Name.Version is not { Major: 0, Minor: 7, Build: 1 } ||
            module.GetType("LetsMoveIt.SelectionUtils.Selection") is not { } selection ||
            selection.Fields.Any(f => f.Name == fieldName) ||
            module.GetType("LetsMoveIt.ModEntry") is not { } entry)
            return false;

        var sites = entry.Methods.Where(m => m.Name == "OnRenderedWorld" && m.HasBody)
            .SelectMany(m => m.Body.Instructions.Where(i =>
                i.OpCode == OpCodes.Call && i.Operand is MethodReference draw &&
                draw.DeclaringType == selection &&
                draw.FullName == "System.Void LetsMoveIt.SelectionUtils.Selection::Draw(Microsoft.Xna.Framework.Graphics.SpriteBatch,StardewValley.GameLocation,Microsoft.Xna.Framework.Vector2)")
                .Select(i => (m.Body, Draw: i))).ToArray();
        if (sites.Length != 1 || sites[0].Draw.Previous is not { } cursor || cursor.OpCode != OpCodes.Ldsfld ||
            cursor.Operand is not FieldReference { DeclaringType.FullName: "StardewValley.Game1", Name: "currentCursorTile",
                FieldType.FullName: "Microsoft.Xna.Framework.Vector2" } original)
            return false;

        // A hardware event may be raised before the host notices the input
        // handoff. Do not let the desktop shortcuts (force/delete included)
        // consume a touch selection, or advertise those shortcuts in its HUD.
        var desktop = entry.Methods.Where(m => m.HasBody && m.ReturnType.FullName == "System.Void" &&
            m.FullName is "System.Void LetsMoveIt.ModEntry::OnRenderingHud(System.Object,StardewModdingAPI.Events.RenderingHudEventArgs)"
                or "System.Void LetsMoveIt.ModEntry::OnButtonPressed(System.Object,StardewModdingAPI.Events.ButtonPressedEventArgs)").ToArray();
        if (desktop.Length != 2 || !ProtectFurniture(module)) return false;
        FitHint(selection, desktop.Single(m => m.Name == "OnRenderingHud"));
        GuardMachineCopy(selection);

        var (body, drawCall) = sites[0];
        var callback = new GenericInstanceType(module.ImportReference(typeof(Func<>)));
        callback.GenericArguments.Add(original.FieldType);
        var tile = new FieldDefinition(fieldName, FieldAttributes.Public | FieldAttributes.Static, callback);
        selection.Fields.Add(tile);
        var invoke = new MethodReference("Invoke", callback.ElementType.GenericParameters[0], callback) { HasThis = true };
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        il.InsertBefore(cursor, il.Create(OpCodes.Ldsfld, tile));
        il.InsertBefore(cursor, il.Create(OpCodes.Brfalse, cursor));
        il.InsertBefore(cursor, il.Create(OpCodes.Ldsfld, tile));
        il.InsertBefore(cursor, il.Create(OpCodes.Callvirt, invoke));
        il.InsertBefore(cursor, il.Create(OpCodes.Br, drawCall));
        body.OptimizeMacros();
        foreach (var method in desktop)
        {
            var start = method.Body.Instructions[0];
            var guard = method.Body.GetILProcessor();
            guard.InsertBefore(start, guard.Create(OpCodes.Ldsfld, tile));
            guard.InsertBefore(start, guard.Create(OpCodes.Brfalse, start));
            guard.InsertBefore(start, guard.Create(OpCodes.Ret));
        }
        return true;
    }

    // Keep both edits optional. An unfamiliar hint or machine-copy shape
    // must not disable selection, or interfere with an unhosted desktop Mod.
    private static void FitHint(TypeDefinition selection, MethodDefinition hud)
    {
        const string name = "StarDuoHintInset";
        var sites = hud.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldc_I4 && i.Operand is 140
            && i.Previous?.Operand is MethodReference { FullName: "System.Int32 xTile.Dimensions.Rectangle::get_Height()" }
            && i.Previous.Previous?.Operand is FieldReference { FullName: "xTile.Dimensions.Rectangle StardewValley.Game1::uiViewport" }
            && i.Next?.OpCode == OpCodes.Sub).ToArray();
        if (sites.Length != 1 || selection.Fields.Any(f => f.Name == name)) return;
        var module = selection.Module;
        var hook = new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static,
            module.ImportReference(typeof(Func<int>)));
        selection.Fields.Add(hook);
        var original = sites[0];
        hud.Body.SimplifyMacros();
        var il = hud.Body.GetILProcessor();
        il.InsertBefore(original, il.Create(OpCodes.Ldsfld, hook));
        il.InsertBefore(original, il.Create(OpCodes.Brfalse, original));
        il.InsertBefore(original, il.Create(OpCodes.Ldsfld, hook));
        il.InsertBefore(original, il.Create(OpCodes.Callvirt, module.ImportReference(typeof(Func<int>).GetMethod("Invoke")!)));
        il.InsertBefore(original, il.Create(OpCodes.Br, original.Next));
        hud.Body.OptimizeMacros();
    }

    private static void GuardMachineCopy(TypeDefinition selection)
    {
        const string name = "StarDuoSkipFeed";
        var module = selection.Module;
        var copy = module.GetType("LetsMoveIt.TargetData.Target")?.Methods.FirstOrDefault(m => m.HasBody && m.HasThis &&
            m.FullName == "System.Void LetsMoveIt.TargetData.Target::CopySObject(StardewValley.Object,StardewValley.GameLocation,Microsoft.Xna.Framework.Vector2)");
        if (copy == null || copy.Body.HasExceptionHandlers || selection.Fields.Any(f => f.Name == name)) return;
        // Only the final if (source.heldObject.Value != null) after
        // placementAction. Do not change the source, or any input from play.
        var sites = copy.Body.Instructions.Where(i => (i.OpCode == OpCodes.Brfalse_S || i.OpCode == OpCodes.Brfalse)
            && i.Operand is Instruction { OpCode.Code: Code.Ret }
            && i.Previous?.Operand is MethodReference { Name: "get_Value" }
            && i.Previous.Previous?.Operand is FieldReference { Name: "heldObject", DeclaringType.FullName: "StardewValley.Object" }
            && i.Previous.Previous.Previous?.OpCode == OpCodes.Ldarg_1
            && i.Next?.OpCode == OpCodes.Ldarg_2
            && i.Next.Next?.Operand is FieldReference { Name: "objects", DeclaringType.FullName: "StardewValley.GameLocation" }).ToArray();
        if (sites.Length != 1 ||
            !copy.Body.Instructions.TakeWhile(i => i != sites[0]).Any(i => i.Operand is MethodReference
                { Name: "placementAction", DeclaringType.FullName: "StardewValley.Object" }) ||
            !copy.Body.Instructions.SkipWhile(i => i != sites[0]).Any(i => i.Operand is MethodReference
                { Name: "performObjectDropInAction", DeclaringType.FullName: "StardewValley.Object" })) return;
        var hook = new FieldDefinition(name, FieldAttributes.Public | FieldAttributes.Static,
            module.ImportReference(typeof(Predicate<object>)));
        selection.Fields.Add(hook);
        var original = sites[0].Next;
        copy.Body.SimplifyMacros();
        var il = copy.Body.GetILProcessor();
        il.InsertBefore(original, il.Create(OpCodes.Ldsfld, hook));
        il.InsertBefore(original, il.Create(OpCodes.Brfalse, original));
        il.InsertBefore(original, il.Create(OpCodes.Ldsfld, hook));
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(original, il.Create(OpCodes.Callvirt, module.ImportReference(typeof(Predicate<object>).GetMethod("Invoke")!)));
        il.InsertBefore(original, il.Create(OpCodes.Brtrue, (Instruction)sites[0].Operand));
        copy.Body.OptimizeMacros();
    }

    // The game's Furniture.GetAdditionalFurniturePlacementStatus writes the
    // proposed tile to the receiver, even when no placement takes place.
    // Run only the furniture occupancy check on a detached instance. The
    // actual MoveTo/CopyTo must still see the original object and contents.
    private static bool ProtectFurniture(ModuleDefinition module)
    {
        var target = module.GetType("LetsMoveIt.TargetData.Target");
        var test = target?.Methods.FirstOrDefault(m => m.HasBody && m.FullName ==
            "System.Boolean LetsMoveIt.TargetData.Target::IsTileOccupied(StardewValley.GameLocation,Microsoft.Xna.Framework.Vector2)");
        var clone = target?.Methods.Where(m => m.HasBody && m.Name == "CopySObject")
            .SelectMany(m => m.Body.Instructions)
            .Select(i => i.Operand).OfType<MethodReference>()
            .FirstOrDefault(m => m.HasThis && m.FullName == "StardewValley.Item StardewValley.Item::getOne()");
        if (test == null || clone == null || test.Body.HasExceptionHandlers) return false;
        var calls = test.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference method && method.FullName ==
                "System.Boolean StardewValley.Item::canBePlacedHere(StardewValley.GameLocation,Microsoft.Xna.Framework.Vector2,StardewValley.CollisionMask,System.Boolean)").ToArray();
        if (calls.Length != 1 ||
            calls[0].Previous is not { OpCode.Code: Code.Ldc_I4_0, Previous: { OpCode.Code: Code.Ldc_I4,
                Previous: { OpCode.Code: Code.Ldarg_2, Previous: { OpCode.Code: Code.Ldarg_1 } location } } } ||
            location.Previous is not { OpCode.Code: Code.Ldloc_S or Code.Ldloc,
                Operand: VariableDefinition { VariableType.FullName: "StardewValley.Objects.Furniture" } source })
            return false;
        test.Body.SimplifyMacros();
        var il = test.Body.GetILProcessor();
        var invalid = il.Create(OpCodes.Pop);
        // Reject null, a changed item kind, or a Mod returning the original.
        il.InsertBefore(location, il.Create(OpCodes.Callvirt, clone));
        il.InsertBefore(location, il.Create(OpCodes.Isinst, source.VariableType));
        il.InsertBefore(location, il.Create(OpCodes.Dup));
        il.InsertBefore(location, il.Create(OpCodes.Brfalse, invalid));
        il.InsertBefore(location, il.Create(OpCodes.Dup));
        il.InsertBefore(location, il.Create(OpCodes.Ldloc, source));
        il.InsertBefore(location, il.Create(OpCodes.Bne_Un, location));
        il.InsertBefore(location, invalid);
        il.InsertBefore(location, il.Create(OpCodes.Ldc_I4_1));
        il.InsertBefore(location, il.Create(OpCodes.Ret));
        test.Body.OptimizeMacros();
        return true;
    }
}
