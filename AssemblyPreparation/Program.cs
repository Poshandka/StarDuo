using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;
using Attr = Mono.Cecil.MethodAttributes;

string? pairedTile = args.Length == 4 && args[0] == "tmx-lookup" ? args[3] : null;
bool mobileLookup = args.Length == 3 && args[0] == "mobile-tmx-lookup";
if (mobileLookup) args[0] = "tmx-lookup";
if (pairedTile != null) args = args[..3];
bool compactTile = args.Length == 3 && args[0] == "tmx-tile-hooks";
if (compactTile) args[0] = "render-hooks";
bool portableTiles = args.Length == 3 && args[0] == "portable-tile-hooks";
if (portableTiles) args[0] = "render-hooks";
if (args.Length != 3 || args[0] is not ("instrument" or "data-hooks" or "render-hooks" or "xml-hooks" or "smapi-hooks" or "tmx-lookup" or "harmony" or "audit" or "dump" or "public-key" or "prepared-xml" or "source-symbols"))
{
    Console.Error.WriteLine("Usage: AssemblyPreparation instrument|data-hooks|render-hooks|xml-hooks|smapi-hooks|tmx-lookup|harmony|source-symbols <input assembly> <output file> | audit <game assembly> <framework assembly>");
    return 64;
}
var source = Path.GetFullPath(args[1]);
var target = Path.GetFullPath(args[2]);
if (source == target) throw new ArgumentException("Source assemblies must remain unchanged.");
if (args[0] == "source-symbols")
{
    var bytes = SourceSymbols.WriteImage(source, target);
    Console.WriteLine(JsonSerializer.Serialize(new { Source = source, Target = target, SourceSymbolBytes = bytes }));
    return 0;
}
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(source)!);
resolver.AddSearchDirectory(Path.Combine(Path.GetDirectoryName(source)!,"../GameInputs"));
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(PreparedXmlSerializers).Assembly.Location)!);
resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
resolver.AddSearchDirectory(Path.Combine(Path.GetDirectoryName(source)!, "smapi-internal"));
using var original = File.OpenRead(source);
using var assembly = AssemblyDefinition.ReadAssembly(original, new ReaderParameters { AssemblyResolver = resolver });
var module = assembly.MainModule;
if (args[0] == "instrument" && assembly.Name.Name == "Stardew Valley")
    PreparedEntry.VerifyCore(module, original);
if (portableTiles && assembly.Name.Name != "xTile") throw new ArgumentException("Expected xTile input.");
if (args[0] == "tmx-lookup")
{
    Console.WriteLine(JsonSerializer.Serialize(new { StaticTmxLookup = TmxLookup.Prepare(source, target, assembly, pairedTile, mobileLookup) }));
    return 0;
}
if(args[0]=="prepared-xml")
{
    int count=0;
    foreach(var method in AllTypes(module.Types).SelectMany(type=>type.Methods).Where(method=>method.HasBody))
        foreach(var instruction in method.Body.Instructions)
            if(instruction.OpCode==OpCodes.Newobj&&instruction.Operand is MethodReference constructor
                &&constructor.DeclaringType.FullName=="System.Xml.Serialization.XmlSerializer"
                &&constructor.Parameters.Count is 1 or 2&&constructor.Parameters[0].ParameterType.FullName=="System.Type"
                &&(constructor.Parameters.Count==1||constructor.Parameters[1].ParameterType.FullName=="System.Type[]"))
            {
                var types=constructor.Parameters.Count==1?new[]{typeof(Type)}:new[]{typeof(Type),typeof(Type[])};
                instruction.OpCode=OpCodes.Call;instruction.Operand=module.ImportReference(typeof(PreparedXmlSerializers).GetMethod("Create",types)!);count++;
            }
    if(count==0)throw new InvalidOperationException("No original XML constructors matched.");
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    assembly.Write(target,new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
    Console.WriteLine(JsonSerializer.Serialize(new{Source=source,Target=target,PreparedXmlConstructors=count}));return 0;
}
if (args[0] == "public-key")
{
    if (!assembly.Name.HasPublicKey) throw new ArgumentException("The input assembly has no public signing identity.");
    File.WriteAllBytes(target, assembly.Name.PublicKey);
    Console.WriteLine("Exported the assembly's public signing identity.");
    return 0;
}
if (args[0] == "dump")
{
    var selector = args[2].Split("::", 2);
    var type = module.GetType(selector[0]) ?? throw new ArgumentException("Type not found: " + selector[0]);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Assembly = assembly.Name.FullName,
        Type = type.FullName,
        Fields = type.Fields.Select(field => new { field.Name, Type = field.FieldType.FullName, Attributes = field.Attributes.ToString(), CustomAttributes = field.CustomAttributes.Select(attribute => attribute.AttributeType.FullName) }),
        Properties = type.Properties.Select(property => new { property.Name, Type = property.PropertyType.FullName, Setter = property.SetMethod?.Name }),
        Methods = type.Methods.Where(method => !method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal)).Select(method => method.FullName),
        Initializers = type.Methods.Where(method => selector.Length > 1 ? method.Name == selector[1] : method.IsConstructor).Select(method => new { method.Name, IL = method.HasBody ? method.Body.Instructions.Select(instruction => instruction.ToString()).ToArray() : [] })
    }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
if (args[0] == "audit")
{
    using var framework = AssemblyDefinition.ReadAssembly(target);
    var types = AllTypes(framework.MainModule.Types).ToDictionary(type => type.FullName);
    var missing = new HashSet<string>();
    var checkedCount = 0;
    foreach (var reference in module.GetMemberReferences().Where(reference => reference.DeclaringType?.GetElementType().Scope?.Name == framework.Name.Name))
    {
        checkedCount++;
        var name = reference.DeclaringType.GetElementType().FullName;
        var found = false;
        while (types.TryGetValue(name, out var type))
        {
            found = reference switch
            {
                MethodReference method => type.Methods.Any(candidate => candidate.Name == method.Name && candidate.Parameters.Count == method.Parameters.Count
                    && candidate.Parameters.Select(parameter => Signature(parameter.ParameterType)).SequenceEqual(method.Parameters.Select(parameter => Signature(parameter.ParameterType)))),
                FieldReference field => type.Fields.Any(candidate => candidate.Name == field.Name),
                _ => false
            };
            if (found) break;
            name = type.BaseType?.GetElementType().FullName ?? "";
        }
        if (!found) missing.Add(reference.FullName);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { Game = assembly.Name.FullName, Framework = framework.Name.FullName, Checked = checkedCount,
        Missing = missing.OrderBy(value => value).ToArray() }, new JsonSerializerOptions { WriteIndented = true }));
    return missing.Count == 0 ? 0 : 2;
}
if ((module.Attributes & ModuleAttributes.ILOnly) == 0)
    throw new NotSupportedException("Only fully managed IL assemblies may be prepared.");
