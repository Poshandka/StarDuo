using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 3) throw new ArgumentException("PortableTileChecks <render-hooks/xTile.dll> <portable/xTile.dll> <Steam/MonoGame.Framework.dll>");
using var before = ModuleDefinition.ReadModule(args[0]);
using var after = ModuleDefinition.ReadModule(args[1]);
const string device = "xTile.Display.XnaDisplayDevice";
static MethodDefinition Draw(ModuleDefinition module) => module.GetType(device).Methods.Single(m => m.Name == "DrawTile");
static void Check(bool pass, string label)
{
    if (!pass) throw new InvalidOperationException(label);
}

// Compare control-flow destinations, not byte offsets or metadata token numbers.
static string[] Body(MethodDefinition m)
{
    var ops = m.Body.Instructions;
    return ops.Select(i => i.OpCode + " " + (i.Operand switch
    {
        MemberReference member => member.FullName,
        Instruction target => ops.IndexOf(target).ToString(),
        ParameterDefinition p => p.Index.ToString(),
        VariableDefinition v => v.Index.ToString(),
        _ => i.Operand?.ToString()
    })).ToArray();
}

var original = Draw(before).Body.Instructions.Select(i => i.Operand).OfType<MethodDefinition>()
    .Single(m => m.Name.StartsWith("__StarDuo_Original_"));
foreach (var m in before.GetType(device).Methods.Where(m => m.HasBody && m.Name != "DrawTile"))
    Check(Body(m).SequenceEqual(Body(after.GetType(device).Methods.Single(n => n.FullName == m.FullName))), m.Name);
var result = Draw(after);
Check(!result.Body.Instructions.Any(i => i.Operand is MethodReference r &&
    (r.Name == original.Name || r.Name == "__StarDuo_DrawTileContent")), "dispatch not folded");
foreach (var field in new[] { "X", "Y", "Width", "Height" })
{
    var getter = before.GetType("xTile.Dimensions.Rectangle").Methods.Single(m => m.Name == "get_" + field);
    var reads = Body(getter).Skip(1).Take(2);
    Check(Body(result).Zip(Body(result).Skip(1)).Any(pair => reads.SequenceEqual(new[]{pair.First, pair.Second})), field);
}
foreach (var unsafeChange in new[] { "getter", "args" })
{
    using var changed = ModuleDefinition.ReadModule(args[0]);
    if (unsafeChange == "getter")
        ((FieldDefinition)changed.GetType("xTile.Dimensions.Rectangle").Methods.Single(m => m.Name == "get_X").Body.Instructions[2].Operand).IsPublic = false;
    else
        changed.GetType(device).Methods.Single(m => m.Name == original.Name).Body.Instructions[^3].OpCode = OpCodes.Ldloc_0;
    var untouched = Body(Draw(changed));
    Check(!PortableTileDispatch.TryFold(changed) && untouched.SequenceEqual(Body(Draw(changed))), "unsafe fold " + unsafeChange);
}
Check(PortableTileDispatch.TryFold(before) && Body(Draw(before)).SequenceEqual(Body(result)), "reproduce portable output");
Console.WriteLine("PASS portable tile IL, originals, live fields, getter and call-site refusal");
foreach (var path in args.Take(2))
    TileTrial.Run(path, Path.GetFullPath(args[2]), original.Name);
Console.WriteLine("PASS live tile routing on both DLLs, detour and fallback, texture/index/position changes");
