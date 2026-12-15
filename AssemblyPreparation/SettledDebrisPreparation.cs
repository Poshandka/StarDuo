using Mono.Cecil;
using Mono.Cecil.Cil;
using StarDuo.ModRuntime;

internal static class SettledDebrisPreparation
{
    // The source builder verifies this Steam core. Only its audited inert branch
    // is eligible. Other assemblies keep their complete physics implementation.
    private static readonly Guid SupportedCore = new("e2d77e0c-417e-41ec-b5ab-ab6e915ce317");

    internal static void Insert(MethodDefinition update)
    {
        if (update.Module.Mvid != SupportedCore) return;
        var body = update.Body.Instructions;
        var entry = body.SingleOrDefault(i => i.Operand is MethodReference { Name: "updateHoverPosition" })?.Next;
        var wall = body.SingleOrDefault(i => i.OpCode == OpCodes.Ldfld
            && i.Operand is FieldReference { Name: "hitWall", DeclaringType.Name: "Chunk" })?.Previous;
        if (entry?.OpCode != OpCodes.Ldloc || entry.Operand is not VariableDefinition chunk
            || entry.Next?.Operand is not FieldReference { Name: "position", DeclaringType.Name: "Chunk" }
            || wall?.OpCode != OpCodes.Ldloc || wall.Operand != chunk) return;

        // Original locals for the collision tile and for the per-chunk removal flag.
        // They must all be assigned on the shortcut, including on later loop iterations.
        var xStore = wall.Previous;
        for (int i = 0; i < 9 && xStore != null; i++) xStore = xStore.Previous;
        var beforeGate = body.SingleOrDefault(i => i.OpCode == OpCodes.Ldfld
            && i.Operand is FieldReference { Name: "hasPassedRestingLineOnce", DeclaringType.Name: "Chunk" }
            && i.Next?.Operand is MethodReference { Name: "get_Value" });
        var removalStore = beforeGate?.Previous;
        while (removalStore != null && removalStore != entry && removalStore.OpCode != OpCodes.Stloc)
            removalStore = removalStore.Previous;
        if (xStore?.OpCode != OpCodes.Stloc || xStore.Operand is not VariableDefinition x
            || wall.Previous.OpCode != OpCodes.Stloc || wall.Previous.Operand is not VariableDefinition y
            || x == y || x.VariableType.MetadataType != MetadataType.Int32 || y.VariableType.MetadataType != MetadataType.Int32
            || removalStore?.Operand is not VariableDefinition removed || removalStore.OpCode != OpCodes.Stloc
            || removed.VariableType.MetadataType != MetadataType.Boolean
            || removalStore.Previous.OpCode != OpCodes.Ldc_I4 || !Equals(removalStore.Previous.Operand, 0)
            || body.IndexOf(entry) >= body.IndexOf(removalStore) || body.IndexOf(removalStore) >= body.IndexOf(xStore)) return;

        var rotation = body.SingleOrDefault(i => i.OpCode == OpCodes.Stfld &&
            i.Operand is FieldReference { Name: "rotationVelocity", DeclaringType.Name: "Chunk" } &&
            i.Previous?.OpCode == OpCodes.Ldc_R4 && Equals(i.Previous.Operand, 0f))?.Previous.Previous;
        var location = update.Module.GetType("StardewValley.GameLocation");
        var dirty = location.Fields.SingleOrDefault(f => f.Name == "_mapPathDirty" &&
            !f.IsStatic && f.FieldType.MetadataType == MetadataType.Boolean);
        var inspect = rotation?.OpCode == OpCodes.Ldloc && rotation.Operand == chunk && dirty != null
            && body.IndexOf(rotation) > body.IndexOf(wall);
        if (!inspect) return;
        // A dirty map path can run live reloading and layout callbacks. Never
        // elide the normal calls when the path needs to be resolved.
        var loaded = new MethodDefinition("__StarDuo_MapDirty",
            MethodAttributes.Assembly | MethodAttributes.HideBySig, update.Module.TypeSystem.Boolean);
        location.Methods.Add(loaded);
        var getter = loaded.Body.GetILProcessor();
        getter.Emit(OpCodes.Ldarg_0);
        getter.Emit(OpCodes.Ldfld, dirty!);
        getter.Emit(OpCodes.Ret);
        var clear = new VariableDefinition(update.Module.TypeSystem.Boolean);
        update.Body.Variables.Add(clear);
        var il = update.Body.GetILProcessor();
        var native = il.Create(OpCodes.Ldloc, chunk);
        // Retain the existing entry label, including the non-hovering branch.
        entry.OpCode = OpCodes.Nop;
        entry.Operand = null;
        var anchor = entry.Next;
        void Add(Instruction i) => il.InsertBefore(anchor, i);
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldloc, chunk));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Ldloca, x));
        Add(il.Create(OpCodes.Ldloca, y));
        Add(il.Create(OpCodes.Ldarg_2));
        Add(il.Create(OpCodes.Call, loaded));
        Add(il.Create(OpCodes.Ldloca, clear));
        Add(il.Create(OpCodes.Call, update.Module.ImportReference(typeof(DebrisCapacity)
            .GetMethod(nameof(DebrisCapacity.TryGetRestingTile))!)));
        Add(il.Create(OpCodes.Brfalse, native));
        Add(il.Create(OpCodes.Ldc_I4_0));
        Add(il.Create(OpCodes.Stloc, removed));
        Add(il.Create(OpCodes.Ldloc, clear));
        Add(il.Create(OpCodes.Brtrue, rotation!));
        Add(il.Create(OpCodes.Br, wall));
        Add(native);
    }
}
