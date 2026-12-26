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

Check(args[0], Bridge.PrepareBucket,
    "GetCharacterName->DuckName", "LoadContentPacks->RegisterVariant",
    "StitchTexturesToModel->SplitCount", "UsePaintBucket->TryPaint");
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
