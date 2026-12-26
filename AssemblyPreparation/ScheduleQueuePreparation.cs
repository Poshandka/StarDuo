using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using StarDuo.ModRuntime;

internal static class ScheduleQueuePreparation
{
    private const string Queue = "StardewValley.Pathfinding.PriorityQueue";
    private const string Node = "StardewValley.Pathfinding.PathNode";

    internal static void Prepare(ModuleDefinition module)
    {
        if (module.Mvid != new Guid("e2d77e0c-417e-41ec-b5ab-ab6e915ce317")) return;
        var controller = module.GetType("StardewValley.Pathfinding.PathFindController");
        var dispatch = controller?.Methods.SingleOrDefault(m => m.Name == "findPathForNPCSchedules" &&
            m.IsStatic && m.Parameters.Count == 5);
        var site = dispatch?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodDefinition m && m.Name.StartsWith("__StarDuo_Original_", StringComparison.Ordinal));
        if (site?.Operand is not MethodDefinition original || original.DeclaringType != controller ||
            site.Next?.OpCode != OpCodes.Ret || original.Body.HasExceptionHandlers ||
            original.Body.Variables.Count != 13 || original.Body.Variables[0].VariableType.FullName != Queue)
            return;

        var code = original.Body.Instructions;
        if (code.Count != 221 || code[1].OpCode != OpCodes.Stloc_0 ||
            code.Any(i => i.Operand is Instruction[]) ||
            !code.Where(i => i.Operand is MethodReference { DeclaringType.FullName: Queue })
                .Select(i => (i.OpCode, ((MethodReference)i.Operand).FullName))
                .SequenceEqual(new[] {
                    (OpCodes.Newobj, $"System.Void {Queue}::.ctor()"),
                    (OpCodes.Callvirt, $"System.Void {Queue}::Enqueue({Node},System.Int32)"),
                    (OpCodes.Callvirt, $"System.Object {Queue}::Peek()"),
                    (OpCodes.Callvirt, $"{Node} {Queue}::Dequeue()"),
                    (OpCodes.Callvirt, $"System.Boolean {Queue}::Contains({Node},System.Int32)"),
                    (OpCodes.Callvirt, $"System.Void {Queue}::Enqueue({Node},System.Int32)"),
                    (OpCodes.Callvirt, $"System.Boolean {Queue}::IsEmpty()")
                }))
            return;

        // Leave the Harmony source untouched. Clone only this search, changing
        // the local queue type and its seven calls. All node, terrain, warp and
        // path cost calls still target their live game entry points.
        var fast = new MethodDefinition("__StarDuo_FindSchedulePath",
            MethodAttributes.Static | MethodAttributes.Private | MethodAttributes.HideBySig, original.ReturnType);
        controller!.Methods.Add(fast);
        foreach (var p in original.Parameters)
            fast.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
        var queue = module.ImportReference(typeof(ScheduleQueue<>)).MakeGenericInstanceType(module.GetType(Node));
        fast.Body.InitLocals = original.Body.InitLocals;
        foreach (var v in original.Body.Variables)
            fast.Body.Variables.Add(new VariableDefinition(v.Index == 0 ? queue : v.VariableType));

        // MemberRef signatures on ScheduleQueue<PathNode> use !0 for T.
        TypeReference Bind(TypeReference type) =>
            type.FullName == Node ? queue.ElementType.GenericParameters[0] : type;
        MethodReference BindCall(MethodReference source)
        {
            var call = new MethodReference(source.Name, Bind(source.ReturnType), queue) { HasThis = true };
            foreach (var p in source.Parameters)
                call.Parameters.Add(new ParameterDefinition(Bind(p.ParameterType)));
            return call;
        }

        var copies = code.ToDictionary(i => i, _ => Instruction.Create(OpCodes.Nop));
        foreach (var instruction in code)
        {
            var copy = copies[instruction];
            copy.OpCode = instruction.OpCode;
            copy.Operand = instruction.Operand switch
            {
                Instruction target => copies[target],
                VariableDefinition v => fast.Body.Variables[v.Index],
                ParameterDefinition p => fast.Parameters[p.Index],
                MethodReference { DeclaringType.FullName: Queue } call => BindCall(call),
                var other => other
            };
            fast.Body.Instructions.Add(copy);
        }

        // Share this guard with Harmony's direct forwarding branch. Keep a
        // static reference from the ordinary entry and recheck queue hooks on
        // every search, including ones made by an already-installed wrapper.
        var guard = new MethodDefinition("__StarDuo_ScheduleSearch",
            MethodAttributes.Static | MethodAttributes.Private | MethodAttributes.HideBySig, original.ReturnType);
        controller.Methods.Add(guard);
        foreach (var p in original.Parameters)
            guard.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
        var il = guard.Body.GetILProcessor();
        var enabled = module.ImportReference(typeof(ScheduleQueueMetrics)
            .GetProperty(nameof(ScheduleQueueMetrics.Enabled))!.GetMethod!);
        var stock = il.Create(OpCodes.Call, original);
        PreparedEntry.EmitArguments(il, guard);
        il.Emit(OpCodes.Call, enabled);
        il.Emit(OpCodes.Brfalse, stock);
        il.Emit(OpCodes.Call, fast);
        il.Emit(OpCodes.Ret);
        il.Append(stock);
        il.Emit(OpCodes.Ret);
        site.Operand = guard;
    }
}