var prepared = 0;
var skipped = new List<string>();
if (args[0] is "instrument" or "data-hooks" or "render-hooks" or "xml-hooks" or "smapi-hooks")
{
    // Prepare only the specific entry points that mods need in platform
    // assemblies. Require all of them when the input framework changes.
    HashSet<string>? selectedHooks = args[0] == "instrument" ? null : (args[0], assembly.Name.Name) switch
    {
        ("data-hooks", "StardewValley.GameData") => [
            "System.Boolean StardewValley.GameData.PlantableRule::ShouldApplyWhen(System.Boolean)"
        ],
        ("render-hooks", "MonoGame.Framework") => [
            "System.Void Microsoft.Xna.Framework.Audio.Cue::Play()",
            "System.Void Microsoft.Xna.Framework.Graphics.GraphicsDevice::PlatformClear(Microsoft.Xna.Framework.Graphics.ClearOptions,Microsoft.Xna.Framework.Vector4,System.Single,System.Int32)",
            "System.Void Microsoft.Xna.Framework.Graphics.GraphicsDevice::ApplyRenderTargets(Microsoft.Xna.Framework.Graphics.RenderTargetBinding[])",
            "System.Void Microsoft.Xna.Framework.Graphics.GraphicsDevice::Present()",
            "System.Void Microsoft.Xna.Framework.Graphics.Texture2D::CopyFromTexture(Microsoft.Xna.Framework.Graphics.Texture2D)",
            "System.Void Microsoft.Xna.Framework.Graphics.TextureCollection::SetTextures(Microsoft.Xna.Framework.Graphics.GraphicsDevice)",
            "System.Void Microsoft.Xna.Framework.Graphics.SpriteBatcher::DrawBatch(Microsoft.Xna.Framework.Graphics.SpriteSortMode,Microsoft.Xna.Framework.Graphics.Effect)",
            "System.Void Microsoft.Xna.Framework.Graphics.SpriteBatcher::FlushVertexArray(System.Int32,System.Int32,Microsoft.Xna.Framework.Graphics.Effect,Microsoft.Xna.Framework.Graphics.Texture)"
        ],
        ("render-hooks", "xTile") => [
            "System.Void xTile.Display.XnaDisplayDevice::DrawTile(xTile.Tiles.Tile,xTile.Dimensions.Location,System.Single)",
            "System.Void xTile.Map::Update(System.Int64)",
            "System.Void xTile.Layers.Layer::Draw(xTile.Display.IDisplayDevice,xTile.Dimensions.Rectangle,xTile.Dimensions.Location,System.Boolean,System.Int32,System.Single)",
            "System.Void xTile.Layers.Layer::MarkRowDirty(System.Int32)",
            "System.Void xTile.Tiles.StaticTile::set_TileIndex(System.Int32)"
        ],
        ("xml-hooks", "System.Private.Xml") => [
            "System.Reflection.MemberInfo[] System.Xml.Serialization.StructModel::GetMemberInfos()",
            "System.Xml.Serialization.FieldModel System.Xml.Serialization.StructModel::GetPropertyModel(System.Reflection.PropertyInfo)"
        ],
        ("smapi-hooks", "StardewModdingAPI") => [
            "System.Object StardewModdingAPI.Framework.ContentManagers.ModContentManager::HandleUnknownFileType(StardewModdingAPI.IAssetName,System.IO.FileInfo,System.Type)",
            "StardewModdingAPI.IRawTextureData StardewModdingAPI.Framework.ContentManagers.ModContentManager::LoadRawImageData(System.IO.FileInfo,System.Boolean)",
            "StardewModdingAPI.Framework.Content.AssetName StardewModdingAPI.Framework.ContentCoordinator::ParseAssetName(System.String,System.Boolean)",
            "Microsoft.Xna.Framework.Graphics.Texture2D StardewModdingAPI.Framework.InternalExtensions::SetName(Microsoft.Xna.Framework.Graphics.Texture2D,StardewModdingAPI.IAssetName)"
        ],
        _ => throw new NotSupportedException($"Cannot prepare {args[0]} in {assembly.Name.Name}.")
    };
    if (selectedHooks is not null && assembly.Name.Name == "MonoGame.Framework")
    {
        // PC visual and HUD mods can patch any public overload of these APIs.
        // Do not include internal unsafe helpers or methods of unrelated types.
        var drawingApi = new Dictionary<string, string[]>
        {
            ["SpriteBatch"] = ["Begin", "End", "Draw", "DrawString"],
            ["SpriteFont"] = ["MeasureString"],
            ["GraphicsDevice"] = ["Clear", "SetRenderTarget", "SetRenderTargets"]
        };
        foreach (var (name, methods) in drawingApi)
        {
            var type = module.GetType("Microsoft.Xna.Framework.Graphics." + name)
                ?? throw new TypeLoadException(name);
            foreach (string family in methods)
            {
                var overloads = type.Methods.Where(m => m.Name == family && m.IsPublic && m.HasBody && !m.HasGenericParameters).ToArray();
                if (overloads.Length == 0) throw new MissingMethodException(type.FullName, family);
                foreach (var overload in overloads) selectedHooks.Add(overload.FullName);
            }
        }
    }
    if(module.GetType("StardewValley.Menus.DialogueBox") is {} dialogue)
        PrepareDialogueText(module,dialogue);
    if (selectedHooks is null && module.GetType("StardewValley.Options") is { } options)
        PrepareTabletUiScale(module, options);
    if (selectedHooks is null && module.GetType("StardewValley.Game1") is { } game)
    {
        PrepareFarmSignals(module, game);
        // Route the stock preferences through the same validation profile as
        // the saves. Keep the game's subdirectory and create-if-needed logic.
        var getData = module.GetType("StardewValley.Program").Methods
            .Single(m => m.Name == "GetAppDataFolder" && m.Parameters.Count == 2);
        var folderCall = getData.Body.Instructions.Single(i => i.OpCode == OpCodes.Call
            && i.Operand is MethodReference { FullName: "System.String System.Environment::GetFolderPath(System.Environment/SpecialFolder)" });
        folderCall.Operand = module.ImportReference(typeof(ProfilePaths).GetMethod(nameof(ProfilePaths.GetFolderPath))!);
        // The title reads preferences again when additional languages are ready.
        // Keep all non-language settings and the existing in-game language menu.
        var titleUpdate = module.GetType("StardewValley.Menus.TitleMenu")?.Methods
            .SingleOrDefault(m => m.Name == "update" && m.Parameters.Count == 1 && m.HasBody);
        var applyLanguage = titleUpdate?.Body.Instructions.FirstOrDefault(i =>
            i.OpCode == OpCodes.Ldc_I4_1 && i.Previous?.OpCode == OpCodes.Ldc_I4_0 &&
            i.Next?.Operand is MethodReference { FullName: "System.Void StardewValley.StartupPreferences::loadPreferences(System.Boolean,System.Boolean)" });
        if (applyLanguage != null)
        {
            titleUpdate!.Body.SimplifyMacros();
            applyLanguage.OpCode = OpCodes.Call;
            applyLanguage.Operand = module.ImportReference(typeof(ProfilePaths).GetMethod(nameof(ProfilePaths.ApplySavedLanguage))!);
            titleUpdate.Body.OptimizeMacros();
        }
        ToolbarHoverPreparation.Prepare(game);
        ConstructorSites.Prepare(module);
        MenuTextPreparation.Prepare(game);
        CollectionIconPreparation.Prepare(module);
    }
    if (selectedHooks is null && module.GetType("StardewValley.SaveGame") is { } saveGame)
        PrepareCheckpointSpawn(module, saveGame);
    if (selectedHooks is null && module.GetType("StardewValley.GameLocation") is { } location)
        OptimizeEmptyLocationQueries(module, location);
    if (selectedHooks is null && module.GetType("StardewValley.Farmer") is { } farmer)
        PrepareDebrisCapacity(module, farmer);
    if (selectedHooks is null && module.GetType("StardewValley.Debris") is { } debris)
        PrepareDebrisTargets(module, debris);
    if (selectedHooks is null) GeodePreviewPreparation.Prepare(module);
    if (selectedHooks is null && module.GetType("Netcode.AbstractNetEvent1`1") is { } netEvent)
        PrepareEmptyEventPoll(netEvent);
    if (selectedHooks is null && module.GetType("StardewValley.NPC") is { } npc)
        PrepareMovieInvitation(module, npc);
    if (assembly.Name.Name == "xTile" && module.GetType("xTile.Format.TbinFormat") is { } binaryMap)
    {
        if (args[0] == "render-hooks") MapTileDrawing.Prepare(module);
        if (compactTile) TmxIdentity.Prepare(module, source);
        // These calls only use the encoder for one complete string at a time.
        var utf8 = module.ImportReference(typeof(Encoding).GetProperty(nameof(Encoding.UTF8))!.GetMethod!);
        foreach (var method in binaryMap.Methods.Where(method => method.Name is "LoadString" or "StoreString"))
            foreach (var instruction in method.Body.Instructions)
                if (instruction.OpCode == OpCodes.Newobj && instruction.Operand is MethodReference constructor
                    && constructor.DeclaringType.FullName == typeof(UTF8Encoding).FullName && constructor.Parameters.Count == 0)
                {
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = utf8;
                }
    }
    var attributeConstructor = module.ImportReference(typeof(OriginalBodyAttribute).GetConstructor([typeof(string), typeof(string)]));
    var compilerGeneratedConstructor = module.ImportReference(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute).GetConstructor(Type.EmptyTypes));
    HashSet<string> constructorHooks = selectedHooks is null && assembly.Name.Name == "Stardew Valley"
        ? [
            "System.Void StardewValley.Menus.PondQueryMenu::.ctor(StardewValley.Buildings.FishPond)",
            "System.Void StardewValley.Menus.AnimalQueryMenu::.ctor(StardewValley.FarmAnimal)",
            "System.Void StardewValley.Menus.CollectionsPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32)",
            "System.Void StardewValley.Menus.BobberBar::.ctor(System.String,System.Single,System.Boolean,System.Collections.Generic.List`1<System.String>,System.String,System.Boolean,System.String,System.Boolean)",
            // Item Extensions' big-craftable postfix and Bigger Backpack's
            // two extra inventory layouts. No other overloads are admitted.
            "System.Void StardewValley.Object::.ctor(Microsoft.Xna.Framework.Vector2,System.String,System.Boolean)",
            // Custom Backpack Framework inspects the finished slots only.
            "System.Void StardewValley.Menus.InventoryMenu::.ctor(System.Int32,System.Int32,System.Boolean,System.Collections.Generic.IList`1<StardewValley.Item>,StardewValley.Menus.InventoryMenu/highlightThisItem,System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean)",
            PreparedEntry.CraftingConstructor,
            PreparedEntry.BagConstructor,
            "System.Void StardewValley.Menus.InventoryPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32)",
            "System.Void StardewValley.Menus.LetterViewerMenu::.ctor(System.String,System.String,System.Boolean)",
            "System.Void StardewValley.Menus.LoadGameMenu/SaveFileSlot::.ctor(StardewValley.Menus.LoadGameMenu,StardewValley.Farmer,System.Nullable`1<System.Int32>)",
            "System.Void StardewValley.Friendship::.ctor()",
            "System.Void StardewValley.FarmerTeam::.ctor()",
            "System.Void StardewValley.Locations.Mountain::.ctor(System.String,System.String)",
            // Custom Farm Loader, Easy Farm Switcher and World Atlas.
            // Only these constructors' final, initialized instances can be patched.
            "System.Void StardewValley.Locations.FarmHouse::.ctor(System.String,System.String)",
            "System.Void StardewValley.Menus.OptionsPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32)",
            "System.Void StardewValley.Menus.MapPage::.ctor(System.Int32,System.Int32,System.Int32,System.Int32)",
            "System.Void StardewValley.Menus.LoadGameMenu::.ctor(System.String)",
            // Convenient Inventory registers postfixes on both of these. Keep
            // the separate storage layout hook for the capacity prefix.
            "System.Void StardewValley.Menus.ItemGrabMenu::.ctor(System.Collections.Generic.IList`1<StardewValley.Item>,System.Object)",
            "System.Void StardewValley.Menus.ItemGrabMenu::.ctor(System.Collections.Generic.IList`1<StardewValley.Item>,System.Boolean,System.Boolean,StardewValley.Menus.InventoryMenu/highlightThisItem,StardewValley.Menus.ItemGrabMenu/behaviorOnItemSelect,System.String,StardewValley.Menus.ItemGrabMenu/behaviorOnItemSelect,System.Boolean,System.Boolean,System.Boolean,System.Boolean,System.Boolean,System.Int32,StardewValley.Item,System.Int32,System.Object,StardewValley.Menus.ItemExitBehavior,System.Boolean)",
            ConstructorSites.JunimoConstructor,
            .. ConstructorSites.ShopPostfixes,
            .. ConstructorSites.TexturePostfixes,
        ]
        : [];
    var nonInstanced = module.GetType("StardewValley.NonInstancedStatic");
    if (selectedHooks is null && nonInstanced is null && module.AssemblyReferences.FirstOrDefault(reference => reference.Name == "Stardew Valley") is { } gameReference)
        nonInstanced = resolver.Resolve(gameReference).MainModule.GetType("StardewValley.NonInstancedStatic");
    var nonInstancedConstructor = nonInstanced is null ? null : module.ImportReference(nonInstanced.Methods.Single(method => method.IsConstructor && method.Parameters.Count == 0));
    foreach (var type in AllTypes(module.Types).ToArray())
    {
        if (type.HasGenericParameters || HasGenericParent(type))
        {
            skipped.Add(type.FullName + ": generic declaring type");
            continue;
        }
        foreach (var method in type.Methods.ToArray())
        {
            bool constructorPostfix = method.IsConstructor && constructorHooks.Remove(method.FullName);
            if (!method.HasBody || (method.IsConstructor && !constructorPostfix) || method.HasGenericParameters || method.Name.StartsWith("__StarDuo_", StringComparison.Ordinal))
                continue;
            if (selectedHooks is not null && !selectedHooks.Remove(method.FullName))
                continue;
            if (method.CustomAttributes.Any(attribute => attribute.AttributeType.FullName == typeof(OriginalBodyAttribute).FullName))
                throw new InvalidOperationException("Assembly is already instrumented.");
            PreparedEntry.Add(method, attributeConstructor, compilerGeneratedConstructor, nonInstancedConstructor, constructorPostfix);
            prepared++;
        }
    }
    if (selectedHooks is null && assembly.Name.Name == "Stardew Valley")
    {
        MonsterScanPreparation.Prepare(module);
        ScheduleQueuePreparation.Prepare(module);
    }
    if (selectedHooks is { Count: > 0 })
        throw new MissingMethodException("Missing managed detour entry points: " + string.Join(", ", selectedHooks));
    if (constructorHooks.Count > 0)
        throw new MissingMethodException("Missing constructor hooks: " + string.Join(", ", constructorHooks));
}
else
{
    if (assembly.Name.Name != "0Harmony" || assembly.Name.Version != new Version(2, 4, 3, 0))
        throw new NotSupportedException("The platform backend currently targets the verified Harmony 2.4.3 binary only.");
    var install = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.Install)));
    var originalSource = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.OriginalSource)));
    var detour = module.GetType("HarmonyLib.PatchTools").Methods.Single(method => method.Name == "DetourMethod");
    detour.Body = new MethodBody(detour);
    var il = detour.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Call, install);
    il.Emit(OpCodes.Ret);

    var update = module.GetType("HarmonyLib.PatchFunctions").Methods.Single(method => method.Name == "UpdateWrapper");
    var instructions = update.Body.Instructions;
    var installPatch = instructions.Single(i => i.Operand is MethodReference call && call.FullName == detour.FullName);
    update.Body.GetILProcessor().InsertBefore(installPatch, Instruction.Create(OpCodes.Ldarg_1));
    installPatch.Operand = module.ImportReference(typeof(ManagedDetours).GetMethod(nameof(ManagedDetours.InstallPatched))!);
    var creator = instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj && instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "HarmonyLib.MethodCreatorConfig");
    var cursor = creator.Previous;
    while (cursor is not null && cursor.OpCode != OpCodes.Ldnull) cursor = cursor.Previous;
    if (cursor?.Previous?.OpCode != OpCodes.Ldarg_0)
        throw new InvalidOperationException("Unexpected Harmony replacement-source IL; refusing to alter it.");
    cursor.OpCode = OpCodes.Ldarg_0;
    update.Body.GetILProcessor().InsertAfter(cursor, Instruction.Create(OpCodes.Call, originalSource));
    HarmonyOriginalBodies.ForwardUnmodifiedBodies(module, creator);
    HarmonyOriginalBodies.PrepareTranspiledLoops(module);
    HarmonyOriginalBodies.ExposeOriginalInstructions(module);
    HarmonyOriginalBodies.UseOriginalReversePatchSource(module);
    HarmonyOriginalBodies.GuardConstructorPatches(module, update);
    // Harmony copies HasDefault to its dynamic replacement without copying
    // the constant. Mono then aborts while reflecting that malformed parameter
    // (e.g. GetToolLocation(bool = false)). Replacement delegates always receive
    // explicit arguments; retain defaults only on the real public game method.
    var create = module.GetType("HarmonyLib.MethodPatcherTools").Methods.Single(method => method.Name == "CreateDynamicMethod");
    var setAttributes = create.Body.Instructions.Single(instruction => instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "Mono.Cecil.ParameterDefinition" && reference.Name == "set_Attributes");
    var createIl = create.Body.GetILProcessor();
    createIl.InsertBefore(setAttributes, Instruction.Create(OpCodes.Ldc_I4, ~(int)ParameterAttributes.HasDefault));
    createIl.InsertBefore(setAttributes, Instruction.Create(OpCodes.And));
    // Managed dispatch uses MethodInfo identity, not a native entry address.
    // The normal Mono detour backend asks DynamicMethod for MethodHandle,
    // which is unavailable on .NET iOS's interpreter.
    var identifiable = module.GetType("HarmonyLib.AccessTools").Methods.Single(method => method.Name == "Identifiable");
    identifiable.Body = new MethodBody(identifiable);
    var identityIl = identifiable.Body.GetILProcessor();
    identityIl.Emit(OpCodes.Ldarg_0);identityIl.Emit(OpCodes.Ret);
    prepared = 8;
}
Directory.CreateDirectory(Path.GetDirectoryName(target)!);
var temporary = target + ".preparing";
bool foldedTiles = portableTiles && PortableTileDispatch.TryFold(module);
if (args[0] == "render-hooks")
    assembly.Write(temporary, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
else
    assembly.Write(temporary);
// Validate the serialized metadata before publishing the prepared game. A
// malformed optional parameter can abort iOS before a managed catch can run.
if (args[0] == "instrument" && assembly.Name.Name == "Stardew Valley")
{
    using var saved = ModuleDefinition.ReadModule(temporary);
    var roll = saved.GetType("StardewValley.Utility")?.Methods.SingleOrDefault(m => m.Name == "__StarDuo_RollPreview");
    var icon = saved.GetType("StardewValley.Object")?.Methods.SingleOrDefault(m => m.Name == "__StarDuo_RefreshPreview");
    if ((roll != null || icon != null) && (roll is not { IsPrivate: true, IsStatic: true, Parameters.Count: 1 } ||
        icon is not { IsPrivate: true, IsStatic: false, Parameters.Count: 5 } ||
        roll.Parameters.Concat(icon.Parameters).Any(p => p.IsOptional || p.HasDefault || p.HasConstant)))
        throw new InvalidDataException("Invalid preview delegate signature or parameter defaults.");
}
File.Move(temporary, target, overwrite: true);
// Check the rewritten call sites themselves, including wrapped original bodies.
object? debrisSites = null;
if (args[0] == "instrument" && assembly.Name.Name == "Stardew Valley")
{
    int Sites(string type, Type owner, string name) => module.GetType(type)?.Methods.Where(m => m.HasBody)
        .Sum(m => m.Body.Instructions.Count(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference call
            && call.DeclaringType.FullName == owner.FullName && call.Name == name)) ?? 0;
    debrisSites = new {
        verifiedCore = PreparedEntry.SupportsOptimizedCore(module),
        capacity = Sites("StardewValley.Farmer",typeof(DebrisCapacity),nameof(DebrisCapacity.KnownFullFrom)),
        collector = Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.GetSingleFarmer))
            + Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.GetSingleFarmerAt)),
        centre = Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.TryCentre)),
        bounds = Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.CheckChunkBounds)),
        bounce = Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.PlayBounce)),
        resting = Sites("StardewValley.Debris",typeof(DebrisCapacity),nameof(DebrisCapacity.TryGetRestingTile)),
        position = Sites("StardewValley.Network.NetPosition",typeof(ManagedDetours),"get_PositionReadUnmodified")
    };
}
// Some upstream targets ship both OAL and OpenAL sources, but compile just one.
// Count the calls in the framework we actually package, never in a source list.
object? audioSites = null;
if (args[0] == "render-hooks" && assembly.Name.Name == "MonoGame.Framework")
{
    const string audio = "Microsoft.Xna.Framework.Audio.";
    int Calls(string type, string method, string owner, string callee) =>
        module.GetType(audio + type)?.Methods.Where(m => m.HasBody && m.Name == method)
            .Sum(m => m.Body.Instructions.Count(i => i.Operand is MethodReference t &&
                t.Name == callee && t.DeclaringType.FullName == owner)) ?? 0;
    int Timings(string method, string type = "SoundEffectInstance") =>
        Calls(type, method, "Microsoft.Xna.Framework.HostedTimeline", "EndSourceStage");
    audioSites = new {
        effectSlot = Calls("SoundEffectInstancePool", "GetInstance", audio + "HostedVoicePool", "EffectSlot"),
        effectBuffer = Calls("SoundEffectInstance", "PlatformPlay", "Microsoft.Xna.Framework.HostedTimeline", "RecordEffectBuffer"),
        reserve = Calls("OpenALSoundController", "ReserveSource", audio + "HostedVoicePool", "Take"),
        recycle = Calls("OpenALSoundController", "RecycleSource", audio + "HostedVoicePool", "Return"),
        play = Timings("PlatformPlay"), free = Timings("FreeSource"),
        queue = Timings("QueueBuffer"), unqueue = Timings("UnqueueProcessedBuffers"),
        update = Timings("PlatformUpdateQueue"), release = Timings("RecycleSource", "OpenALSoundController")
    };
}
Console.WriteLine(JsonSerializer.Serialize(new { Source = source, Target = target, Prepared = prepared, Skipped = skipped, foldedTiles, debrisSites, audioSites }, new JsonSerializerOptions { WriteIndented = true }));
return 0;

