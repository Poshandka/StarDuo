using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using Assembly = System.Reflection.Assembly;

int checks = 0;
HudIconChecks.Run(Check);
ModConfigRowChecks.Run(Check);
SceneDelegateChecks.Run(Check);
SpritePairChecks.Run(Check);
TranspiledLoopChecks.Run(Check);
void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
    checks++;
}

{
    const string slot = "StarDuo.IsolatedAppData";
    var priorProfileData = AppContext.GetData(slot);
    var appData = Environment.SpecialFolder.ApplicationData;
    var standard = Environment.GetFolderPath(appData);
    try
    {
        AppContext.SetData(slot, null);
        Check(StarDuo.ModRuntime.ProfilePaths.GetFolderPath(appData) == standard, "normal profile");
        Check(HostedDesktopApi.Folder(appData) == standard,"normal mod profile");
        AppContext.SetData(slot, "relative");
        Check(StarDuo.ModRuntime.ProfilePaths.GetFolderPath(appData) == standard, "relative profile ignored");
        Check(HostedDesktopApi.Folder(appData) == standard,"relative mod profile ignored");
        var root = Path.Combine(Path.GetTempPath(), "test-profile", "Data");
        AppContext.SetData(slot, root);
        Check(StarDuo.ModRuntime.ProfilePaths.GetFolderPath(appData) == root, "isolated preferences");
        Check(HostedDesktopApi.Folder(appData) == root, "Custom Farm Loader sees the same isolated profile");
        string nested = Path.Combine(Path.GetTempPath(),"isolated-mod-test-"+Guid.NewGuid().ToString("N"));
        AppContext.SetData(slot,nested);
        try
        {
            Check(HostedDesktopApi.FolderWithOption(appData,Environment.SpecialFolderOption.DoNotVerify) == nested
                && !Directory.Exists(nested), "mod profile lookup need not create a folder");
            Check(HostedDesktopApi.FolderWithOption(appData,Environment.SpecialFolderOption.Create) == nested
                && Directory.Exists(nested), "explicit creation stays under test profile");
        }
        finally
        {
            if (Directory.Exists(nested)) Directory.Delete(nested);
            AppContext.SetData(slot,root);
        }
        var other = Environment.SpecialFolder.MyDocuments;
        Check(StarDuo.ModRuntime.ProfilePaths.GetFolderPath(other) == Environment.GetFolderPath(other), "other paths unchanged");
    }
    finally { AppContext.SetData(slot, priorProfileData); }
}

// The expanded desert atlas combines rock, vegetation and the shrine.
// The remaining rows are unrelated (including the northern shore).
{
    sbyte[] stamp = { 1, 0, 1, 1, 2, 0, 0, 1, -1, 1, 0, 1, 0, 0, 0 };
    var source = stamp.Concat(Enumerable.Range(0, 18).Select(n => (sbyte)(-n - 1))).ToArray();
    var saved = source.ToArray();
    var local = OasisGround.CliffSurface(source);
    Check(local is not null && local.Take(15).All(x => x == -1), "embedded cliff follows the existing mesh");
    Check(local!.Skip(15).SequenceEqual(saved.Skip(15)) && source.SequenceEqual(saved), "preserve shore and shared catalog");
    Check(OasisGround.CliffSurface(local) == null, "already fixed catalog");
    Check(OasisGround.CliffSurface(null) == null && OasisGround.CliffSurface(source[..32]) == null &&
          OasisGround.CliffSurface(source.Append((sbyte)1).ToArray()) == null, "unknown catalog shape");
    for (int cell = 0; cell < stamp.Length; cell++)
    {
        var changed = source.ToArray();
        changed[cell]++;
        Check(OasisGround.CliffSurface(changed) == null, "custom cliff metadata must win");
    }
}

// The mobile projector only fixes the facade if both ends of every tile
// share exactly the same lift. The rest of the map must keep its terrain.
foreach (int height in new[] { 60, 72 })
{
    var ground = new OasisGround();
    const int stride = 51;
    float[] source = Enumerable.Range(0, stride * (height + 1)).Select(i => 200f + i / stride + (i % stride) * .7f).ToArray();
    var field = (float[])source.Clone();
    ground.Fit(50, height, 0, field);
    float level = source[52 * stride + 7];
    Check(Enumerable.Range(3, 9).All(x => field[51 * stride + x] == level && field[52 * stride + x] == level), "level shop base");
    Check(Enumerable.Range(0, source.Length).All(i => i % stride is >= 1 and <= 15 && i / stride is >= 44 and <= 55 || field[i] == source[i]), "preserve adjacent terrain");
    int edge = 48 * stride + 14;
    Check(field[edge] > level && field[edge] < source[edge], "blend patio edges");
    foreach (float obstacle in new[] { float.NaN, level - 48, level + 49 })
    {
        field = (float[])source.Clone();
        field[55 * stride + 15] = obstacle;
        var unmodified = (float[])field.Clone();
        ground.Fit(50, height, 0, field);
        Check(unmodified.SequenceEqual(field), "no partial changes on unsupported slopes");
    }
    field = (float[])source.Clone();
    ground.Fit(50, height, 1, field);
    ground.Fit(50, height == 60 ? 72 : 60, 0, field);
    Check(source.SequenceEqual(field), "skip gullies and mismatched grids");
}

