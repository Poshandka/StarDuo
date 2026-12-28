using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI;
using StardewValley.TerrainFeatures;
using Bridge = StardewModdingAPI.Framework.ModLoading.HostedTreeTransparency;

if (args.Length != 1) throw new ArgumentException("Pass the audited TransparencySettings.dll from 1.2.1.");
const string id = "Esca.TransparencySettings";
const string version = "1.2.1";
using var image = ModuleDefinition.ReadModule(args[0]);
var mvid = image.Mvid;
void Check(bool passed, string why)
{
    if (!passed) throw new InvalidOperationException(why);
}
static MethodDefinition Tick(ModuleDefinition m) => m.GetType("TransparencySettings.HarmonyPatch_TreeTransparency")
    .Methods.Single(x => x.Name == "Tree_updateTick");
var tick = Tick(image);
var body = tick.Body.Instructions;
var original = body.Select(i => i.ToString()).ToArray();
var name = body.Single(i => i.OpCode == OpCodes.Ldstr && i.Operand is "alpha");
Check(!Bridge.Prepare("Other", version, image) && !Bridge.Prepare(id, "1.2.2", image), "ID/version gate");
image.Mvid = Guid.Empty;
Check(!Bridge.Prepare(id, version, image), "unknown binary");
image.Mvid = mvid;
name.Operand = "other";
Check(!Bridge.Prepare(id, version, image), "changed lookup");
name.Operand = "alpha";
Environment.SetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST", "mods-missing");
Environment.SetEnvironmentVariable("STARDUO_QA_TREE_ALPHA", "original");
Check(!Bridge.Prepare(id, version, image), "isolated A/B control");
Environment.SetEnvironmentVariable("STARDUO_ISOLATED_DEVICE_TEST", null);
Check(Bridge.Prepare(id, version, image) && !Bridge.Prepare(id, version, image), "must rewrite exactly once");
using var data = new MemoryStream();
image.Write(data);
data.Position = 0;
using var rewritten = ModuleDefinition.ReadModule(data);
var next = Tick(rewritten);
var changes = next.Body.Instructions.Where((op, i) => op.ToString() != original[i]).ToArray();
Check(next.Body.Instructions.Count == original.Length && changes.Length == 1 &&
      changes[0].OpCode == OpCodes.Call && changes[0].Operand is MethodReference { Name: nameof(Bridge.Alpha) } method &&
      method.DeclaringType.FullName == typeof(Bridge).FullName && next.Body.ExceptionHandlers.Count == tick.Body.ExceptionHandlers.Count,
      "unexpected change to fade/write or exception handler");

static IReflectionHelper MakeHelper()
{
    // Real SMAPI reflector and access checks. No mod metadata or game bootstrap needed.
    var api = typeof(IReflectionHelper).Assembly;
    var type = api.GetType("StardewModdingAPI.Framework.ModHelpers.ReflectionHelper", true)!;
    var helper = RuntimeHelpers.GetUninitializedObject(type);
    var field = type.GetField("Reflector", BindingFlags.Instance | BindingFlags.NonPublic)!;
    field.SetValue(helper, Activator.CreateInstance(field.FieldType, true));
    return (IReflectionHelper)helper;
}
static Tree NewTree() => (Tree)RuntimeHelpers.GetUninitializedObject(typeof(Tree));
static IReflectedField<float> Get(IReflectionHelper helper, Tree tree) => Bridge.Alpha(helper, tree, "alpha", true);
var a = NewTree();
var b = NewTree();
var h = MakeHelper();
var x = Get(h, a);
Check(ReferenceEquals(x, Get(h, a)), "same tree not reused");
Get(h, b).SetValue(0.75f);
var external = h.GetField<float>(a, "alpha");
foreach (float alpha in new[] { 1f, 0.95f, 0.25f, 0.25f, 0.3f, 1f })
{
    external.SetValue(0.123f);
    Get(h, a).SetValue(alpha);
    Check(external.GetValue() == alpha && Get(h, b).GetValue() == 0.75f, "field alias or skipped write");
}
Check(!ReferenceEquals(x, Bridge.Alpha(h, a, "alpha", false)), "optional field");
Context.IsMultiplayer = true;
Check(!ReferenceEquals(x, Get(h, a)), "multiplayer fallback");
Context.IsMultiplayer = false;
Check(!ReferenceEquals(x, Get(MakeHelper(), a)), "helper replaced");
try { Bridge.Alpha(h, a, "unknown_field", true); throw new InvalidOperationException("missing field"); }
catch (InvalidOperationException e) when (e.Message.Contains("unknown_field", StringComparison.Ordinal)) { }
[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference Retire(IReflectionHelper helper)
{
    var tree = NewTree();
    Get(helper, tree).SetValue(0.5f);
    return new WeakReference(tree);
}
var weak = Retire(h);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
Check(!weak.IsAlive, "field cache retained a discarded tree");
Console.WriteLine("PASS rewrite guards, fade writes, instance isolation, replacement, multiplayer, weak lifetime");

namespace StardewModdingAPI
{
    // Avoid booting Game1 in this isolated CLR check.
    internal static class Context { public static bool IsMultiplayer { get; set; } }
}
