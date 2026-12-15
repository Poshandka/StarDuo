using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class DebrisPresencePreparation
{
    // The stock first iteration checks the local player, then the remote roots.
    // For an empty remote dictionary there is no need to construct, advance and
    // dispose a FarmerCollection.Enumerator. Keep BOTH live location reads and
    // GameLocation.Equals. No farmer or presence result survives this call.
    internal static void Insert(MethodDefinition update)
    {
        var module = update.Module;
        if (module.Mvid != new Guid("e2d77e0c-417e-41ec-b5ab-ab6e915ce317")) return;
        var call = update.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name: "Any", DeclaringType.FullName: "StardewValley.Network.FarmerCollection" });
        if (call?.Operand is not MethodDefinition any || any.HasParameters ||
            any.ReturnType.MetadataType != MetadataType.Boolean ||
            call.Previous?.Operand is not FieldReference { Name: "farmers" }) return;
        var farmers = any.DeclaringType;
        var filter = farmers.Fields.Single(f => f.Name == "_locationFilter");
        var game = module.GetType("StardewValley.Game1");
        var player = game.Methods.Single(m => m.Name == "get_player");
        var enumerator = farmers.NestedTypes.Single(t => t.Name == "Enumerator");
        var reads = enumerator.Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
        var location = reads.First(i => i.Operand is MethodReference { Name: "get_currentLocation" });
        var equals = reads.First(i => i.Operand is MethodReference { Name: "Equals" });
        var method = new MethodDefinition("__StarDuo_AnyForDebris", MethodAttributes.Assembly | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        farmers.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        var native = il.Create(OpCodes.Ldarg_0);
        var match = il.Create(OpCodes.Ldc_I4_1);
        var empty = il.Create(OpCodes.Ldc_I4_0);
        var who = new VariableDefinition(player.ReturnType);
        method.Body.Variables.Add(who);
        method.Body.InitLocals = true;

        il.Emit(OpCodes.Ldsfld, game.Fields.Single(f => f.Name == "multiplayerMode"));
        il.Emit(OpCodes.Brtrue_S, native);
        il.Emit(OpCodes.Call, game.Methods.Single(m => m.Name == "get_IsMultiplayer"));
        il.Emit(OpCodes.Brtrue_S, native);
        il.Emit(OpCodes.Call, player);
        il.Emit(OpCodes.Stloc_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, filter);
        il.Emit(OpCodes.Brfalse_S, match);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Callvirt, (MethodReference)location.Operand);
        il.Emit(OpCodes.Brfalse_S, empty);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, filter);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Callvirt, (MethodReference)location.Operand);
        il.Emit(OpCodes.Callvirt, (MethodReference)equals.Operand);
        il.Emit(OpCodes.Ret);
        il.Append(empty);
        il.Emit(OpCodes.Ret);
        il.Append(match);
        il.Emit(OpCodes.Ret);
        il.Append(native);
        il.Emit(OpCodes.Callvirt, any);
        il.Emit(OpCodes.Ret);
        // Keep the original Any operand and its entry stack intact for Mod patches.
        var guard = module.ImportReference(typeof(DebrisCapacity)
            .GetProperty(nameof(DebrisCapacity.LocalPresenceEnabled))!.GetMethod!);
        update.Body.SimplifyMacros();
        var body = update.Body.GetILProcessor();
        body.InsertBefore(call, body.Create(OpCodes.Call, guard));
        body.InsertBefore(call, body.Create(OpCodes.Brfalse, call));
        body.InsertBefore(call, body.Create(OpCodes.Callvirt, method));
        body.InsertBefore(call, body.Create(OpCodes.Br, call.Next));
        update.Body.OptimizeMacros();
    }
}
