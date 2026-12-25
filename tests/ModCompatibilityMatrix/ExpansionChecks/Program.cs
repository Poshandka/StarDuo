using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;

if (args.Length != 4)
    throw new ArgumentException("Expected the Steam DLL directory, SMAPI DLL directory, AlternativeTextures.dll and RidgesideVillage.dll.");

using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(args[0]);
resolver.AddSearchDirectory(args[1]);
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);

static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}

// Do not load mod code into the test process or overwrite the input.
ModuleDefinition RoundTrip(string file, string id, string version, Func<string, string?, ModuleDefinition, bool> patch)
{
    using var image = ModuleDefinition.ReadModule(file, new ReaderParameters { AssemblyResolver = resolver });
    var original = image.Mvid;
    Check(!patch(id + ".other", version, image), "Wrong ID");
    Check(!patch(id, "0.0", image), "Wrong version");
    image.Mvid = Guid.NewGuid();
    Check(!patch(id, version, image), "Same version, unknown binary");
    image.Mvid = original;
    Check(patch(id, version, image), $"Unrecognized input {id} {original}");
    Check(!patch(id, version, image), "Repeated rewrite");
    using var buffer = new MemoryStream();
    image.Write(buffer);
    return ModuleDefinition.ReadModule(new MemoryStream(buffer.ToArray()));
}

using var textures = RoundTrip(args[2], "PeacefulEnd.AlternativeTextures", "8.1.1", ExpansionCompatibility.PrepareTextures);
var apply = textures.GetType("AlternativeTextures.Framework.Patches.StandardObjects.ResourceClumpPatch")
    .Methods.Single(m => m.Name == "Apply");
Check(apply.Body.Instructions.Count(i => i.OpCode == OpCodes.Ldtoken &&
    i.Operand is TypeReference { FullName: "System.Nullable`1<System.Int32>" }) == 1, "ResourceClump nullable argument");

Check(textures.GetType("AlternativeTextures.Framework.UI.PaintBucketMenu").Methods.Single(m => m.Name == "draw")
    .Body.Instructions.Count(i => i.Operand is MethodReference { Name: "Hint", DeclaringType.Name: "HostedTextureText" }) == 2,
    "Keep the visible prompt and its sizing text in sync");
var spray = textures.GetType("AlternativeTextures.Framework.UI.SprayCanMenu");
Check(spray.Methods.Single(m => m.Name == "draw").Body.Instructions.Count(i =>
    i.Operand is MethodReference { Name: "SprayLabel", DeclaringType.Name: "HostedTextureText" }) == 5,
    "Spray picker labels");
Check(HostedTextureText.ChineseSprayLabel("All") == "全选" && HostedTextureText.ChineseSprayLabel("unknown") == "unknown",
    "Only known labels are translated");
Check(textures.GetType("AlternativeTextures.AlternativeTextures").Fields.Any(f =>
    f.Name == "_lastSprayCanTile" && f.FieldType.FullName == "Microsoft.Xna.Framework.Point" && !f.IsStatic && !f.IsInitOnly),
    "Separate touch strokes on the same tile");
// The macOS Steam distribution marks these managed libraries as x64. On
// Apple silicon CoreCLR rejects the PE before the model checks can run.
// Use an in-memory copy, keep the same assembly identity and MVID,
// and never apply this to mixed-mode code or to a Mod.
if (OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
    == System.Runtime.InteropServices.Architecture.Arm64)
{
    foreach (string name in new[] { "MonoGame.Framework.dll", "StardewValley.GameData.dll", "xTile.dll" })
    {
        using var data = ModuleDefinition.ReadModule(Path.Combine(args[0], name),
            new ReaderParameters { AssemblyResolver = resolver });
        if (data.Architecture == TargetArchitecture.AMD64)
        {
            Check(data.Name == name && data.Attributes.HasFlag(ModuleAttributes.ILOnly), "Expected Steam IL-only image " + name);
            using var stream = new MemoryStream();
            data.Architecture = TargetArchitecture.I386;
            data.Write(stream);
            stream.Position = 0;
            var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(stream);
            Check(assembly.ManifestModule.ModuleVersionId == data.Mvid, "Test image changed " + name);
        }
        else
            System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(args[0], name)));
    }
}
AudioChecks.Run(Check);
ExpansionTextChecks.Run(Check);
RidgePanoramaChecks.Run(Check);

using var rsv = RoundTrip(args[3], "Rafseazz.RidgesideVillage", "2.5.18", ExpansionCompatibility.PrepareRidgeside);
var quests = rsv.GetType("RidgesideVillage.Questing.QuestFactory").Methods.Single(m => m.Name == "GetRandomHandCraftedQuest");
Check(quests.Body.Instructions.Any(i => i.Operand is "Data/Quests") &&
    !quests.Body.Instructions.Any(i => i.Operand is "data/quests"), "Quest asset casing");
var config = rsv.GetType("RidgesideVillage.ModConfig");
Check(config.Fields.Single(f => f.Name == "PortraitStyle").IsPublic, "Missing portrait config");
var tokens = rsv.GetType("RidgesideVillage.CustomCPTokens");
var registration = tokens.Methods.Single(m => m.Name == "RegisterTokens").Body.Instructions;
Check(registration.Count(i => i.Operand is "PortraitStyle") == 1, "Missing or duplicate token");
var body = tokens.Methods.Single(m => m.Name == "StarDuoPortraitStyle").Body.Instructions;
Check(body.Single(i => i.Operand is MethodReference { Name: "get_Config", HasThis: true }).Previous.OpCode == OpCodes.Ldarg_0,
    "Token must read the instance config");
Console.WriteLine("PASS Alternative Textures and Ridgeside Village compatibility guards and IL round-trip.");
