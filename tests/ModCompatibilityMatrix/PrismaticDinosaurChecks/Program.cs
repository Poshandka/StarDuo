using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI;
using StardewModdingAPI.Framework.ModLoading;
using StardewValley.GameData.Objects;

if (args.Length != 2)
    throw new ArgumentException("Expected the code mod and [CP] Prismatic Dinosaur directories.");

const string Pack = "JollyLlama.PrismaticDinosaur";
const string Rex = Pack + ".Prismatic Pepper Rex";
const string Egg = Pack + ".PrismaticDinosaurEgg";
const string Sprite = "Characters/Monsters/" + Rex;
const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
var code = Read(args[0], "manifest.json");
var cp = Read(args[1], "manifest.json");
var id = code.GetProperty("UniqueID").GetString()!;
var version = code.GetProperty("Version").GetString()!;
if (id != Pack + "Monster" || version != "1.0.1" || code.GetProperty("EntryDll").GetString() != "PrismaticDinosaur.dll" ||
    cp.GetProperty("UniqueID").GetString() != Pack || cp.GetProperty("Version").GetString() != version)
    throw new InvalidDataException("Expected the 1.0.1 code and content pair.");

using var mod = ModuleDefinition.ReadModule(Path.Combine(args[0], "PrismaticDinosaur.dll"));
var mvid = mod.Mvid;
mod.Mvid = Guid.Empty;
if (HostedPatchCompatibility.Prepare(id, version, mod)) throw new Exception("Unknown MVID accepted.");
mod.Mvid = mvid;
if (HostedPatchCompatibility.Prepare(id, "1.0.2", mod) || HostedPatchCompatibility.Prepare("Other.Id", version, mod) ||
    !HostedPatchCompatibility.Prepare(id, version, mod))
    throw new Exception("Incorrect ID, version or MVID guard.");

var patch = mod.GetType("PrismaticDinosaur.Patches.MonsterPatcher");
var apply = patch.Methods.Single(m => m.Name == "Apply");
if (apply.Body.Instructions.Count(i => i.Operand is MethodReference { Name: "ConstructionSite" }) != 1)
    throw new Exception("Missing or duplicate constructor redirect.");

// Replace only the test copy's Random constructor after the real rewrite.
// Exercise the author's original comparison at either side of its threshold.
var prefix = patch.Methods.Single(m => m.Name == "MonsterConstructor_Prefix");
var rng = prefix.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj &&
    i.Operand is MethodReference { DeclaringType.FullName: "System.Random" });
rng.Operand = mod.ImportReference(typeof(FixedRandom).GetConstructor(Type.EmptyTypes)!);
using var buffer = new MemoryStream();
mod.Write(buffer);
buffer.Position = 0;
var assembly = AssemblyLoadContext.Default.LoadFromStream(buffer);
var monitor = DispatchProxy.Create<IMonitor, Diagnostic>();
var diagnostic = (Diagnostic)monitor;
var spawn = GetPrefix("MonsterPatcher", "MonsterConstructor_Prefix");
var drop = GetPrefix("DinoMonsterPatcher", "getExtraDropItems_Prefix");

// Replay just the relevant CP entries and asset names. No save or game startup.
var assets = Game1.content;
var record = Entry("Monsters", Rex).GetString()!;
var texture = Entry("Objects", Egg).GetProperty("Texture").GetString()!;
foreach (var change in Read(args[1], "content.json").GetProperty("Changes").EnumerateArray())
{
    if (change.GetProperty("Action").GetString() != "Load") continue;
    foreach (var target in change.GetProperty("Target").GetString()!.Split(',', StringSplitOptions.TrimEntries))
    {
        if (target != Sprite && target != texture) continue;
        var path = change.GetProperty("FromFile").GetString()!.Replace("{{TargetWithoutPath}}", target.Split('/').Last());
        if (!File.Exists(Path.Combine(args[1], path))) throw new FileNotFoundException(path);
        assets.Textures.Add(target);
    }
}
if (!assets.Textures.SetEquals([Sprite, texture])) throw new InvalidDataException("Missing CP texture mapping.");
Check("Green Slime", "Green Slime");
Check("Pepper Rex", "Pepper Rex", roll: 0.1);
CheckMissing("Data/Monsters/");
assets.Monsters[Rex] = "";
CheckMissing("Data/Monsters/");
assets.Monsters[Rex] = record;
CheckMissing("Data/Objects/");
Game1.objectData[Egg] = new ObjectData { Texture = texture };
CheckMissing("Data/Objects/");
ItemRegistry.Registered = "(O)" + Egg;
Check("Pepper Rex", Rex);
assets.Textures.Remove(Sprite);
CheckMissing(Sprite);
assets.Textures.Add(Sprite);
assets.Textures.Remove(texture);
CheckMissing(texture);
assets.Textures.Add(texture);
Check("Pepper Rex", Rex);
assets.Fail = true;
CheckMissing(nameof(InvalidDataException));
assets.Fail = false;
Check("Pepper Rex", Rex);
Game1.objectData.Remove(Egg);
CheckMissing("Data/Objects/");

// A previously spawned variant may outlive the egg registration. No game
// constructor runs here: the real prefix only needs Character.name.
var dino = RuntimeHelpers.GetUninitializedObject(drop.GetParameters()[0].ParameterType);
var field = dino.GetType().Assembly.GetType("StardewValley.Character")!.GetField("name",
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
foreach (string name in new[] { "Pepper Rex", Rex })
{
    diagnostic.Last = null;
    field.SetValue(dino, Activator.CreateInstance(field.FieldType, name));
    object?[] call = [dino, null];
    if (drop.Invoke(null, call) is not true || call[1] != null || (diagnostic.Last != null) != (name == Rex))
        throw new Exception("Expected an untouched vanilla drop result for " + name);
}
Console.WriteLine($"PASS {mvid}: guards, redirect, RNG, content loss/recovery, vanilla drop fallback");

void CheckMissing(string asset) => Check("Pepper Rex", "Pepper Rex", asset);
void Check(string input, string expected, string? missing = null, double roll = 0)
{
    diagnostic.Last = null;
    FixedRandom.Roll = roll;
    object?[] call = [null, input, null];
    if (spawn.Invoke(null, call) is not true || !Equals(call[1], expected) ||
        (missing == null ? diagnostic.Last != null : diagnostic.Last?.Contains(missing) != true))
        throw new Exception($"Spawn {input}, expected {expected}, missing={missing}, got {call[1]} / {diagnostic.Last}");
}

MethodInfo GetPrefix(string type, string name)
{
    var owner = assembly.GetType("PrismaticDinosaur.Patches." + type, true)!;
    owner.GetField("Monitor", Static)!.SetValue(null, monitor);
    return owner.GetMethod(name, Static)!;
}

JsonElement Entry(string table, string key) => Read(args[1], $"Data/{table}.json").GetProperty("Changes").EnumerateArray()
    .Single(x => x.GetProperty("Target").GetString() == "Data/" + table).GetProperty("Entries").GetProperty(key);

static JsonElement Read(string dir, string file) =>
    JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir, file)).Replace("{{ModId}}", Pack));