static void PrepareMovieInvitation(ModuleDefinition module, TypeDefinition npc)
{
    var receive = npc.Methods.Single(method => method.Name == "tryToReceiveActiveObject" && method.Parameters.Count == 2);
    var instructions = receive.Body.Instructions;
    var checkTheater = instructions.Single(instruction => instruction.OpCode == OpCodes.Ldstr
        && (string)instruction.Operand == "ccMovieTheater"
        && instruction.Next.Operand is MethodReference called
        && called.Name == "doesMasterPlayerHaveMailReceivedButNotMailForTomorrow");
    var hook = new MethodDefinition("StarDuo_HandleMovieInvitation", Attr.Private | Attr.HideBySig, module.TypeSystem.Boolean);
    hook.Parameters.Add(new ParameterDefinition("probe", ParameterAttributes.None, module.TypeSystem.Boolean));
    hook.Body.GetILProcessor().Emit(OpCodes.Ldc_I4_0);
    hook.Body.GetILProcessor().Emit(OpCodes.Ret);
    npc.Methods.Add(hook);

    // This is the entry of the movie ticket branch, with an empty stack.
    // Keep the incoming branches pointing at the check after inserting the hook.
    receive.Body.SimplifyMacros();
    var original = Instruction.Create(OpCodes.Ldstr, (string)checkTheater.Operand);
    checkTheater.OpCode = OpCodes.Ldarg_0;
    checkTheater.Operand = null;
    var il = receive.Body.GetILProcessor();
    var next = checkTheater.Next;
    il.InsertBefore(next, Instruction.Create(OpCodes.Ldarg, receive.Parameters[1]));
    il.InsertBefore(next, Instruction.Create(OpCodes.Call, hook));
    il.InsertBefore(next, Instruction.Create(OpCodes.Brfalse, original));
    il.InsertBefore(next, Instruction.Create(OpCodes.Ldc_I4_1));
    il.InsertBefore(next, Instruction.Create(OpCodes.Ret));
    il.InsertBefore(next, original);
    receive.Body.OptimizeMacros();
}

