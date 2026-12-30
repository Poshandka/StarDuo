using System.Collections;
using System.Reflection;
using System.Reflection.Emit;

namespace StarDuo.ModRuntime;

/// <summary>Adapt only the affected DynamicMethods before MonoMod emits their bodies.</summary>
public static class TranspiledLoops
{
    public static void Prepare(DynamicMethod method, ILGenerator generator, object definition)
    {
        if (!OperatingSystem.IsIOS())
            return;
        string name = method.Name;
        bool bundles = PatchOf(name, "StardewValley.Locations.CommunityCenter.shouldNoteAppearInArea_Patch");
        bool tileProperty = PatchOf(name, "StardewValley.GameLocation.doesTileHaveProperty_Patch");
        // Furniture Framework and Happy Home Designer both transpile
        // GameLocation.checkAction. On iOS the generated third hook can
        // crash Mono's optimizer before SMAPI reaches the title.
        bool tileAction = PatchOf(name, "StardewValley.GameLocation.checkAction_Patch");
        bool grab = PatchOf(name, "StardewValley.Utility.canGrabSomethingFromHere_Patch");
        bool gift = PatchOf(name, "StardewValley.NPC.tryToReceiveActiveObject_Patch");
        if (!gift && !bundles && !tileProperty && !tileAction && !grab && !PatchOf(name, "StardewValley.FarmAnimal.behaviors_Patch")
            && !PatchOf(name, "StardewValley.NPC.checkForNewCurrentDialogue_Patch")
            && !PatchOf(name, "StardewValley.GameLocation.isCollidingPosition_Patch"))
            return;

        // Harmony embeds its own Cecil. Don't take a dependency on SMAPI's
        // different Cecil assembly or keep any generated methods alive.
        var body = Get(Get(definition, "Definition"), "Body");
        var handlers = (IList)Get(body, "ExceptionHandlers");
        // BETAS 3.5.2 clones the friendship before checking whether the
        // NPC can accept gifts. Mono can stall compiling the resulting
        // method. Retain both relationship triggers and the original test.
        if (gift && !HasCall(body, "FriendlyCloner",
            "StardewValley.Friendship BETAS.Triggers.RelationshipChanged::FriendlyCloner(StardewValley.Friendship)"))
            return;
        if (handlers.Count == 0 && !tileAction && !grab && !gift)
            return; // a plain prefix/postfix only forwards to the AOT original
        // MMAP's optional furniture lookup introduces an early return before
        // the map fallback. Keep the transpiler and all other Mod hooks intact.
        if (tileProperty && !HasFurnitureLookup(body))
            return;
        if (grab && !HasCall(body, "HasHeldObject",
            "System.Boolean FurnitureFramework.Data.FType.FType::HasHeldObject(StardewValley.Objects.Furniture)"))
            return;
        if (bundles)
        {
            NormalizeEnumerator(body, handlers);
            return;
        }

        // On Mono 10.0.15 the SSA pass crashes or spins compiling these
        // transpiled loops. An explicit throw within a catchable region selects
        // Mono's non-SSA path for this method only (transform.c, CEE_THROW).
        // A non-null instance is required by these instance methods.
        // Close the guard BEFORE the original body: no game/mod exceptions
        // are intercepted, and the process keeps its normal optimizer settings.
        var ok = generator.DefineLabel();
        generator.BeginExceptionBlock();
        generator.Emit(OpCodes.Ldarg_0);
        if (grab)
        {
            // The static Utility hook takes an integer coordinate. Compare
            // it with itself: zero and negative positions are both legal.
            generator.Emit(OpCodes.Dup);
            generator.Emit(OpCodes.Beq, ok);
        }
        else
            generator.Emit(OpCodes.Brtrue, ok);
        generator.Emit(OpCodes.Ldnull);
        generator.Emit(OpCodes.Throw);
        generator.MarkLabel(ok);
        generator.BeginCatchBlock(typeof(NullReferenceException));
        generator.Emit(OpCodes.Pop);
        generator.Emit(OpCodes.Rethrow);
        generator.EndExceptionBlock();
    }

    private static bool HasFurnitureLookup(object body)
        => HasCall(body, "CheckFurnitureTileProperties",
            "System.String MiscMapActionsProperties.Framework.Wheels.Optimization::CheckFurnitureTileProperties(StardewValley.GameLocation,System.Int32,System.Int32,System.String,System.String)");

    private static bool HasCall(object body, string name, string signature)
    {
        foreach (var instruction in (IList)Get(body, "Instructions"))
        {
            if (Get(instruction!, "OpCode").ToString() != "call")
                continue;
            var method = Get(instruction!, "Operand");
            // MethodDefinition hides MethodReference.DeclaringType. FullName
            // is unambiguous for both operands and includes the exact signature.
            if (Get(method, "Name").ToString() == name && Get(method, "FullName").ToString() == signature)
                return true;
        }
        return false;
    }

    private static bool PatchOf(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length)
            return false;
        for (int i = prefix.Length; i < name.Length; ++i)
            if (name[i] is < '0' or > '9') return false;
        return true;
    }

    private static object Get(object value, string name)
        => value.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(value) ?? throw new InvalidOperationException("Unknown Harmony IL shape: " + name);

    private static void NormalizeEnumerator(object body, IList handlers)
    {
        // MethodCopier and the Cecil ILGenerator both supplied a terminal
        // leave/endfinally pair. BeginFinallyBlock and EndExceptionBlock emit
        // these again. Keep all instruction/label identities and the original
        // Dispose call. Only fold the two redundant exits to the identical end.
        if (handlers.Count != 1 || handlers[0] is not { } clause || Get(clause,"HandlerType").ToString() != "Finally")
            return;
        var code = (IList)Get(body, "Instructions");
        int start = code.IndexOf(Get(clause, "HandlerStart"));
        var target = Get(clause, "HandlerEnd");
        int end = code.IndexOf(target);
        if (start < 2 || end - start != 5) return;
        string Op(int i) => Get(code[i]!, "OpCode").ToString()!;
        if (Op(start-2) != "leave" || Op(start-1) != "leave" ||
            !ReferenceEquals(Get(code[start-2]!, "Operand"), target) ||
            !ReferenceEquals(Get(code[start-1]!, "Operand"), target) ||
            Op(start) != "ldloca.s" || Op(start+1) != "constrained." || Op(start+2) != "callvirt" ||
            Get(Get(code[start+2]!, "Operand"), "Name").ToString() != "Dispose" ||
            Op(end-2) != "endfinally" || Op(end-1) != "endfinally")
            return;
        var type = code[start]!.GetType();
        var nop = type.Assembly.GetType("Mono.Cecil.Cil.OpCodes", true)!.GetField("Nop")!.GetValue(null);
        foreach (int index in new[] { start-2, start-1, end-2, end-1 })
        {
            type.GetProperty("OpCode")!.SetValue(code[index], nop);
            type.GetProperty("Operand")!.SetValue(code[index], null);
        }
    }
}
