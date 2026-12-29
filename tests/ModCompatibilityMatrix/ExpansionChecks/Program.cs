using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;

if (args.Length is not (4 or 5))
    throw new ArgumentException("Expected the Steam DLL directory, SMAPI DLL directory, AlternativeTextures.dll and RidgesideVillage.dll. Optionally add the 8.0.0 AlternativeTextures.dll.");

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

void CheckTexturePatch(string file, string release)
{
    using var textures = RoundTrip(file, "PeacefulEnd.AlternativeTextures", release, ExpansionCompatibility.PrepareTextures);
    if (textures.Mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522"))
    {
        var split = textures.GetType("AlternativeTextures.AlternativeTextures").Methods
            .Single(m => m.Name == "SplitVerticalTexturesToModel");
        var calls = split.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        int redirected = AppContext.GetData("StarDuo.AtSlice") == null ? 0 : 1;
        Check(calls.Count(m => m.Name == "ReadSlice" && m.DeclaringType.Name == "HostedTextureText") == redirected &&
              calls.Count(m => m.Name == "GetData" && m.DeclaringType.Name == "Texture2D") == 1 - redirected,
              "Only redirect the verified Color[] split when both host callbacks are present");
    }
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
    var main = textures.GetType("AlternativeTextures.AlternativeTextures");
    var tools = textures.GetType("AlternativeTextures.Framework.Patches.Tools.ToolPatch");
    foreach (string name in new[]{"LeftClickPaintBrush", "RightClickPaintBrush", "LeftClickSprayCan", "RightClickSprayCan"})
        Check(main.Methods.Single(m => m.Name == name && !m.IsStatic).Parameters.Count == 3, "Touch binding " + name);
    foreach (string name in new[]{"UsePaintBucket", "UseTextureCatalogue"})
        Check(tools.Methods.Any(m => m.Name == name && m.IsStatic), "Tool binding " + name);
    if (release == "8.0.0")
    {
        var factory = textures.GetType("AlternativeTextures.Framework.Patches.PatchTemplate");
        foreach (string key in new[] { "PaintBucket", "Scissors", "PaintBrush", "SprayCan", "Catalogue" })
        {
            var create = factory.Methods.Single(m => m.Name == "Get" + key + "Tool" && m.IsStatic);
            Check(create.Body.Instructions.Any(i => i.Operand as string == "AlternativeTextures." + key + "Flag"),
                "8.0.0 tool marker " + key);
        }
    }
    var attr = textures.ImportReference(typeof(StarDuo.ModRuntime.OriginalBodyAttribute).GetConstructor([typeof(string), typeof(string)])!);
    var generated = textures.ImportReference(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes)!);
    foreach (var (typeName, names) in ExpansionCompatibility.TextureReversePatches)
        foreach (var name in names)
            PreparedEntry.Add(textures.GetType(typeName).Methods.Single(m => m.Name == name && m.IsStatic), attr, generated);
    using var output = new MemoryStream();
    textures.Write(output);
    using var revised = ModuleDefinition.ReadModule(new MemoryStream(output.ToArray()));
    foreach (var (typeName, names) in ExpansionCompatibility.TextureReversePatches)
    {
        var owner = revised.GetType(typeName);
        foreach (var name in names)
        {
            var method = owner.Methods.Single(m => m.Name == name);
            var marker = method.CustomAttributes.Single(a => a.AttributeType.FullName == typeof(StarDuo.ModRuntime.OriginalBodyAttribute).FullName);
            Check(owner.Methods.Any(m => m.Name == (string)marker.ConstructorArguments[0].Value)
                && owner.Fields.Any(f => f.Name == (string)marker.ConstructorArguments[1].Value), "Missing prepared entry for " + name);
        }
    }
    Console.WriteLine("PASS Alternative Textures " + release + " reverse patch slots and mobile bindings");
}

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
CheckTexturePatch(args[2], "8.1.1");
if (args.Length == 5) CheckTexturePatch(args[4], "8.0.0");

SliceChecks.Run(args[2], CheckTexturePatch, Check);
AudioChecks.Run(Check);
ExpansionTextChecks.Run(Check);
RidgePanoramaChecks.Run(Check);

// Both authors' packages contain the same DLL. Do not inject the 2.5.18
// content token into the stock 2.5.17 configuration.
using (var earlier = RoundTrip(args[3], "Rafseazz.RidgesideVillage", "2.5.17", ExpansionCompatibility.PrepareRidgeside))
{
    var quest = earlier.GetType("RidgesideVillage.Questing.QuestFactory").Methods.Single(m => m.Name == "GetRandomHandCraftedQuest");
    Check(quest.Body.Instructions.Any(i => i.Operand is "Data/Quests") &&
          !quest.Body.Instructions.Any(i => i.Operand is "data/quests"), "2.5.17 quest path");
    Check(!earlier.GetType("RidgesideVillage.ModConfig").Fields.Any(f => f.Name == "PortraitStyle"), "Changed 2.5.17 config");
    Console.WriteLine("PASS RSV 2.5.17 fixes quest path while preserving the original portrait config");
}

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