static void PrepareEmptyEventPoll(TypeDefinition netEvent)
{
    var poll = netEvent.Methods.SingleOrDefault(m => m.Name == "Poll" && !m.HasParameters && m.HasBody);
    if (poll == null) return;
    var code = poll.Body.Instructions;
    // NetPosition reads poll their pause event on every X/Y access. On the pinned
    // game an empty incoming list traverses a List<T> enumerator, then returns
    // without consulting the clock, removing events, or invoking a subscriber.
    if (code.Count < 8 || code[0].OpCode != OpCodes.Ldnull || code[1].OpCode != OpCodes.Stloc_0
        || code[2].OpCode != OpCodes.Ldarg_0 || code[3].OpCode != OpCodes.Ldfld
        || code[3].Operand is not FieldReference { Name: "incomingEvents", FieldType: GenericInstanceType list } incoming
        || list.ElementType.FullName != "System.Collections.Generic.List`1"
        || code[4].Operand is not MethodReference { Name: "GetEnumerator" } enumerate
        || enumerate.DeclaringType.FullName != list.FullName || code[^1].OpCode != OpCodes.Ret
        || code[6].Operand is not Instruction next || next.Next?.Operand is not MethodReference { Name: "MoveNext" }
        || next.Next.Next?.OpCode.FlowControl != FlowControl.Cond_Branch
        || next.Next.Next.Next?.Operand is not Instruction dispatched || dispatched.OpCode != OpCodes.Ldloc_0
        || dispatched.Next?.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) || dispatched.Next.Operand != code[^1])
        return;
    if (!code.Any(i => i.Operand is MethodReference { Name: "get_Count", HasParameters: false } m &&
        m.DeclaringType.FullName == list.FullName)) return;
    // On arm64 the shared generic Poll<T> pays a runtime lookup on every
    // List<EventRecording<T>>.Count, even for an empty queue. Call through
    // the non-generic collection slot on the stock List only. A replacement
    // list may reimplement ICollection.Count, so use the original loop for
    // any subclass. Never cache a count across two polls (including reentry).
    var module = poll.Module;
    var count = module.ImportReference(typeof(System.Collections.ICollection).GetProperty("Count")!.GetMethod!);
    var il = poll.Body.GetILProcessor();
    var original = code[0];
    var queue = new VariableDefinition(list);
    poll.Body.Variables.Add(queue);
    il.InsertBefore(original, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(original, il.Create(OpCodes.Ldfld, incoming));
    il.InsertBefore(original, il.Create(OpCodes.Stloc, queue));
    il.InsertBefore(original, il.Create(OpCodes.Ldloc, queue));
    il.InsertBefore(original, il.Create(OpCodes.Callvirt, module.ImportReference(typeof(object).GetMethod("GetType")!)));
    il.InsertBefore(original, il.Create(OpCodes.Ldtoken, list));
    il.InsertBefore(original, il.Create(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle")!)));
    il.InsertBefore(original, il.Create(OpCodes.Bne_Un_S, original));
    il.InsertBefore(original, il.Create(OpCodes.Ldloc, queue));
    il.InsertBefore(original, il.Create(OpCodes.Callvirt, count));
    il.InsertBefore(original, il.Create(OpCodes.Brtrue_S, original));
    il.InsertBefore(original, il.Create(OpCodes.Ret));
    DebrisBoundsPreparation.Prepare(netEvent, incoming, count);
}

static void PrepareDebrisCapacity(ModuleDefinition module, TypeDefinition farmer)
{
    var reject = module.ImportReference(typeof(DebrisCapacity).GetMethod(nameof(DebrisCapacity.KnownFullFrom))!);
    foreach (var method in farmer.Methods.Where(m => m.Name == "couldInventoryAcceptThisItem" && m.HasBody))
    {
        bool byItem = method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "StardewValley.Item";
        bool byId = method.Parameters.Count == 3 && method.Parameters[0].ParameterType.FullName == "System.String";
        if (!byItem && !byId) continue;
        method.Body.SimplifyMacros();
        var body = method.Body.Instructions;
        var gold = body.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr && Equals(i.Operand, "(O)GoldCoin"));
        var gate = gold?.Next?.Next;
        var loop = gate?.Operand as Instruction;
        // Only instrument the verified loop after the game's special item/recipe returns.
        if (gold?.Previous?.Operand is not VariableDefinition id || id.VariableType.FullName != "System.String"
            || gate?.OpCode != OpCodes.Brfalse || gate.Next?.OpCode != OpCodes.Ldc_I4
            || !Equals(gate.Next.Operand, 1) || gate.Next.Next?.OpCode != OpCodes.Ret
            || loop == null || loop != gate.Next.Next.Next || loop.OpCode != OpCodes.Ldc_I4 || !Equals(loop.Operand, 0)
            || loop.Next?.OpCode != OpCodes.Stloc || loop.Next.Operand is not VariableDefinition cursor
            || cursor.VariableType.MetadataType != MetadataType.Int32 || loop.Next.Next?.OpCode != OpCodes.Br
            || loop.Next.Next.Operand is not Instruction condition || condition.OpCode != OpCodes.Ldloc
            || condition.Operand != cursor || body.Count(op => op.Operand == loop) != 1
            || body[^2].OpCode != OpCodes.Ldc_I4 || !Equals(body[^2].Operand, 0) || body[^1].OpCode != OpCodes.Ret)
        {
            method.Body.OptimizeMacros();
            continue;
        }
        var il = method.Body.GetILProcessor();
        var check = il.Create(OpCodes.Ldarg_0);
        gate.Operand = check;
        il.InsertBefore(loop, check);
        il.InsertBefore(loop, il.Create(OpCodes.Ldloc, id));
        il.InsertBefore(loop, il.Create(byItem ? OpCodes.Ldarg_1 : OpCodes.Ldnull));
        il.InsertBefore(loop, il.Create(byItem ? OpCodes.Ldc_I4_0 : OpCodes.Ldarg_2));
        // Preserve both stock predicates. Only the initial index changes;
        // uncertain inputs still begin at zero, and the original loop checks
        // its upper bound before accessing any slot.
        var firstSlot = new VariableDefinition(module.TypeSystem.Int32);
        method.Body.Variables.Add(firstSlot);
        il.InsertBefore(loop, il.Create(OpCodes.Ldloca, firstSlot));
        il.InsertBefore(loop, il.Create(OpCodes.Call, reject));
        il.InsertBefore(loop, il.Create(OpCodes.Brtrue, body[^2]));
        loop.OpCode = OpCodes.Ldloc;
        loop.Operand = firstSlot;
        method.Body.OptimizeMacros();
    }
}

static void PrepareDebrisTargets(ModuleDefinition module, TypeDefinition debris)
{
    var update = debris.Methods.SingleOrDefault(m => m.Name == "updateChunks" && m.Parameters.Count == 2 && m.HasBody);
    var position = debris.Methods.SingleOrDefault(m => m.Name == "approximatePosition" && m.Parameters.Count == 0 && m.HasBody);
    if (update == null || position == null) return;
    var center = update.Body.Instructions.SingleOrDefault(i => i.Operand is MethodReference m && m.FullName == position.FullName);
    if (center == null) return;
    DebrisPresencePreparation.Insert(update);
    PrepareSingleCollector(module, debris, update, center);

    // The shrink list enumerator skips null slots. Count exactly those elements
    // during the original traversal, in the same order; Count itself otherwise
    // walks the entire backing NetArray a second time, including for single drops.
    var instructions = position.Body.Instructions;
    var addition = instructions.SingleOrDefault(i => i.Operand is MethodReference { Name: "op_Addition" });
    var count = instructions.SingleOrDefault(i => i.Operand is MethodReference { Name: "get_Count", DeclaringType.Name: "NetObjectShrinkList`1" });
    if (!position.Body.InitLocals || addition == null || count?.Previous?.Operand is not MethodReference { Name: "get_Chunks" }
        || count.Previous.Previous.OpCode != OpCodes.Ldarg_0 || count.Next?.OpCode != OpCodes.Conv_R4
        || count.Next.Next?.Operand is not MethodReference { Name: "op_Division" }) return;
    var size = new VariableDefinition(module.TypeSystem.Int32);
    position.Body.Variables.Add(size);
    var pil = position.Body.GetILProcessor();
    var afterSum = addition.Next.Next;
    pil.InsertBefore(afterSum, pil.Create(OpCodes.Ldloc, size));
    pil.InsertBefore(afterSum, pil.Create(OpCodes.Ldc_I4_1));
    pil.InsertBefore(afterSum, pil.Create(OpCodes.Add));
    pil.InsertBefore(afterSum, pil.Create(OpCodes.Stloc, size));
    count.Previous.Previous.OpCode = OpCodes.Nop;
    count.Previous.OpCode = OpCodes.Nop; count.Previous.Operand = null;
    count.OpCode = OpCodes.Ldloc; count.Operand = size;
    RemoveEmptyChunkFinally(position);
    SingleChunkPreparation.Insert(position);
    position.Body.OptimizeMacros();
}

// The concrete NetObjectShrinkList<Chunk> enumerator only clears locals on
// MoveNext. Its Dispose is a bare ret, but the constrained interface call and
// EH region run on every centre calculation (often twice for a single drop).
// Keep the original traversal and every live position read, including pauses.
static void RemoveEmptyChunkFinally(MethodDefinition position)
{
    var body = position.Body;
    if (body.ExceptionHandlers.Count != 1) return;
    var handler = body.ExceptionHandlers[0];
    var start = handler.HandlerStart;
    var exit = start?.Previous;
    if (handler.HandlerType != ExceptionHandlerType.Finally || handler.TryEnd != start ||
        start?.OpCode != OpCodes.Ldloca_S || start.Operand is not VariableDefinition local ||
        exit?.OpCode.Code is not (Code.Leave or Code.Leave_S) || exit.Operand != handler.HandlerEnd ||
        start.Next?.OpCode != OpCodes.Constrained || start.Next.Operand is not GenericInstanceType iterator ||
        iterator.FullName != local.VariableType.FullName ||
        iterator.FullName != "Netcode.NetObjectShrinkList`1/Enumerator<StardewValley.Chunk>" ||
        start.Next.Next?.OpCode != OpCodes.Callvirt || start.Next.Next.Operand is not MethodReference
            { FullName: "System.Void System.IDisposable::Dispose()" } ||
        start.Next.Next.Next?.OpCode != OpCodes.Endfinally || start.Next.Next.Next.Next != handler.HandlerEnd)
        return;
    var type = iterator.Resolve();
    if (type == null || type.Module != position.Module || !type.IsValueType) return;
    var methods = type.Methods.Where(m => m.Name == "Dispose" ||
        m.Overrides.Any(o => o.FullName == "System.Void System.IDisposable::Dispose()")).ToArray();
    if (methods.Length != 1 || methods[0] is not { IsPublic: true, IsStatic: false,
        IsFinal: true, IsVirtual: true, HasParameters: false, HasBody: true } dispose ||
        dispose.Body.Instructions.Count != 1 || dispose.Body.Instructions[0].OpCode != OpCodes.Ret) return;

    body.ExceptionHandlers.Clear();
    exit.OpCode = OpCodes.Br;
    var il = body.GetILProcessor();
    while (exit.Next != handler.HandlerEnd) il.Remove(exit.Next);
}

// Only the ordinary, unowned search reads this centre a second time. Keep
// the original essential-item branch, grace timer and native per-chunk predicate.
static void PrepareSingleCollector(ModuleDefinition module, TypeDefinition debris, MethodDefinition update, Instruction center)
{
    var finder = debris.Methods.SingleOrDefault(m => m.Name == "findBestPlayer" && m.Parameters.Count == 1);
    var range = debris.Methods.SingleOrDefault(m => m.Name == "playerInRange" && m.Parameters.Count == 2);
    if (finder == null || !finder.HasBody || range == null || finder.ReturnType.FullName != "StardewValley.Farmer") return;
    // Mirror the native nearest-distance test even for non-finite coordinates.
    var read = finder.Body.Instructions.FirstOrDefault(i => i.Operand is MethodReference { Name: "get_Position", DeclaringType.FullName: "StardewValley.Character" });
    if (read?.Operand is not MethodReference playerPosition ||
        read.Next?.Next?.Operand is not MethodReference { Name:"op_Subtraction", DeclaringType.FullName:"Microsoft.Xna.Framework.Vector2" } subtract ||
        read.Next.Next.Next?.Next?.Next?.Operand is not MethodReference { Name:"LengthSquared", ReturnType.MetadataType:MetadataType.Single } squared ||
        !finder.Body.Instructions.Any(i => i.OpCode==OpCodes.Ldc_R4 && Equals(i.Operand,float.MaxValue))) return;
    var body = update.Body;
    body.SimplifyMacros();
    try
    {
        var calls = body.Instructions.Where(i => i.Operand is MethodReference m && m.FullName == finder.FullName).ToArray();
        if (calls.Length != 2 || center.Next?.Operand is not VariableDefinition position ||
            position.VariableType.FullName != range.Parameters[0].ParameterType.FullName) return;
        var call = calls[1];
        var entry = call.Previous?.Previous;
        var store = call.Next;
        if (entry?.OpCode != OpCodes.Ldarg || entry.Operand != body.ThisParameter ||
            call.Previous.OpCode != OpCodes.Ldarg || call.Previous.Operand != update.Parameters[1] ||
            store.OpCode != OpCodes.Stloc || store.Operand is not VariableDefinition farmer ||
            farmer.VariableType.FullName != finder.ReturnType.FullName) return;

        var il = body.GetILProcessor();
        // Keep the original instruction as the entry label for all branches.
        entry.OpCode = OpCodes.Nop;
        entry.Operand = null;
        var anchor = call.Previous;
        var original = il.Create(OpCodes.Ldarg_0);
        var outside = il.Create(OpCodes.Ldnull);
        void Add(Instruction ins) => il.InsertBefore(anchor, ins);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldarg_2));
        bool checkPosition = PreparedEntry.SupportsOptimizedCore(module);
        if (checkPosition)
            foreach (string axis in new[] { "X", "Y" })
            {
                Add(il.Create(OpCodes.Ldloca, position));
                Add(il.Create(OpCodes.Ldfld, new FieldReference(axis, module.TypeSystem.Single, position.VariableType)));
            }
        Add(il.Create(OpCodes.Call, module.ImportReference(typeof(DebrisCapacity).GetMethod(
            checkPosition ? nameof(DebrisCapacity.GetSingleFarmerAt) : nameof(DebrisCapacity.GetSingleFarmer))!)));
        Add(il.Create(OpCodes.Castclass, finder.ReturnType));
        Add(il.Create(OpCodes.Stloc, farmer));
        Add(il.Create(OpCodes.Ldloc, farmer));
        Add(il.Create(OpCodes.Brfalse, original));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldloc, position));
        Add(il.Create(OpCodes.Ldloc, farmer));
        Add(il.Create(OpCodes.Call, range));
        Add(il.Create(OpCodes.Brfalse, outside));
        var difference = new VariableDefinition(position.VariableType);
        body.Variables.Add(difference);
        Add(il.Create(OpCodes.Ldloc, farmer));
        Add(il.Create(OpCodes.Callvirt, playerPosition));
        Add(il.Create(OpCodes.Ldloc, position));
        Add(il.Create(OpCodes.Call, subtract));
        Add(il.Create(OpCodes.Stloc, difference));
        Add(il.Create(OpCodes.Ldloca, difference));
        Add(il.Create(OpCodes.Call, squared));
        Add(il.Create(OpCodes.Ldc_R4, float.MaxValue));
        Add(il.Create(OpCodes.Bge_Un, outside));
        Add(il.Create(OpCodes.Ldloc, farmer));
        Add(il.Create(OpCodes.Br, store));
        Add(outside);
        Add(il.Create(OpCodes.Br, store));
        Add(original);
    }
    finally { body.OptimizeMacros(); }
}

