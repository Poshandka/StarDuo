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
    internal static bool Prepare(string source, string target, AssemblyDefinition assembly, string? pairedTile = null, bool mobile = false)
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
        // A sparse map can use tiles from many distant tilesets. Allocate
        // only the pages it actually touches. Even a dense map is bounded.
        const int pageBits = 8, pageSize = 1 << pageBits, limit = 1 << 16;
        var slots = new ArrayType(sprite);
        var pages = new ArrayType(slots);
        var resolve = new MethodDefinition("ResolveStaticGid", MethodAttributes.Private | MethodAttributes.HideBySig,
            tile.ReturnType);
        type.Methods.Add(resolve);
        foreach (var arg in tile.Parameters) resolve.Parameters.Add(new ParameterDefinition(arg.ParameterType));
        var cache = new ParameterDefinition(pages);
        resolve.Parameters.Add(cache);
        var temp = new VariableDefinition(tile.ReturnType);
        var proto = new VariableDefinition(sprite);
        var page = new VariableDefinition(slots);
        resolve.Body.Variables.Add(temp);
        resolve.Body.Variables.Add(proto);
        resolve.Body.Variables.Add(page);
        var il = resolve.Body.GetILProcessor();
        var slow = il.Create(OpCodes.Ldarg_0);
        var done = il.Create(OpCodes.Ldloc, temp);
        var nonzero = il.Create(OpCodes.Ldarg_3);
        var lookup = il.Create(OpCodes.Ldloc, page);
        void PageAddress()
        {
            il.Emit(OpCodes.Ldarg, cache);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4, pageBits);
            il.Emit(OpCodes.Shr_Un);
        }
        void SlotIndex()
        {
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4, pageSize - 1);
            il.Emit(OpCodes.And);
        }
        // A zero GID already returns null before any map access.
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Brtrue, nonzero);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        il.Append(nonzero);
        il.Emit(OpCodes.Ldc_I4, limit);
        il.Emit(OpCodes.Bge_Un, slow);
        PageAddress();
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, page);
        il.Emit(OpCodes.Ldloc, page);
        il.Emit(OpCodes.Brtrue, lookup);
        PageAddress();
        il.Emit(OpCodes.Ldc_I4, pageSize);
        il.Emit(OpCodes.Newarr, sprite);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stloc, page);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Br, slow);
        il.Append(lookup);
        SlotIndex();
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Stloc, proto);
        il.Emit(OpCodes.Ldloc, proto);
        il.Emit(OpCodes.Brfalse, slow);

        // StaticTile.Clone creates a distinct tile bound to the current layer.
        // The pinned loader writes two Int32 zeros for an unflagged GID.
        // Only a verified, paired xTile can defer both writes on the fresh tile.
        var clone = new MethodReference("Clone", tile.ReturnType, sprite) { HasThis = true };
        clone.Parameters.Add(new ParameterDefinition(layer));
        il.Emit(OpCodes.Ldloc, proto);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, clone);
        il.Emit(OpCodes.Stloc, temp);
        if (TmxIdentity.PairedMethod(module, pairedTile) is { } mark)
        {
            il.Emit(OpCodes.Ldloc, temp);
            il.Emit(OpCodes.Callvirt, mark);
        }
        else
        {
            if (mobile)
            {
                // Portable TMX must also work with a previous verified game.
                // Only an unflagged, non-animated, freshly cloned tile can take
                // the optional path. Unknown xTile images retain both setters.
                var api = typeof(StarDuo.ModRuntime.IPlainTile);
                var action = api.GetMethod(nameof(StarDuo.ModRuntime.IPlainTile.PrepareZeroTransforms))!;
                var fallback = il.Create(OpCodes.Pop);
                il.Emit(OpCodes.Ldloc, temp);
                il.Emit(OpCodes.Isinst, module.ImportReference(api));
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Brfalse, fallback);
                il.Emit(OpCodes.Callvirt, module.ImportReference(action));
                il.Emit(OpCodes.Br, done);
                il.Append(fallback);
            }
            var extensions = module.GetType("TMXTile.TMXExtensions").Methods;
            foreach (string name in new[] { "RotationValue", "Flip" })
            {
                il.Emit(OpCodes.Ldloc, temp);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, extensions.Single(m => m.Name == "Set" + name));
            }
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
        il.Emit(OpCodes.Ldloc, page);
        SlotIndex();
        il.Emit(OpCodes.Ldloc, temp);
        il.Emit(OpCodes.Isinst, sprite);
        il.Emit(OpCodes.Stelem_Ref);
        il.Append(done);
        il.Emit(OpCodes.Ret);
        resolve.Body.OptimizeMacros();

        // The table dies with this parse. Flagged, animated and out-of-range
        // GIDs always execute the original lookup.
        load.Body.SimplifyMacros();
        var table = new VariableDefinition(pages);
        load.Body.Variables.Add(table);
        var at = load.Body.Instructions[0];
        il = load.Body.GetILProcessor();
        il.InsertBefore(at, il.Create(OpCodes.Ldc_I4, limit / pageSize));
        il.InsertBefore(at, il.Create(OpCodes.Newarr, slots));
        il.InsertBefore(at, il.Create(OpCodes.Stloc, table));
        foreach (var call in calls)
        {
            il.InsertBefore(call, il.Create(OpCodes.Ldloc, table));
            call.Operand = resolve;
        }
        load.Body.OptimizeMacros();
        foreach (var name in new[] { "TMXTile.TMXData", "TMXTile.TMXChunk" })
            ReserveDecodedTiles(module.GetType(name));
        assembly.Write(target, new WriterParameters { DeterministicMvid = true, Timestamp = 0 });
        return true;
    }

    // Each decoder starts with a fresh list. Use the actual split array or
    // decompressed bytes as the bound, never dimensions supplied in the XML.
    private static void ReserveDecodedTiles(TypeDefinition owner)
    {
        var decode = owner.Methods.Single(m => m.Name == "decode");
        var tiles = owner.Methods.Single(m => m.Name == "get_Tiles");
        var module = owner.Module;
        var capacity = new MethodReference("set_Capacity", module.TypeSystem.Void, tiles.ReturnType) { HasThis = true };
        capacity.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        decode.Body.SimplifyMacros();
        var code = decode.Body.Instructions;
        var split = code.Single(i => i.Operand is MethodReference { Name: "Split" });
        var bytes = (VariableDefinition)code.Single(i => i.OpCode == OpCodes.Ldlen).Previous.Operand;
        // All compression paths join at the initialization of the byte index.
        var loop = code.Single(i => i.OpCode == OpCodes.Br && i.Previous.OpCode == OpCodes.Stloc
            && i.Previous.Previous.OpCode == OpCodes.Ldc_I4 && i.Previous.Previous.Operand is 0);
        var il = decode.Body.GetILProcessor();
        // CSV stack is [list, parts]. Preserve both for the original Select/AddRange.
        var parts = new VariableDefinition(((MethodReference)split.Operand).ReturnType);
        decode.Body.Variables.Add(parts);
        var afterSplit = split.Next;
        il.InsertBefore(afterSplit, il.Create(OpCodes.Stloc, parts));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Dup));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Ldloc, parts));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Ldlen));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Conv_I4));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Callvirt, capacity));
        il.InsertBefore(afterSplit, il.Create(OpCodes.Ldloc, parts));
        // Keep BitConverter and the original handling of a partial last GID.
        il.InsertBefore(loop, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(loop, il.Create(OpCodes.Call, tiles));
        il.InsertBefore(loop, il.Create(OpCodes.Ldloc, bytes));
        il.InsertBefore(loop, il.Create(OpCodes.Ldlen));
        il.InsertBefore(loop, il.Create(OpCodes.Conv_I4));
        il.InsertBefore(loop, il.Create(OpCodes.Ldc_I4_2));
        il.InsertBefore(loop, il.Create(OpCodes.Shr_Un));
        il.InsertBefore(loop, il.Create(OpCodes.Callvirt, capacity));
        decode.Body.OptimizeMacros();
    }
}
