using Mono.Cecil;
using Mono.Cecil.Cil;
using Bridge = StardewModdingAPI.Framework.ModLoading.HostedFurnitureAppearance;

if (args.Length != 2)
    throw new ArgumentException("Expected paths to AlternativeTextures.dll (8.1.1) and FurnitureFramework.dll (3.3.0).");

const string armchair = "AT.Gintyann_Sunflowerfurniture.Furniture_Blue Armchair";
if (Bridge.SplitCount(armchair, 2, Array.Empty<int>()) != 1 ||
    Bridge.SplitCount(armchair, 2, new[] { 0, 1 }) != 2 ||
    Bridge.SplitCount(armchair, 3, Array.Empty<int>()) != 3 ||
    Bridge.SplitCount("Other.Furniture_Blue Armchair", 2, Array.Empty<int>()) != 2)
    throw new InvalidDataException("Split texture count changed outside the single-image armchair fallback.");

// Both 8.1.1 builds have the paint tool. Only the inspected build with
// the auto-property ID and OrdinalIgnoreCase predicate uses the index.
using (var at = ModuleDefinition.ReadModule(args[0]))
{
    if (at.Mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522"))
        Check(args[0], Bridge.PrepareBucket, "GetSpecificTextureModel->FirstTexture",
            "set_TextureId->TextureIdChanged", "StitchTexturesToModel->SplitCount", "UsePaintBucket->TryPaint");
    else
        Check(args[0], Bridge.PrepareBucket,
            "GetCharacterName->DuckName", "LoadContentPacks->RegisterVariant",
            "StitchTexturesToModel->SplitCount", "UsePaintBucket->TryPaint");
}
CheckLookup();

static void CheckLookup()
{
    string[] a = ["other"], b = ["SLIME"], c = ["slime"];
    var list = new List<string[]> { a, b, c };
    int tests = 0;
    bool Matches(string[] v) { tests++; return StringComparer.OrdinalIgnoreCase.Equals(v[0], "slime"); }
    void Expect(string[] first)
    {
        if (Bridge.FirstTexture(list, Matches, "slime") != first) throw new Exception("stale lookup");
    }
    Expect(b);
    tests = 0;
    if (Bridge.FirstTexture(list, Matches, "SLIME") != b || tests != 1) throw new Exception("missed reuse");
    list[0] = c;
    Expect(c);
    list.Reverse();
    list[0] = a;
    Expect(b);
    a[0] = "Slime";
    Bridge.TextureIdChanged();
    Expect(a);
    list.Clear();
    list.AddRange([b, c, a]);
    Expect(b);
    list.RemoveAt(0);
    Expect(c);
    list.Clear();
    list.Add(["mummy"]);
    bool threw = false;
    try { Bridge.FirstTexture(list, Matches, "slime"); }
    catch (InvalidOperationException) { threw = true; }
    if (!threw) throw new Exception("missing ID no longer throws");
    list.Add(c);
    Expect(c);
    if (Bridge.FirstTexture(new List<string[]> { b }, Matches, "slime") != b) throw new Exception("other manager");
    Console.WriteLine("PASS texture lookup, first match, replacement, rename, reload and misses");
}

Check(args[1], Bridge.PrepareFramework,
    "Entry->Register", "GetOffset->Artwork", "GetSittingDepth->HasSeat",
    "GetSittingDirection->HasSeat", "GetSourceImage->Artwork", "OnButtonPressed->ReserveBucket");

static void Check(string path, Func<ModuleDefinition, bool> prepare, params string[] expected)
{
    using var module = ModuleDefinition.ReadModule(path);
    var mvid = module.Mvid;
    module.Mvid = Guid.Empty;
    if (prepare(module) || Sites(module).Any())
        throw new InvalidDataException("An unsupported image was changed.");
    module.Mvid = mvid;
    if (!prepare(module) || prepare(module))
        throw new InvalidDataException($"Expected one rewrite for {module.Name} ({mvid}).");

    var before = Sites(module).Order(StringComparer.Ordinal).ToArray();
    using var bytes = new MemoryStream();
    module.Write(bytes);
    bytes.Position = 0;
    using var reloaded = ModuleDefinition.ReadModule(bytes);
    var actual = Sites(reloaded).Order(StringComparer.Ordinal).ToArray();
    if (!actual.SequenceEqual(before) || !actual.SequenceEqual(expected.Order(StringComparer.Ordinal)))
        throw new InvalidDataException($"Unexpected hooks in {module.Name}: {string.Join(", ", actual)}");
    Console.WriteLine($"PASS {module.Name} {mvid} ({actual.Length} hooks)");
}

static IEnumerable<string> Sites(ModuleDefinition image)
{
    foreach (var method in image.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
    {
        bool patched = false;
        foreach (var op in method.Body.Instructions)
        {
            if (op.Operand is not MethodReference call || call.DeclaringType.FullName != typeof(Bridge).FullName)
                continue;
            patched = true;
            yield return $"{method.Name}->{call.Name}";
        }
        // Check the new instruction sizes before Cecil can truncate a branch to one byte.
        if (!patched) continue;
        var offsets = new Dictionary<Instruction, int>();
        int offset = 0;
        foreach (var op in method.Body.Instructions)
        {
            offsets.Add(op, offset);
            offset += op.GetSize();
        }
        foreach (var op in method.Body.Instructions)
            if (op.OpCode.OperandType == OperandType.ShortInlineBrTarget &&
                (op.Operand is not Instruction target || !offsets.TryGetValue(target, out int destination) ||
                 destination - offsets[op] - op.GetSize() is < -128 or > 127))
                throw new InvalidDataException($"Invalid branch in {method.FullName}");
    }
}