// Model the wide viewport at the south edge. A projection still needs
// horizontal following even though its unprojected span exceeds the map.
{
    var ground = new OasisGround();
    float[] field = Enumerable.Repeat(220f, 51 * 61).ToArray();
    Array.Fill(field, 0f, 60 * 51, 51);
    int x = -13, y = 2073;
    ground.Follow(3227, 2224, .35f, 416, 3360, -13, ref x, ref y);
    Check(x == -13 && y == 2073, "unverified grid keeps native camera");
    ground.Fit(50, 60, 0, field);
    (float center, float zoom) Lens(OasisGround origin, int vx, int vy, int width, int height, float strength)
    {
        float center = width * .5f, zoom = 1f + strength;
        origin.ApplyLens(vx, vy, width, height, ref center, ref zoom);
        return (center, zoom);
    }

    // A phone at 75% can see more than 50 tiles. Keep both edges covered
    // even while its optical axis follows the shop door rather than map center.
    foreach (int width in new[] { 2622, 3199, 3200, 3227, 3496, 3816 })
    foreach (float strength in new[] { .15f, .35f, .6f })
    {
        float? previousZoom = null;
        foreach (int px in new[] { 160, 416, 1600, 2784, 3040 })
        {
            int vanilla = width > 3200 ? (3200 - width) / 2 : Math.Clamp(px - width / 2, 0, 3200 - width);
            x = vanilla; y = 2073;
            ground.Follow(width, 2224, strength, px, 3360, vanilla, ref x, ref y);
            var (center, zoom) = Lens(ground, x, y, width, 2224, strength);
            Check(Lens(ground, x + 1, y, width, 2224, strength) == (width * .5f, 1f + strength), "stale viewport has no lens correction");
            Check(zoom == (previousZoom ?? zoom), "no zoom pumping while walking");
            previousZoom = zoom;
            float scale = zoom - strength;
            Check(center - px * scale <= .01f && center + (3200 - px) * scale >= width - .01f, "cover both upper corners");
            float projectedX = center + (px - x - center) * zoom / (1 + strength * (1112 - (3360 - y)) / 1112);
            float projectedBottom = 1112 + (3840 - y - 1112) * zoom / (1 + strength * (1112 - (3840 - y - 220)) / 1112);
            Check(projectedX >= 96 && projectedX <= width - 96, "wide view player remains visible");
            Check(projectedBottom >= 2224 && y >= 3840 - 2224, "lower cliff still covers the view");
        }
    }
    // Framing must not push a centered player across the toolbar flip
    // threshold. South edge coverage still takes precedence if necessary.
    foreach (var (width, height) in new[] { (3248, 1500), (3496, 1608), (3816, 1760) })
    {
        int vanilla = (3200 - width) / 2;
        int half = height / 2;
        x = vanilla; y = 3360 - half;
        ground.Follow(width, height, .35f, 416, 3360, vanilla, ref x, ref y);
        var lens = Lens(ground, x, y, width, height, .35f);
        float lost = half - half / (lens.zoom - .35f);
        int offset = 3360 - y - half;
        Check(offset <= 64 && Math.Abs(offset - Math.Min(64, lost)) <= .5f, "door view preserves toolbar side");
        Check(lens.center == 416 - x, "door remains centered under the player");
        float south = half + (3840 - y - half) * lens.zoom / (1 + .35f * (half - (3840 - y - 220)) / half);
        Check(south >= height, "door view covers the southern edge");
    }
    x = 100; y = 1800;
    ground.Follow(1668, 1210, .35f, 934, 2405, 100, ref x, ref y);
    Check(x == 100 && y == 1800 && Lens(ground, x, y, 1668, 1210, .35f) == (834f, 1.35f), "ordinary viewport left alone");
    var flat = new OasisGround(useTerrain: false);
    field[51 * 52 + 8] += 5;
    var flatCopy = (float[])field.Clone();
    flat.Fit(50, 60, 0, field);
    x = -13; y = 2073;
    flat.Follow(3227, 2224, .35f, 416, 3360, -13, ref x, ref y);
    Check(y == 2073 && field.SequenceEqual(flatCopy), "flat mode preserves native bottom and heights");
    Check(Lens(flat, x, y, 3227, 2224, .35f).center == 416 - x, "flat mode still centers on the player near the shop");
    flat.Follow(3227, 2224, float.NaN, 416, 3360, -13, ref x, ref y);
    Check(Lens(flat, x, y, 3227, 2224, .35f) == (1613.5f, 1.35f), "invalid follow clears previous focus");
    field[49 * 51 + 25] = float.NaN;
    ground.Fit(50, 60, 0, field);
    x = -80;
    ground.Follow(3227, 2224, .35f, 416, 3360, -13, ref x, ref y);
    Check(x == -80 && y == 2073 && Lens(ground, x, y, 3227, 2224, .35f) == (1613.5f, 1.35f),
        "bad center sample leaves both camera coordinates untouched");
}

