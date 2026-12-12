using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;

internal static class MenuTextPreparation
{
    // Only replace the stock loop that immediately turns each match into a
    // string. Leave unfamiliar IL and consumers of Match objects untouched.
    internal static void Prepare(TypeDefinition game)
    {
        var method = game.Methods.FirstOrDefault(m => m.Name == "parseText" && m.IsStatic && m.HasBody &&
            m.Parameters.Count == 3 && m.Parameters[0].ParameterType.FullName == "System.String" &&
            m.Parameters[1].ParameterType.FullName == "Microsoft.Xna.Framework.Graphics.SpriteFont" &&
            m.Parameters[2].ParameterType.FullName == "System.Int32");
        if (method == null) return;
        var sites = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { FullName: "System.Text.RegularExpressions.MatchCollection System.Text.RegularExpressions.Regex::Matches(System.String)" }).ToArray();
        if (sites.Length != 1) return;
        var call = sites[0];
        var iterator = call.Next;
        var load = iterator?.Next?.Next?.Next;
        if (call.Previous?.OpCode != OpCodes.Ldarg_0 || call.Previous.Previous?.Operand is not FieldReference
                { Name: "asianSpacingRegex", DeclaringType.FullName: "StardewValley.Game1" } ||
            iterator?.OpCode != OpCodes.Callvirt || iterator.Operand is not MethodReference
                { FullName: "System.Collections.IEnumerator System.Text.RegularExpressions.MatchCollection::GetEnumerator()" } get ||
            iterator.Next?.OpCode != OpCodes.Stloc_2 || iterator.Next.Next?.OpCode.Code is not (Code.Br or Code.Br_S) ||
            load?.OpCode != OpCodes.Ldloc_2 ||
            load.Next?.Operand is not MethodReference { FullName: "System.Object System.Collections.IEnumerator::get_Current()" } ||
            load.Next.Next?.Operand is not MethodReference { FullName: "System.String System.Object::ToString()" } ||
            method.Body.Instructions.Any(i => i.Operand == iterator)) return;

        var helper = game.Module.ImportReference(typeof(MenuText).GetMethod(nameof(MenuText.Enumerate))!);
        helper.ReturnType = get.ReturnType;
        helper.Parameters[0].ParameterType = ((MethodReference)call.Operand).DeclaringType;
        call.OpCode = OpCodes.Call;
        call.Operand = helper;
        iterator.OpCode = OpCodes.Nop;
        iterator.Operand = null;
    }
}
