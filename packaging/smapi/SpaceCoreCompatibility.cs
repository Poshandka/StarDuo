using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewModdingAPI.Framework.ModLoading;

public static class SpaceCoreCompatibility
{
    private static readonly Guid SupportedModule = new("12b5fe94-32f9-4c74-a4d2-df56f31965c1");

    internal static bool UseSourceSymbols(string modId, ModuleDefinition module)
    {
        if (!OperatingSystem.IsIOS() || modId != "spacechase0.SpaceCore" || module.Mvid != SupportedModule
            || !File.Exists(SymbolImagePath))
            return false;

        var gather = module.GetType("SpaceCore.SpaceCore")?.Methods.SingleOrDefault(method => method.Name == "GatherLocals" && method.HasBody);
        if (gather is null)
            return false;
        var location = gather.Body.Instructions.SingleOrDefault(instruction => instruction.OpCode == OpCodes.Callvirt
            && instruction.Operand is MethodReference { Name: "get_Location", DeclaringType.FullName: "System.Reflection.Assembly" });
        if (location is null)
            return false;

        // SpaceCore reads the PE metadata without loading this file. Keep the
        // original definitions paired with the locals named by its embedded PDB.
        location.OpCode = OpCodes.Call;
        location.Operand = module.ImportReference(typeof(SpaceCoreCompatibility).GetMethod(nameof(SourceAssemblyLocation))!);
        AllowCheckpointOnlySaves(module);
        PrepareSerializationPath(module);
        IdentifySerializationProvider(module);
        return true;
    }

    // PyTK Lite uses the original UniqueID but only implements texture
    // features. Leave every other registry check and serializer intact.
    private static void IdentifySerializationProvider(ModuleDefinition module)
    {
        var ctor = module.GetType("SpaceCore.Framework.SerializerManager")?.Methods
            .SingleOrDefault(m => m.IsConstructor && !m.IsStatic && m.HasBody);
        var check = ctor?.Body.Instructions.SingleOrDefault(i =>
            i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference
                { Name: "IsLoaded", DeclaringType.FullName: "StardewModdingAPI.IModRegistry", Parameters.Count: 1 }
            && i.Previous?.Operand is "Platonymous.Toolkit"
            && i.Next?.OpCode == OpCodes.Stfld && i.Next.Operand is FieldReference { Name: "HasPyTk" });
        if (check == null) return;
        check.OpCode = OpCodes.Call;
        check.Operand = module.ImportReference(typeof(SpaceCoreCompatibility).GetMethod(nameof(HasPyTkSerializer))!);
    }

    public static bool HasPyTkSerializer(IModRegistry registry, string id)
    {
        if (!registry.IsLoaded(id)) return false;
        if (id != "Platonymous.Toolkit" || registry.Get(id) is not IModMetadata { Mod: { } mod })
            return true;
        var type = mod.GetType();
        return type.FullName != "PyTKLite.PyTKLiteMod"
            || type.Module.ModuleVersionId != new Guid("ae1bf380-4d1b-4953-87ed-4d730ae84297")
            || type.Assembly.GetType("PyTK.PyTKMod") != null;
    }

    private static void AllowCheckpointOnlySaves(ModuleDefinition module)
    {
        // A farm can have a mobile checkpoint before its first overnight save.
        // There is no separate legacy skills file to read in that case.
        var legacyPath = module.GetType("SpaceCore.Skills").Methods.Single(method => method.Name == "get_LegacyFilePath");
        var combine = legacyPath.Body.Instructions.Single(instruction => instruction.Operand is MethodReference
            { Name: "Combine", DeclaringType.FullName: "System.IO.Path" });
        combine.Operand = module.ImportReference(typeof(SpaceCoreCompatibility).GetMethod(nameof(CombineLegacyPath))!);

        var migrate = module.GetType("SpaceCore.Framework.LegacyDataMigrator").Methods.Single(method => method.Name == "OnSaveLoaded");
        var readPath = migrate.Body.Instructions.Single(instruction => instruction.Operand is MethodReference
            { Name: "get_CurrentSavePath", DeclaringType.FullName: "StardewModdingAPI.Constants" });
        var fileExists = migrate.Body.Instructions.First(instruction => instruction.Operand is MethodReference
            { Name: "get_Exists", DeclaringType.FullName: "System.IO.FileSystemInfo" });
        var legacyFileName = readPath.Next;
        if (legacyFileName.OpCode != OpCodes.Ldstr || !Equals(legacyFileName.Operand, "sleepy-eye.json")
            || fileExists.Next.Operand is not Instruction migrateProfessions)
            throw new InvalidOperationException("Unexpected SpaceCore legacy save migration layout.");

        // Skip just the optional legacy file when its parent is absent. The
        // normal profession migration and DataHelper operations still run.
        var il = migrate.Body.GetILProcessor();
        il.InsertBefore(legacyFileName, il.Create(OpCodes.Dup));
        il.InsertBefore(legacyFileName, il.Create(OpCodes.Brtrue_S, legacyFileName));
        il.InsertBefore(legacyFileName, il.Create(OpCodes.Pop));
        il.InsertBefore(legacyFileName, il.Create(OpCodes.Br, migrateProfessions));
    }