// Generate a tiny desktop assembly so the test actually executes the rewritten IL.
using var fixture = AssemblyDefinition.CreateAssembly(new("ExampleMod", new Version(1, 0)), "ExampleMod.dll", ModuleKind.Dll);
var module = fixture.MainModule;
var entry = new TypeDefinition("Example", "Mod", TypeAttributes.Public, module.TypeSystem.Object);
module.Types.Add(entry);
ILProcessor Method(string name)
{
    var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.String);
    entry.Methods.Add(method);
    return method.Body.GetILProcessor();
}

foreach (string name in new[] { "Location", "CodeBase" })
{
    var il = Method(name);
    il.Emit(OpCodes.Call, module.ImportReference(typeof(Assembly).GetMethod("GetExecutingAssembly")!));
    il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(Assembly).GetProperty(name)!.GetMethod!));
    il.Emit(OpCodes.Ret);
}

HostedModPaths Inspect()
{
    var paths = HostedModPaths.Create(module, true)!;
    foreach (var method in entry.Methods)
        foreach (var instruction in method.Body.Instructions)
            paths.Inspect(instruction);
    return paths;
}

Check(HostedModPaths.Create(module, false) == null, "disabled");
module.Attributes |= ModuleAttributes.StrongNameSigned;
Check(HostedModPaths.Create(module, true) == null, "signed library");
module.Attributes &= ~ModuleAttributes.StrongNameSigned;
Check(!Inspect().Finish(false), "location alone must not force memory loading");
using var original = new MemoryStream();
fixture.Write(original);
var before = Assembly.Load(original.ToArray());
Check(before.Location == "" && HostedModPaths.Location(before) == "", "unregistered in-memory DLL");
using (var memoryMod = AssemblyDefinition.ReadAssembly(new MemoryStream(original.ToArray())))
{
    var paths = HostedModPaths.Create(memoryMod.MainModule, true)!;
    foreach (var method in memoryMod.MainModule.GetType("Example.Mod").Methods)
        foreach (var instruction in method.Body.Instructions)
            paths.Inspect(instruction);
    Check(paths.Finish(true) && paths.AssemblyPaths == 2 && paths.ResourcePaths == 0, "already rewritten DLL");
}

void PathMethod(string name, string path, string operation = "Combine")
{
    var il = Method(name);
    il.Emit(OpCodes.Ldstr, "mod");
    il.Emit(OpCodes.Ldstr, path);
    il.Emit(OpCodes.Call, module.ImportReference(typeof(Path).GetMethod(operation, [typeof(string), typeof(string)])!));
    il.Emit(OpCodes.Ret);
}
PathMethod("Image", @"assets\图标 1.png");
PathMethod("Translation", @"i18n\zh.json", "Join");
PathMethod("Escape", @"assets\..\outside");
PathMethod("Unrelated", @"save\file");
PathMethod("Absolute", @"C:\assets\image.png");
void Parts(string name, string category, string folder, string file)
{
    var il = Method(name);
    il.Emit(OpCodes.Ldstr, "mod");
    il.Emit(OpCodes.Ldstr, category);
    il.Emit(OpCodes.Ldstr, folder);
    il.Emit(OpCodes.Ldstr, file);
    il.Emit(OpCodes.Call, module.ImportReference(typeof(Path).GetMethod(nameof(Path.Combine),
        [typeof(string), typeof(string), typeof(string), typeof(string)])!));
    il.Emit(OpCodes.Ret);
}
Parts("Folders", @"assets\season", @"spring\icons", "物品.png");
Parts("Nested", "i18n", @"mobile\labels", "zh.json");
Parts("Escaping", @"assets\season", @"..\..", "other.png");
Parts("AbsoluteTail", @"assets\season", "winter", @"C:\other.png");
Parts("UnrelatedParts", "Data", @"custom\assets", "other.png");
var text = Method("Text");
text.Emit(OpCodes.Ldstr, @"assets\text");
text.Emit(OpCodes.Ret);