static void OptimizeEmptyLocationQueries(ModuleDefinition module, TypeDefinition location)
{
    var largeTerrain = location.Methods.SingleOrDefault(method => method.Name == "getLargeTerrainFeatureAt" && method.Parameters.Count == 2);
    var tileProperties = location.Methods.SingleOrDefault(method => method.Name == "doesTileHaveProperty" && method.Parameters.Count == 5);
    var terrainEmpty = largeTerrain?.Body.ExceptionHandlers.SingleOrDefault()?.HandlerEnd;
    var propertiesFromMap = tileProperties?.Body.ExceptionHandlers.LastOrDefault()?.HandlerEnd;
    if (largeTerrain is null || terrainEmpty?.OpCode != OpCodes.Ldnull || terrainEmpty.Next?.OpCode != OpCodes.Ret
        || tileProperties is null || !tileProperties.Body.InitLocals || propertiesFromMap?.OpCode != OpCodes.Ldloc_1)
        return;

    // Empty collections contribute no collision or property overrides. The
    // original search and its public hook remain available for every tile.
    var terrainIL = largeTerrain.Body.GetILProcessor();
    var terrainEntry = largeTerrain.Body.Instructions[0];
    InsertCount(terrainIL, terrainEntry, "largeTerrainFeatures");
    terrainIL.InsertBefore(terrainEntry, terrainIL.Create(OpCodes.Brfalse, terrainEmpty));

    // The bypassed setup only constructs a tile coordinate and sets the
    // blocked flag to false. The flag is already zero in an initialized local.
    var propertyIL = tileProperties.Body.GetILProcessor();
    var propertyEntry = tileProperties.Body.Instructions[0];
    InsertCount(propertyIL, propertyEntry, "buildings");
    propertyIL.InsertBefore(propertyEntry, propertyIL.Create(OpCodes.Brtrue, propertyEntry));
    InsertCount(propertyIL, propertyEntry, "furniture");
    propertyIL.InsertBefore(propertyEntry, propertyIL.Create(OpCodes.Brfalse, propertiesFromMap));

    void InsertCount(ILProcessor il, Instruction anchor, string name)
    {
        var field = location.Fields.Single(value => value.Name == name);
        var count = new MethodReference("get_Count", module.TypeSystem.Int32, field.FieldType) { HasThis = true };
        il.InsertBefore(anchor, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(anchor, il.Create(OpCodes.Ldfld, field));
        il.InsertBefore(anchor, il.Create(OpCodes.Callvirt, count));
    }
}

// Keep the original calls, branch targets, exception regions and thread.
// Install the set together. A different game signature leaves it untouched.
static void PrepareFarmSignals(ModuleDefinition module, TypeDefinition game)
{
    var title = module.GetType("StardewValley.Menus.TitleMenu");
    var save = module.GetType("StardewValley.SaveGame");
    var confirm = title?.Methods.FirstOrDefault(m => m.HasBody && !m.IsStatic &&
        m.FullName == "System.Void StardewValley.Menus.TitleMenu::createdNewCharacter(System.Boolean)");
    var maps = game.Methods.FirstOrDefault(m => m.HasBody &&
        m.FullName == "System.Void StardewValley.Game1::loadForNewGame(System.Boolean)");
    var day = game.Methods.FirstOrDefault(m => m.HasBody &&
        m.FullName == "System.Void StardewValley.Game1::NewDay(System.Single)");
    var firstSave = save?.Methods.FirstOrDefault(m => m.HasBody && m.IsStatic && m.Name == "Save" && !m.HasParameters);
    if (confirm == null || maps == null || day == null || firstSave == null) return;
    Mark(confirm, nameof(FarmCreation.Confirm), true);
    Mark(maps, nameof(FarmCreation.Load));
    Mark(day, nameof(FarmCreation.Day));
    Mark(firstSave, nameof(FarmCreation.Save));

    void Mark(MethodDefinition method, string name, bool flag = false)
    {
        var code = method.Body.GetILProcessor();
        var first = method.Body.Instructions[0];
        if (flag) code.InsertBefore(first, code.Create(OpCodes.Ldarg_1));
        code.InsertBefore(first, code.Create(OpCodes.Call, module.ImportReference(typeof(FarmCreation).GetMethod(name)!)));
    }
}

static void PrepareCheckpointSpawn(ModuleDefinition module, TypeDefinition saveGame)
{
    var loader = saveGame.NestedTypes.FirstOrDefault(type => type.Name.StartsWith("<getLoadEnumerator>d__", StringComparison.Ordinal))
        ?.Methods.SingleOrDefault(method => method.Name == "MoveNext" && method.HasBody);
    if (loader is null) return;
    var instructions = loader.Body.Instructions;
    var prepare = instructions.FirstOrDefault(value => value.Operand is MethodReference
        { Name: "addNewFarmBuildingMaps", DeclaringType.FullName: "StardewValley.Game1" });
    var sheets = instructions.FirstOrDefault(value => value.Operand is MethodReference
        { Name: "LoadTileSheets", DeclaringType.FullName: "xTile.Map" });
    var entry = sheets?.Previous?.Previous?.Previous;
    var fallback = entry?.Previous?.Previous?.Previous?.Previous?.Previous;
    if (prepare?.Next is not { } original ||
        entry?.Operand is not MethodReference { Name: "get_currentLocation", DeclaringType.FullName: "StardewValley.Game1" } ||
        fallback?.Operand != entry || fallback.Previous?.Operand is not VariableDefinition defaultBed)
        return;

    // Join the normal loader just before it loads the selected map's tiles.
    // Keep the overnight bed, the save metadata and the rest of world setup.
    var il = loader.Body.GetILProcessor();
    var place = il.Create(OpCodes.Call, module.ImportReference(typeof(CheckpointSpawn).GetMethod(nameof(CheckpointSpawn.TryPlaceFarmer))!));
    var useBed = il.Create(OpCodes.Brfalse, original);
    var clearBedFlag = il.Create(OpCodes.Ldc_I4_0);
    var storeBedFlag = il.Create(OpCodes.Stloc, defaultBed);
    il.InsertAfter(prepare, place);
    il.InsertAfter(place, useBed);
    il.InsertAfter(useBed, clearBedFlag);
    il.InsertAfter(clearBedFlag, storeBedFlag);
    il.InsertAfter(storeBedFlag, il.Create(OpCodes.Br, entry));
}

static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> types)
{
    foreach (var type in types)
    {
        yield return type;
        foreach (var nested in AllTypes(type.NestedTypes)) yield return nested;
    }
}

