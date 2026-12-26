using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class DebrisBoundsPreparation
{
    internal static void Prepare(TypeDefinition netEvent, FieldReference incoming, MethodReference count)
    {
        var module = netEvent.Module;
        var pause = module.GetType("StardewValley.Network.NetPausableField`3")?.Properties
            .SingleOrDefault(p => p.Name == "Paused")?.GetMethod;
        var code = pause?.Body.Instructions;
        var debris = module.GetType("StardewValley.Debris")?.Methods.SingleOrDefault(m => m.Name == "updateChunks");
        if (debris == null || code is not { Count: 6 } || code[1].Operand is not FieldReference { Name: "pauseEvent" } events
            || code[2].Operand is not MethodReference { Name: "Poll" } poll || code[4].Operand is not FieldReference { Name: "paused" } paused)
            return;

        var il = NewBody(netEvent, "__StarDuo_EmptyIncoming");
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, incoming);
        il.Emit(OpCodes.Callvirt, count);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        // Inspect the live queue without polling it or dispatching a Mod callback.
        // Both fields remain private. A queued pause *or resume* takes the native path.
        il = NewBody(pause!.DeclaringType, "__StarDuo_IdlePosition");
        var busy = il.Create(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, paused);
        il.Emit(OpCodes.Brtrue_S, busy);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, events);
        il.Emit(OpCodes.Call, new MethodReference("__StarDuo_EmptyIncoming", module.TypeSystem.Boolean, poll.DeclaringType) { HasThis = true });
        il.Emit(OpCodes.Ret);
        il.Append(busy);
        il.Emit(OpCodes.Ret);
        PreparePositionRead(module, il.Body.Method);

        debris.Body.SimplifyMacros();
        try
        {
            InsertBoundsCheck(debris);
            SettledDebrisPreparation.Insert(debris);
            PrepareBounceSound(debris);
        }
        finally { debris.Body.OptimizeMacros(); }
    }

    // Just the local, unpositioned shiny4 bounce. The pickup/coin path,
    // the explosion, the physics and the multiplayer event remain intact.
    private static void PrepareBounceSound(MethodDefinition update)
    {
        if (!PreparedEntry.SupportsDrops(update.Module)) return;
        var cue = update.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldstr && Equals(i.Operand, "shiny4"));
        var start = cue?.Previous;
        if (start?.OpCode != OpCodes.Ldarg || start.Operand != update.Parameters[1] ||
            start.Previous?.OpCode != OpCodes.Brfalse || start.Previous.Operand is not Instruction after ||
            after.Previous?.OpCode != OpCodes.Callvirt ||
            after.Previous.Operand is not MethodReference { Name:"playSound", DeclaringType.FullName:"StardewValley.GameLocation" }
            || after.Previous.Previous?.OpCode != OpCodes.Ldc_I4 || !Equals(after.Previous.Previous.Operand, 0))
            return;
        var il = update.Body.GetILProcessor();
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(start, il.Create(OpCodes.Call, update.Module.ImportReference(typeof(DebrisCapacity)
            .GetMethod(nameof(DebrisCapacity.PlayBounce))!)));
        il.InsertBefore(start, il.Create(OpCodes.Brfalse, after));
    }

    private static ILProcessor NewBody(TypeDefinition type, string name)
    {
        var method = new MethodDefinition(name, MethodAttributes.Assembly | MethodAttributes.HideBySig, type.Module.TypeSystem.Boolean);
        type.Methods.Add(method);
        return method.Body.GetILProcessor();
    }

    private static void PreparePositionRead(ModuleDefinition module, MethodDefinition idle)
    {
        // The exact Steam implementation checks host pause, then polls an instance
        // queue via a second generic getter. Both can cancel interpolation.
        if (module.Mvid != new Guid("e2d77e0c-417e-41ec-b5ab-ab6e915ce317")) return;
        var position = module.GetType("StardewValley.Network.NetPosition")?.Methods
            .SingleOrDefault(m => m.Name == "Get" && !m.HasParameters && m.HasBody);
        var baseRead = idle.DeclaringType.Methods.SingleOrDefault(m => m.Name == "Get" && !m.HasParameters && m.HasBody);
        var game = module.GetType("StardewValley.Game1");
        var mode = game?.Fields.SingleOrDefault(f => f.Name == "multiplayerMode"
            && f.IsStatic && f.FieldType.MetadataType == MetadataType.Byte);
        var singlePlayer = game?.Fields.SingleOrDefault(f => f.Name == "singlePlayer" && f.IsLiteral);
        var code = position?.Body.Instructions;
        var nested = baseRead?.Body.Instructions;
        if (mode == null || singlePlayer?.HasConstant != true || Convert.ToInt32(singlePlayer.Constant) != 0
            || code is not { Count: 8 } || nested is not { Count: 12 }
            || code[0].Operand is not MethodReference { Name: "get_HostPaused" }
            || code[1].Operand != code[5] || code[3].Operand is not FieldReference { Name: "Field" } field
            || code[4].Operand is not MethodReference { Name: "CancelInterpolation" } cancel
            || code[6].Operand is not MethodReference { Name: "Get" } inherited
            || inherited.DeclaringType.GetElementType().FullName != idle.DeclaringType.FullName
            || nested[1].Operand is not MethodReference { Name: "get_Paused" }
            || nested[2].Operand != nested[7] || nested[6].Operand is not MethodReference { Name: "CancelInterpolation" }
            || nested[10].Operand is not MethodReference { Name: "Get" } value) return;

        var processor = position!.Body.GetILProcessor();
        var stock = code[5];
        var start = processor.Create(OpCodes.Ldsfld, mode);
        // The host-paused path falls straight into the original base read after
        // cancellation. Neither a queued pause/resume nor a patched accessor may
        // bypass the original poll, including a callback which mutates the position.
        processor.InsertBefore(stock, processor.Create(OpCodes.Br, stock));
        code[1].Operand = start;
        processor.InsertBefore(stock, start);
        void Add(Instruction i) => processor.InsertBefore(stock, i);
        Add(processor.Create(OpCodes.Brtrue, stock));
        Add(processor.Create(OpCodes.Call, module.ImportReference(typeof(ManagedDetours)
            .GetProperty(nameof(ManagedDetours.PositionReadUnmodified))!.GetMethod!)));
        Add(processor.Create(OpCodes.Brfalse, stock));
        Add(processor.Create(OpCodes.Ldarg_0));
        Add(processor.Create(OpCodes.Call, new MethodReference(idle.Name, module.TypeSystem.Boolean,
            inherited.DeclaringType) { HasThis = true }));
        Add(processor.Create(OpCodes.Brfalse, stock));
        Add(processor.Create(OpCodes.Ldarg_0));
        Add(processor.Create(OpCodes.Ldfld, field));
        Add(processor.Create(OpCodes.Callvirt, new MethodReference(value.Name, value.ReturnType,
            cancel.DeclaringType) { HasThis = true }));
        Add(processor.Create(OpCodes.Ret));
    }

    private static void InsertBoundsCheck(MethodDefinition update)
    {
        var body = update.Body.Instructions;
        var minimumX = body.SingleOrDefault(i => i.OpCode == OpCodes.Ldc_R4 && Equals(i.Operand, -128f)
            && i.Previous.Operand is MethodReference { Name: "get_X", DeclaringType.Name: "NetPosition" });
        if (minimumX == null) return;
        int start = body.IndexOf(minimumX) - 3;
        if (start < 0 || start + 35 >= body.Count) return;
        Instruction At(int n) => body[start + n];
        bool Coordinate(int n, string getter) => At(n).OpCode == OpCodes.Ldloc && At(n).Operand == At(0).Operand
            && At(n+1).Operand is FieldReference { Name: "position", DeclaringType.Name: "Chunk" }
            && At(n+2).Operand is MethodReference m && m.Name == getter && m.DeclaringType.Name == "NetPosition";
        bool Limit(int n, string dimension) => At(n).OpCode == OpCodes.Ldarg && At(n).Operand == update.Parameters[1]
            && At(n+1).Operand is FieldReference { Name: "map" } && At(n+2).Operand is MethodReference m
            && m.DeclaringType.FullName == "xTile.Map" && m.Name == dimension
            && At(n+3).OpCode == OpCodes.Ldc_I4 && Equals(At(n+3).Operand, 64)
            && At(n+4).OpCode == OpCodes.Add && At(n+5).OpCode == OpCodes.Conv_R4;
        var outside = At(30);
        if (At(0).Operand is not VariableDefinition chunk || !Coordinate(0,"get_X") || !Coordinate(5,"get_Y")
            || !Coordinate(10,"get_X") || !Coordinate(20,"get_Y") || !Equals(At(8).Operand,-64f)
            || !Limit(13,"get_DisplayWidth") || !Limit(23,"get_DisplayHeight")
            || At(4).OpCode != OpCodes.Blt || At(9).OpCode != OpCodes.Blt || At(19).OpCode != OpCodes.Bge
            || At(4).Operand != outside || At(9).Operand != outside || At(19).Operand != outside
            || At(29).OpCode != OpCodes.Blt_Un || At(29).Operand is not Instruction inside
            || At(33).Operand is not MethodReference { Name: "RemoveAt" }) return;

        // Branches from earlier effects already land at At(0). Keep that label;
        // both outcomes rejoin the game's existing remove/continue destinations.
        var il = update.Body.GetILProcessor();
        var anchor = At(1);
        At(0).OpCode = OpCodes.Nop;
        At(0).Operand = null;
        il.InsertBefore(anchor, il.Create(OpCodes.Ldloc, chunk));
        il.InsertBefore(anchor, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(anchor, il.Create(OpCodes.Call, update.Module.ImportReference(
            typeof(DebrisCapacity).GetMethod(nameof(DebrisCapacity.CheckChunkBounds))!)));
        il.InsertBefore(anchor, il.Create(OpCodes.Switch, new[] { inside, outside }));
        il.InsertBefore(anchor, il.Create(OpCodes.Ldloc, chunk));
    }
}
