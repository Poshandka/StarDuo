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
        // Only the copied-body path reaches here. The bundles fix repairs a
        // distinct Cecil emission issue and must run before the body is emitted.
        if (PatchOf(method.Name, "StardewValley.Locations.CommunityCenter.shouldNoteAppearInArea_Patch"))
        {
            var body = Get(Get(definition, "Definition"), "Body");
            NormalizeEnumerator(body, (IList)Get(body, "ExceptionHandlers"));
        }

        EmitGuard(generator);
    }

    private static void EmitGuard(ILGenerator generator)
    {
        // Mono 10's SSA optimizer can fault before CreateDelegate returns
        // (e.g. Custom Bush's Object.placementAction). CEE_THROW in a try
        // with a catch selects the non-SSA transform for this method only.
        // ldnull is always false and unlike ldc.i4 is not constant-folded
        // by Mono's initial branch decoder. Never read an argument or wrap
        // the actual patch body, even for zero-argument and static methods.
        var ok = generator.DefineLabel();
        generator.BeginExceptionBlock();
        generator.Emit(OpCodes.Ldnull);
        generator.Emit(OpCodes.Brfalse, ok);
        generator.Emit(OpCodes.Ldnull);
        generator.Emit(OpCodes.Throw);
        generator.MarkLabel(ok);
        generator.BeginCatchBlock(typeof(NullReferenceException));
        generator.Emit(OpCodes.Pop);
        generator.Emit(OpCodes.Rethrow);
        generator.EndExceptionBlock();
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
