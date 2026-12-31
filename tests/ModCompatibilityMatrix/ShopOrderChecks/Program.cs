using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using C = StardewModdingAPI.Framework.ModLoading.HostedPackCompatibility;

if (args is ["--startup", var disco, var betas])
{
    StartupPatchChecks.Run(disco, betas);
    return;
}

if (args.Length is not (1 or 2 or 3)) throw new ArgumentException("Expected JojaExpress.dll 1.1.0 and optionally OneSprinklerOneScarecrow.dll 2.2.0, ContentPatcher.dll 2.9.1.");
using var joja = ModuleDefinition.ReadModule(args[0]);
const string id = "ofts.jojaExp", version = "1.1.0";
var mvid = joja.Mvid;
joja.Mvid = Guid.Empty;
if (C.Prepare(id, version, joja)) throw new Exception("Wrong MVID");
joja.Mvid = mvid;
var method = joja.GetType("JojaExpress.LoadingManager/<>c").Methods.Single(m => m.Name == "<fillShops>b__9_0");
var call = method.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "Compare" });
call.Previous.OpCode = OpCodes.Ldc_I4_0;
if (C.Prepare(id, version, joja)) throw new Exception("Wrong options");
call.Previous.OpCode = OpCodes.Ldc_I4_4;
if (C.Prepare(id, "1.1.1", joja) || !C.Prepare(id, version, joja) || C.Prepare(id, version, joja)
    || call.Operand is not MethodReference { Name: nameof(C.CompareShopNames), Parameters.Count: 4 })
    throw new Exception("Unexpected shop rewrite");
using var buffer = new MemoryStream();
joja.Write(buffer);
string?[] names = [null, "", "种子", " 种（子）", "☆种子①", "🌱树苗", "树苗", "Été", "Ete", "E-te", "魚　£", "魚"];
foreach (var tag in new[] { "zh-CN", "fr-FR", "en-US" })
{
    var ci = CultureInfo.GetCultureInfo(tag);
    foreach (var a in names)
    foreach (var b in names)
    {
        int expected = string.Compare(a, b, ci, CompareOptions.IgnoreSymbols);
        int got = string.Compare(C.ShopSort.WithoutSymbols(a), C.ShopSort.WithoutSymbols(b), ci, CompareOptions.None);
        if (Math.Sign(got) != Math.Sign(expected)) throw new Exception($"Mismatch for {tag} {a} / {b}");
    }
}
Console.WriteLine("PASS Joja Express comparator, identity, shape and 432 ICU comparisons");

if (args.Length >= 2)
{
    using var crop = ModuleDefinition.ReadModule(args[1]);
    const string pack = "mizzion.onesprinkleronescarecrow";
    var callback = crop.GetType("OneSprinklerOneScarecrow.ModEntry").Methods.Single(m => m.Name == "OnSaveLoaded");
    var uid = crop.Mvid;
    crop.Mvid = Guid.Empty;
    if (C.Prepare(pack, "2.2.0", crop)) throw new Exception("Unexpected build");
    crop.Mvid = uid;
    var il = callback.Body.Instructions;
    var end = il.Last();
    end.OpCode = OpCodes.Nop;
    if (C.Prepare(pack, "2.2.0", crop)) throw new Exception("Unexpected callback shape");
    end.OpCode = OpCodes.Ret;
    if (C.Prepare(pack, "2.2.1", crop) || !C.Prepare(pack, "2.2.0", crop) || C.Prepare(pack, "2.2.0", crop)
        || !il.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name)
            .SequenceEqual([nameof(C.RefreshScarecrow), "AddRecipes", "FixLegacyItems"]))
        throw new Exception("Missing or duplicate scarecrow repair");
    using var bytes = new MemoryStream();
    crop.Write(bytes);
    Console.WriteLine("PASS OneSprinklerOneScarecrow identity, shape, original calls and idempotency");
}

if (args.Length == 3)
{
    using var cp = ModuleDefinition.ReadModule(args[2]);
    string patcher = "Pathoschild.ContentPatcher";
    if (C.Prepare(patcher, "2.9.0", cp) || !C.Prepare(patcher, "2.9.1", cp) || C.Prepare(patcher, "2.9.1", cp))
        throw new Exception("CP compatibility gate");
    using var data = new MemoryStream();
    cp.Write(data);
    data.Position=0;
    using var again = ModuleDefinition.ReadModule(data);
    var m = again.GetType("ContentPatcher.Framework.PatchManager").Methods.Single(x=>x.Name=="ApplyPatchesToAsset");
    foreach (var name in new[]{nameof(C.SelectKitchen),nameof(C.KitchenPriority),nameof(C.InteriorChoice)})
        if (m.Body.Instructions.Count(x=>x.Operand is MethodReference r && r.Name==name)!=1)
            throw new Exception(name);
    if(m.Body.Instructions.Any(i=>i.OpCode.OperandType==OperandType.ShortInlineBrTarget && i.Operand==null))
        throw new Exception("invalid branch");
    Console.WriteLine("PASS CP identity, kitchen ordering and existing sprite priority calls");
}
