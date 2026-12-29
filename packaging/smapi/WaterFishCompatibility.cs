using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace StardewModdingAPI.Framework.ModLoading;

public static class WaterFishCompatibility
{
    private static readonly Func<object, bool, string?, int, object>? Candidates =
        AppContext.GetData("StarDuo.WaterFishCandidates") as Func<object, bool, string?, int, object>;

    // Called by the rewritten DLL. The host owns the game references.
    public static object Select(object source, bool inherited, string? area, int season)
        => Candidates!(source, inherited, area, season);

    internal static bool TryApply(string id, string version, FileInfo file, ModuleDefinition module)
    {
        if (id != "shekurika.WaterFish" || version != "0.4.2" || Candidates == null
            || module.Assembly?.Name.Name != "showFishInWater"
            || module.Mvid != new Guid("c48696dc-d5ab-4bb7-b704-fe0b04e81287") || !Matches(file))
            return false;

        var method = module.GetType("showFishInWater.VanillaMethods")?.Methods
            .FirstOrDefault(m => m.Name == "GetFishFromLocationData");
        if (method?.HasBody != true || method.Body.Variables.Count < 5 ||
            method.Parameters.FirstOrDefault(p => p.Name == "isInherited" && p.ParameterType.MetadataType == MetadataType.Boolean) is not { } inherited)
            return false;

        var body = method.Body;
        var locals = body.Variables;
        var code = body.Instructions;
        if (locals[1].VariableType.FullName != "StardewValley.Season"
            || locals[2].VariableType.MetadataType != MetadataType.String
            || locals[4].VariableType.FullName != "System.Collections.Generic.IEnumerable`1<StardewValley.GameData.Locations.SpawnFishData>"
            || At(0xbc)?.Operand != locals[4] || At(0x106)?.Operand != locals[4]
            || At(0xdd)?.Operand is not MethodReference { Name: "OrderBy" }
            || At(0x101)?.Operand is not MethodReference { Name: "ThenBy" }
            || At(0x13e)?.Operand != inherited || At(0x1bf)?.Operand is not MethodReference { Name: "get_PlayerPosition" })
            return false;

        // Keep the source load and the store to the original IEnumerable local.
        // Only remove the now redundant three guards after get_Current. All
        // positional tests, queries, chance rolls and retries stay in WaterFish.
        var sort = code.Where(i => i.Offset >= 0xbe && i.Offset < 0x106).ToArray();
        var guards = code.Where(i => i.Offset >= 0x13e && i.Offset < 0x1b8).ToArray();
        var removed = sort.Concat(guards).ToHashSet();
        if (sort.Length == 0 || guards.Length == 0 || code.Any(i => !removed.Contains(i) &&
            (i.Operand is Instruction target && removed.Contains(target)
             || i.Operand is Instruction[] targets && targets.Any(removed.Contains)))
            || body.ExceptionHandlers.Any(h => removed.Contains(h.TryStart) || removed.Contains(h.TryEnd)
                || removed.Contains(h.HandlerStart) || removed.Contains(h.HandlerEnd) || removed.Contains(h.FilterStart)))
            return false;

        var select = module.ImportReference(typeof(WaterFishCompatibility).GetMethod(nameof(Select))!);
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        il.InsertBefore(sort[0], il.Create(OpCodes.Ldarg, inherited));
        il.InsertBefore(sort[0], il.Create(OpCodes.Ldloc, locals[2]));
        il.InsertBefore(sort[0], il.Create(OpCodes.Ldloc, locals[1]));
        il.InsertBefore(sort[0], il.Create(OpCodes.Call, select));
        il.InsertBefore(sort[0], il.Create(OpCodes.Castclass, locals[4].VariableType));
        foreach (var instruction in sort.Concat(guards))
            il.Remove(instruction);
        body.OptimizeMacros();
        return true;

        Instruction? At(int offset) => code.FirstOrDefault(i => i.Offset == offset);
    }

    private static bool Matches(FileInfo file)
    {
        try
        {
            using var stream = file.OpenRead();
            using var hash = SHA256.Create();
            return Convert.ToHexString(hash.ComputeHash(stream)) ==
                "653AE3FDA1C154FBDDFEFD74A5DCAEDBF1B438F7EB46603C89FA097FE03C1C67";
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
