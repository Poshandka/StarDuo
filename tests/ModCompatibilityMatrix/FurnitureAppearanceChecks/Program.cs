using Mono.Cecil;
using Mono.Cecil.Cil;
using Bridge = StardewModdingAPI.Framework.ModLoading.HostedFurnitureAppearance;

if (args.Length != 2)
    throw new ArgumentException("Expected paths to AlternativeTextures.dll (8.1.1) and FurnitureFramework.dll (3.3.0).");

if (!Bridge.IsDefaultVariation("-1") ||
    new string?[]{null,"","0","-01","-1 ","1","invalid"}.Any(Bridge.IsDefaultVariation))
    throw new Exception("only explicit, current default variations may bypass model lookup");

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
        Check(args[0], Bridge.PrepareBucket, "Entry->RegisterPaint", "LeftClickPaintBrush->TryBrush", "RightClickPaintBrush->TryBrush",
            "AddAlternativeTexture->TextureIdChanged", "UpdateTexture->TextureIdChanged", "SetTextureStatus->TextureIdChanged",
            "UpdatePostfix->OffsiteDefault", "GetSpecificTextureModel->FirstTexture",
            "GetSpecificTextureModel->IndexedTexture", "IsTextureVariationDisabled->EmptyVariations",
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
    "draw->SelectedSheet", "drawAtNonTileSpot->SelectedSheet", "Entry->Register", "GetOffset->Artwork", "GetSittingDepth->HasSeat",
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

    if (mvid == new Guid("67fe10c8-89f0-4f1c-acd9-ad97a427f522") &&
        Environment.GetEnvironmentVariable("STARDUO_TEST_TRUSTED_AT") == "1")
        CheckRuntime(module);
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

static void CheckRuntime(ModuleDefinition module)
{
    // Use isolated objects with the real rewritten lookup IL, without starting the game.
    using var buffer = new MemoryStream();
    module.Write(buffer);
    var assembly = System.Reflection.Assembly.Load(buffer.ToArray());
    Type TypeFor(string name) => assembly.GetType("AlternativeTextures.Framework." + name, true)!;
    object New(Type t) => System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
    var manager = New(TypeFor("Managers.TextureManager"));
    var model = TypeFor("Models.AlternativeTextureModel");
    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SLIME" };
    var entries = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(model))!;
    var id = model.GetProperty("TextureId", flags)!;
    manager.GetType().GetField("_alternativeTextures", flags)!.SetValue(manager, entries);
    manager.GetType().GetField("_textureIdsInsensitive", flags)!.SetValue(manager, ids);
    var find = manager.GetType().GetMethod("GetSpecificTextureModel", flags)!.CreateDelegate<Func<string, object?>>(manager);
    var first = New(model);
    var second = New(model);
    id.SetValue(first, "mummy");
    id.SetValue(second, "slime");
    entries.Add(first);
    entries.Add(second);
    if (find("slime") != second || find("SLIME") != second) throw new Exception("lookup");
    ids.Clear();
    if (find("slime") != null) throw new Exception("manager gate");
    ids.Add("slime");
    id.SetValue(first, "Slime");
    if (find("slime") != first) throw new Exception("rename");
    entries[0] = second;
    if (find("slime") != second) throw new Exception("same-count replacement");
    entries.Clear();
    bool threw = false;
    try { find("slime"); }
    catch (InvalidOperationException) { threw = true; }
    if (!threw) throw new Exception("missing model");
    entries.Add(first);
    if (find("slime") != first) throw new Exception("reload");

    var config = New(TypeFor("External.GenericModConfigMenu.ModConfig"));
    var disabled = config.GetType().GetProperty("DisabledTextures", flags)!;
    var variations = (System.Collections.IList)Activator.CreateInstance(disabled.PropertyType)!;
    disabled.SetValue(config, variations);
    var blocked = config.GetType().GetMethod("IsTextureVariationDisabled", flags)!
        .CreateDelegate<Func<string, int, bool>>(config);
    if (blocked("slime", 3)) throw new Exception("empty list");
    var entry = New(TypeFor("Models.DisabledTextureModel"));
    entry.GetType().GetProperty("TextureId", flags)!.SetValue(entry, "SLIME");
    var disabledIds = new List<int> { 3 };
    entry.GetType().GetProperty("DisabledVariations", flags)!.SetValue(entry, disabledIds);
    variations.Add(entry);
    if (!blocked("slime", 3) || blocked("slime", 4)) throw new Exception("disabled variation");
    disabledIds.Clear();
    if (blocked("slime", 3)) throw new Exception("re-enabled variation");
    variations.Clear();
    if (blocked("slime", 3)) throw new Exception("clear");
    Console.WriteLine("PASS live ID gate, rewritten texture lookup and immediate configuration changes");
}
