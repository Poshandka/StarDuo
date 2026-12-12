using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class ToolbarHoverPreparation
{
    internal static void Prepare(TypeDefinition game)
    {
        // Only the passive HUD loop has this call. The adjacent button handlers
        // also read wasMouseVisibleThisFrame and must keep their own guards.
        var matches = (from type in game.NestedTypes
                       from method in type.Methods
                       where method.Name.StartsWith("<UpdateControlInput>", StringComparison.Ordinal) && method.HasBody
                       from hit in method.Body.Instructions
                       where IsCall(hit, "StardewValley.Menus.IClickableMenu", "performHoverAction")
                       select (method, hit)).Take(2).ToArray();
        if (matches.Length != 1) return;

        var (input, hover) = matches[0];
        var menu = MenuAtMouse(hover);
        var boundsBranch = menu?.Previous;
        var bounds = boundsBranch?.Previous;
        var firstMenu = MenuAtMouse(bounds);
        var visibility = firstMenu?.Previous;
        if (menu?.Operand is not VariableDefinition entry || firstMenu == null || firstMenu.Operand != entry ||
            !IsCall(bounds, "StardewValley.Menus.IClickableMenu", "isWithinBounds") ||
            visibility?.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) ||
            boundsBranch?.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) ||
            visibility.Operand is not Instruction nextMenu || boundsBranch.Operand != nextMenu ||
            visibility.Previous?.OpCode != OpCodes.Ldsfld || visibility.Previous.Operand is not FieldReference
                { Name: "wasMouseVisibleThisFrame", DeclaringType.FullName: "StardewValley.Game1" })
            return;

        var body = input.Body;
        body.SimplifyMacros();
        visibility.OpCode = OpCodes.Brtrue;
        visibility.Operand = firstMenu;
        var il = body.GetILProcessor();
        var allows = game.Module.ImportReference(typeof(ToolbarHover).GetMethod(nameof(ToolbarHover.Allows))!);
        il.InsertBefore(firstMenu, il.Create(OpCodes.Ldloc, entry));
        il.InsertBefore(firstMenu, il.Create(OpCodes.Call, allows));
        il.InsertBefore(firstMenu, il.Create(OpCodes.Brfalse, nextMenu));
        body.OptimizeMacros();
    }

    private static Instruction? MenuAtMouse(Instruction? call)
    {
        var y = call?.Previous;
        var x = y?.Previous;
        var menu = x?.Previous;
        return menu?.OpCode.Code is Code.Ldloc or Code.Ldloc_S && IsCall(x, "StardewValley.Game1", "getMouseX") &&
            IsCall(y, "StardewValley.Game1", "getMouseY") ? menu : null;
    }

    private static bool IsCall(Instruction? ins, string type, string name) =>
        ins?.Operand is MethodReference method && method.DeclaringType.FullName == type && method.Name == name &&
        (ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt);
}