static bool HasGenericParent(TypeDefinition type) => type.DeclaringType is { } parent && (parent.HasGenericParameters || HasGenericParent(parent));

static void PrepareTabletUiScale(ModuleDefinition module, TypeDefinition options)
{
    // Layout, UI render targets, SMAPI cursor coordinates and vanilla hit tests all
    // read this getter. Use the actual player's drawable set by Game1.SetWindowSize.
    var getter = options.Properties.Single(p => p.Name == "uiScale").GetMethod;
    var game = module.GetType("StardewValley.Game1");
    var instance = game.Fields.Single(f => f.Name == "game1");
    var window = game.Fields.Single(f => f.Name == "localMultiplayerWindow");
    var apply = module.ImportReference(typeof(TabletUiScale).GetMethod(nameof(TabletUiScale.Apply))!);
    var il = getter.Body.GetILProcessor();
    var ret = getter.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    foreach (var dimension in new[] { "Width", "Height" })
    {
        il.InsertBefore(ret, il.Create(OpCodes.Ldsfld, instance));
        il.InsertBefore(ret, il.Create(OpCodes.Ldflda, window));
        il.InsertBefore(ret, il.Create(OpCodes.Ldfld, new FieldReference(dimension, module.TypeSystem.Int32, window.FieldType)));
    }
    il.InsertBefore(ret, il.Create(OpCodes.Call, apply));
}