var rewrite = Inspect();
Check(rewrite.Finish(false) && rewrite.AssemblyPaths == 2 && rewrite.ResourcePaths == 5, "rewrite counts");
Check(!Inspect().Finish(true), "idempotent");
using var rewritten = new MemoryStream();
fixture.Write(rewritten);
string Call(Assembly assembly, string name) =>
    (string)assembly.GetType("Example.Mod")!.GetMethod(name)!.Invoke(null, null)!;

var home = Directory.CreateTempSubdirectory("mod-check-");
try
{
    var first = Assembly.Load(rewritten.ToArray());
    var second = Assembly.Load(rewritten.ToArray());
    var dir = home.CreateSubdirectory("示例 #1");
    var source = Path.Combine(dir.FullName, "ExampleMod.dll");
    File.WriteAllBytes(source, original.ToArray());
    var other = Path.Combine(home.FullName, "ExampleMod.dll");
    File.WriteAllBytes(other, original.ToArray());
    HostedModPaths.Register(first, source);
    HostedModPaths.Register(second, other);
    Check(Call(first, "Location") == source && Call(second, "Location") == other, "same name and MVID, different files");
    Check(new Uri(Call(first, "CodeBase")).LocalPath == source, "escaped file URI");
    Check(HostedModPaths.Location(typeof(Program).Assembly) == typeof(Program).Assembly.Location, "real path preserved");
    Check(HostedModPaths.Location(before) == "", "unknown instance still untouched");
    string folder = Path.GetDirectoryName(Call(first, "Location"))!;
    dir.CreateSubdirectory("mod/assets");
    File.WriteAllText(Path.Combine(dir.FullName, "mod/assets/图标 1.png"), "ok");
    Check(File.ReadAllText(Path.Combine(folder, Call(first, "Image"))) == "ok", "read sibling asset");
    Check(Call(first, "Translation") == "mod/i18n/zh.json", "translation");
    Check(Call(first, "Escape") == @"mod/assets\..\outside", "traversal not rewritten");
    Check(Call(first, "Unrelated") == @"mod/save\file", "unrelated path");
    Check(Call(first, "Absolute") == @"mod/C:\assets\image.png", "absolute path");
    Check(Call(first, "Text") == @"assets\text", "standalone string");
    Check(Call(first, "Folders") == "mod/assets/season/spring/icons/物品.png", "two subdirectories");
    Check(Call(first, "Nested") == "mod/i18n/mobile/labels/zh.json", "literal subtree");
    Check(Call(first, "Escaping") == @"mod/assets\season/..\../other.png", "reject parent in a later argument");
    Check(Call(first, "AbsoluteTail") == @"mod/assets\season/winter/C:\other.png", "reject drive in a later argument");
    Check(Call(first, "UnrelatedParts") == @"mod/Data/custom\assets/other.png", "leave unrelated trees alone");
    ModApiChecks.Run(Check, home.FullName);
    MovePreviewChecks.Run(Check);
    ProjectedWaterChecks.Run(Check);
    WaterFishChecks.Run(Check);
    DepthBatchChecks.Run(Check);
    DrawHookChecks.Run(Check);
    // The SpaceCore hooks still own both live virtual-currency dictionaries.
    // Only the culture-sensitive StartsWith result is memoized.
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { previous, System.Globalization.CultureInfo.InvariantCulture,
                                             (System.Globalization.CultureInfo)previous.Clone() })
            {
                System.Globalization.CultureInfo.CurrentCulture = culture;
                foreach (var id in new[] { "(O)390", "(O)390", "(P)390", "(O)390", "(O)72", "(O)749", "(O)386",
                    "(O)\u0300", "（O）390", "(O)\0" + new string('x', 48), "(O)", "", "390" })
                    foreach (string prefix in new[] { "(O)", "(P)", "(O)" })
                        Check(StarDuo.ModRuntime.DebrisCapacity.HasObjectPrefix(id, prefix) == id.StartsWith(prefix),
                            "SpaceCore object prefix matches current culture");
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }
    AssemblyReferenceChecks.Run(Check);
    ReferenceNameChecks.Run(Check);
    TitleSheetChecks.Run(Check);
    SaveXmlChecks.Run(Check);
    SourceLocalChecks.Run(Check);
    SaveBufferChecks.Run(Check, home.FullName);
    OfflinePairChecks.Run(Check);
    NightEditsChecks.Run(Check);
    ItemFieldNameChecks.Run(Check);
    LightingKernelChecks.Run(Check);
    LightingMapChecks.Run(Check);
    LightingSheetChecks.Run(Check);
    TextureSliceChecks.Run(Check);
    TileRowChecks.Run(Check);
    TileEditChecks.Run(Check);
    if (args is ["--shader", var shader, var gameDir])
        TileEditChecks.CheckModule(shader, gameDir, Check);
}
finally { home.Delete(recursive: true); }
Console.WriteLine($"Passed {checks} hosted Mod compatibility checks.");