    private static void PrepareSerializationPath(ModuleDefinition module)
    {
        // Stardew serializes before creating the directory for the first
        // overnight save. SpaceCore writes its auxiliary file at that point.
        var serialize = module.GetType("SpaceCore.Patches.SaveGamePatcher").Methods.Single(method => method.Name == "SerializeProxy");
        var currentPath = serialize.Body.Instructions.Single(instruction => instruction.Operand is MethodReference
            { Name: "get_CurrentSavePath", DeclaringType.FullName: "StardewModdingAPI.Constants" });
        currentPath.Operand = module.ImportReference(typeof(SpaceCoreCompatibility).GetMethod(nameof(SerializationSaveFolder))!);

        var scan = serialize.Body.Instructions.Single(instruction => instruction.Operand is MethodReference
            { Name: "FindAndRemoveModNodes", DeclaringType.FullName: "SpaceCore.Patches.SaveGamePatcher" });
        scan.Operand = module.ImportReference(typeof(SpaceCoreCompatibility).GetMethod(nameof(ExtractModNodes))!);
    }

    // SpaceCore writes child indices from the original document, with entries
    // ordered from right to left, descendants before parents. XmlNodeList[i]
    // walks the sibling list. On a large farm that made wide lists quadratic.
    public static bool ExtractModNodes(XmlNode root, List<KeyValuePair<string, string>> nodes, string prefix)
    {
        var indices = new List<int>();
        int first = nodes.Count;
        VisitChildren(root);
        nodes.Reverse(first, nodes.Count - first);
        return IsModNode(root);

        void VisitChildren(XmlNode parent)
        {
            int depth = indices.Count;
            indices.Add(0);
            for (XmlNode? child = parent.FirstChild; child is not null; indices[depth]++)
            {
                var next = child.NextSibling;
                if (IsModNode(child))
                {
                    int slot = nodes.Count;
                    nodes.Add(default);
                    if (child.HasChildNodes) VisitChildren(child);
                    nodes[slot] = new(prefix + "/" + string.Join("/", indices), child.OuterXml);
                    parent.RemoveChild(child);
                }
                else if (child.HasChildNodes) VisitChildren(child);
                child = next;
            }
            indices.RemoveAt(depth);
        }

        static bool IsModNode(XmlNode node) => node.Attributes?["xsi:type"]?.Value.StartsWith("Mods_", StringComparison.Ordinal) == true;
    }

    private static string SymbolImagePath => Path.Combine(Constants.GamePath, "SourceSymbols", "Stardew Valley.pe");

    public static string SourceAssemblyLocation(Assembly assembly) => File.Exists(SymbolImagePath) ? SymbolImagePath : assembly.Location;

    public static string? CombineLegacyPath(string? directory, string fileName) => directory is null ? null : Path.Combine(directory, fileName);

    public static string SerializationSaveFolder()
    {
        if (Constants.CurrentSavePath is { } existing)
            return existing;
        var name = Constants.SaveFolderName ?? throw new InvalidOperationException("SpaceCore cannot identify the farm being saved.");
        return Directory.CreateDirectory(Path.Combine(Constants.SavesPath, name)).FullName;
    }
}
