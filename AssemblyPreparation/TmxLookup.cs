using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

// Keep the stock loader and all SMAPI invalidations. Within one LoadLayers,
// an unflagged static GID always resolves to the same sheet and index.
// The TMX reader normally walks tilesets and LINQ-filters animation metadata
// even when it has just resolved the same GID in the same layer.
internal static class TmxLookup
{
    internal static bool Prepare(string source, string target, AssemblyDefinition assembly)
    {
        var module = assembly.MainModule;
        if (assembly.Name.Name != "TMXTile" || assembly.Name.HasPublicKey ||
            module.Mvid != new Guid("ecfaae9d-330a-43b6-849f-fae77b818c6a") ||
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))) !=
                "E71FF780E56DA8DFB9F8FCD169A9F56D6556538374E8B080709CA0B0772E0167")
        {
            File.Copy(source, target, true);
            return false;
        }

        var type = module.GetType("TMXTile.TMXFormat");
        var load = type.Methods.Single(m => m.Name == "LoadLayers");
        var tile = type.Methods.Single(m => m.Name == "LoadTile");
        var calls = load.Body.Instructions.Where(i => i.OpCode == OpCodes.Call && i.Operand == tile).ToArray();
        if (calls.Length != 2 || !tile.IsAssembly || tile.Parameters.Count != 3)
            throw new InvalidDataException($"Unexpected TMX call sites {calls.Length} {tile.Attributes} {tile.Parameters.Count}");
        var layer = tile.Parameters[0].ParameterType;
        var sprite = tile.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
            .Single(m => m.Name == ".ctor" && m.DeclaringType.FullName == "xTile.Tiles.StaticTile").DeclaringType;
        var slots = new ArrayType(sprite);
        const int limit = 8192;
        var resolve = new MethodDefinition("ResolveStaticGid", MethodAttributes.Private | MethodAttributes.HideBySig,
            tile.ReturnType);
        type.Methods.Add(resolve);
        foreach (var arg in tile.Parameters) resolve.Parameters.Add(new ParameterDefinition(arg.ParameterType));
        var cache = new ParameterDefinition(slots);
        resolve.Parameters.Add(cache);
        var temp = new VariableDefinition(tile.ReturnType);
        var proto = new VariableDefinition(sprite);
        resolve.Body.Variables.Add(temp);
        resolve.Body.Variables.Add(proto);
        var il = resolve.Body.GetILProcessor();
        var slow = il.Create(OpCodes.Ldarg_0);
        var done = il.Create(OpCodes.Ldloc, temp);
        var nonzero = il.Create(OpCodes.Ldarg_3);
        // A zero GID already returns null before any map access.
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Brtrue, nonzero);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Append(nonzero);
        il.Emit(OpCodes.Ldc_I4, limit);
        il.Emit(OpCodes.Bge_Un, slow);
        il.Emit(OpCodes.Ldarg, cache);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, proto);
        il.Emit(OpCodes.Ldloc, proto);
        il.Emit(OpCodes.Brfalse, slow);

        // StaticTile.Clone creates a distinct tile bound to the current layer.
        // Copy both metadata properties created by this exact TMX reader.
        var clone = new MethodReference("Clone", tile.ReturnType, sprite) { HasThis = true };
        clone.Parameters.Add(new ParameterDefinition(layer));
        il.Emit(OpCodes.Ldloc, proto);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, clone);
        il.Emit(OpCodes.Stloc, temp);
        var extensions = module.GetType("TMXTile.TMXExtensions").Methods;
        foreach (string name in new[] { "RotationValue", "Flip" })
        {
            il.Emit(OpCodes.Ldloc, temp);
            il.Emit(OpCodes.Ldloc, proto);
            il.Emit(OpCodes.Call, extensions.Single(m => m.Name == "Get" + name));
            il.Emit(OpCodes.Call, extensions.Single(m => m.Name == "Set" + name));
        }
        il.Emit(OpCodes.Br, done);
        il.Append(slow);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Call, tile);
        il.Emit(OpCodes.Stloc, temp);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4, limit);
        il.Emit(OpCodes.Bge_Un, done);
        il.Emit(OpCodes.Ldarg, cache);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Isinst, sprite);
        il.Emit(OpCodes.Stelem_Ref);
        il.Append(done);
        il.Emit(OpCodes.Ret);
        resolve.Body.OptimizeMacros();

        // At most 64 KiB of references per parse. Nothing survives a reload,
        // an exception, or a change of content pack. Flagged, animated and
        // high-numbered tiles still execute the original lookup every time.
        load.Body.SimplifyMacros();
        var table = new VariableDefinition(slots);
        load.Body.Variables.Add(table);
        var at = load.Body.Instructions[0];
        il = load.Body.GetILProcessor();
        il.InsertBefore(at, il.Create(OpCodes.Ldc_I4, limit));
        il.InsertBefore(at, il.Create(OpCodes.Newarr, sprite));
        il.InsertBefore(at, il.Create(OpCodes.Stloc, table));
        foreach (var call in calls)
        {
            il.InsertBefore(call, il.Create(OpCodes.Ldloc, table));
            call.Operand = resolve;
        }
        load.Body.OptimizeMacros();
        assembly.Write(target, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
        return true;
    }
}