// Scope the game's own font measurements and drawing at their dialogue call sites.
// This includes the first page, which the game measures inside its constructors.
static void PrepareDialogueText(ModuleDefinition module,TypeDefinition dialogue)
{
    var spriteText=module.GetType("StardewValley.BellsAndWhistles.SpriteText");
    var apply=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Apply))!);
    var enter=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Enter))!);
    var exit=module.ImportReference(typeof(DialogueTextScale).GetMethod(nameof(DialogueTextScale.Exit))!);
    var getter=spriteText.Properties.Single(p=>p.Name=="FontPixelZoom").GetMethod;
    foreach(var ret in getter.Body.Instructions.Where(i=>i.OpCode==OpCodes.Ret).ToArray()){
        ret.OpCode=OpCodes.Call;ret.Operand=apply;
        getter.Body.GetILProcessor().InsertAfter(ret,Instruction.Create(OpCodes.Ret));
    }
    var wrappers=new Dictionary<string,MethodDefinition>();
    foreach(var method in dialogue.Methods.Where(m=>m.HasBody).ToArray())
    foreach(var ins in method.Body.Instructions){
        if(ins.OpCode!=OpCodes.Call || ins.Operand is not MethodReference target || target.DeclaringType.FullName!=spriteText.FullName
            || target.Name is not ("getWidthOfString" or "getHeightOfString" or "getSubstringBeyondHeight" or "drawString"))continue;
        if(!wrappers.TryGetValue(target.FullName,out var wrapper)){
            wrapper=new MethodDefinition("__StarDuo_DialogueText_"+wrappers.Count,Attr.Private|Attr.Static,target.ReturnType);
            foreach(var arg in target.Parameters)wrapper.Parameters.Add(new ParameterDefinition(arg.ParameterType));
            dialogue.Methods.Add(wrapper);wrappers.Add(target.FullName,wrapper);
            var il=wrapper.Body.GetILProcessor();
            il.Emit(OpCodes.Call,enter);
            var start=Instruction.Create(OpCodes.Nop);il.Append(start);
            PreparedEntry.EmitArguments(il,wrapper);il.Emit(OpCodes.Call,target);
            VariableDefinition? result=null;
            if(target.ReturnType.MetadataType!=MetadataType.Void){
                result=new VariableDefinition(target.ReturnType);wrapper.Body.Variables.Add(result);il.Emit(OpCodes.Stloc,result);
            }
            var done=Instruction.Create(OpCodes.Nop);il.Emit(OpCodes.Leave,done);
            var cleanup=Instruction.Create(OpCodes.Call,exit);il.Append(cleanup);il.Emit(OpCodes.Endfinally);
            il.Append(done);
            if(result!=null)il.Emit(OpCodes.Ldloc,result);
            il.Emit(OpCodes.Ret);
            wrapper.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally){
                TryStart=start,TryEnd=cleanup,HandlerStart=cleanup,HandlerEnd=done});
        }
        ins.Operand=wrapper;
    }
}

static string Signature(TypeReference type) => type switch
{
    GenericParameter parameter => (parameter.Type == GenericParameterType.Method ? "!!" : "!") + parameter.Position,
    ArrayType array => Signature(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]",
    GenericInstanceType generic => generic.ElementType.FullName + "<" + string.Join(",", generic.GenericArguments.Select(Signature)) + ">",
    ByReferenceType reference => Signature(reference.ElementType) + "&",
    PointerType pointer => Signature(pointer.ElementType) + "*",
    _ => type.FullName
};
