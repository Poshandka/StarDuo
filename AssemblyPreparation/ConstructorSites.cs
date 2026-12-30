using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

// Do not move a base call into DynamicMethod or make an uninitialized
// instance visible to a prefix.
internal static class ConstructorSites
{
    internal const string JunimoConstructor =
        "System.Void StardewValley.Characters.Junimo::.ctor(Microsoft.Xna.Framework.Vector2,System.Int32,System.Boolean)";

    // BETAS ShopOpened targets the three public Steam overloads. Dispatch
    // only on a normal return, after base initialization and stock setup.
    internal static readonly string[] ShopPostfixes =
    [
        "System.Void StardewValley.Menus.ShopMenu::.ctor(System.String,StardewValley.GameData.Shops.ShopData,StardewValley.GameData.Shops.ShopOwnerData,StardewValley.NPC,StardewValley.Menus.ShopMenu/OnPurchaseDelegate,System.Func`2<StardewValley.ISalable,System.Boolean>,System.Boolean)",
        "System.Void StardewValley.Menus.ShopMenu::.ctor(System.String,System.Collections.Generic.Dictionary`2<StardewValley.ISalable,StardewValley.ItemStockInformation>,System.Int32,System.String,StardewValley.Menus.ShopMenu/OnPurchaseDelegate,System.Func`2<StardewValley.ISalable,System.Boolean>,System.Boolean)",
        "System.Void StardewValley.Menus.ShopMenu::.ctor(System.String,System.Collections.Generic.List`1<StardewValley.ISalable>,System.Int32,System.String,StardewValley.Menus.ShopMenu/OnPurchaseDelegate,System.Func`2<StardewValley.ISalable,System.Boolean>,System.Boolean)",
    ];

    // Alternative Textures uses only postfixes here. Keep the exact Steam
    // overloads so no other constructor, prefix or transpiler gets enabled.
    internal static readonly string[] TexturePostfixes =
    [
        "System.Void StardewValley.Object::.ctor(System.String,System.Int32,System.Boolean,System.Int32,System.Int32)",
        "System.Void StardewValley.TerrainFeatures.GiantCrop::.ctor(System.String,Microsoft.Xna.Framework.Vector2)",
        "System.Void StardewValley.TerrainFeatures.Grass::.ctor()",
        "System.Void StardewValley.TerrainFeatures.Tree::.ctor(System.String)",
        "System.Void StardewValley.TerrainFeatures.Tree::.ctor(System.String,System.Int32,System.Boolean)",
        "System.Void StardewValley.TerrainFeatures.FruitTree::.ctor()",
        "System.Void StardewValley.TerrainFeatures.FruitTree::.ctor(System.String,System.Int32)",
        "System.Void StardewValley.TerrainFeatures.ResourceClump::.ctor(System.Int32,System.Int32,System.Int32,Microsoft.Xna.Framework.Vector2,System.Nullable`1<System.Int32>,System.String)",
        "System.Void StardewValley.TerrainFeatures.Bush::.ctor(Microsoft.Xna.Framework.Vector2,System.Int32,StardewValley.GameLocation,System.Int32)",
        "System.Void StardewValley.Characters.Child::.ctor(System.String,System.Boolean,System.Boolean,StardewValley.Farmer)",
        "System.Void StardewValley.FarmAnimal::.ctor(System.String,System.Int64,System.Int64)",
        "System.Void StardewValley.Characters.Horse::.ctor(System.Guid,System.Int32,System.Int32)",
        "System.Void StardewValley.Characters.Pet::.ctor(System.Int32,System.Int32,System.String,System.String)",
        "System.Void StardewValley.Monsters.Monster::.ctor(System.String,Microsoft.Xna.Framework.Vector2,System.Int32)",
        "System.Void StardewValley.Buildings.Building::.ctor(System.String,Microsoft.Xna.Framework.Vector2)"
    ];

    // World Atlas 1.2.1 only replaces the first position lookup. Give
    // that call its own patchable method, keeping base initialization and
    // the fallback-to-farm lookup in the real MapPage constructor.
    private static void PrepareMapLookup(ModuleDefinition module)
    {
        var page = module.GetType("StardewValley.Menus.MapPage");
        var ctor = page.Methods.Single(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 4);
        var lookup = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Previous?.OpCode == OpCodes.Ldloc_0 &&
            i.Operand is MethodReference { Name: "GetPositionData", DeclaringType.FullName: "StardewValley.WorldMaps.WorldMapManager" });
        var original = (MethodReference)lookup.Operand;
        if (original.HasThis || original.Parameters.Count != 2 ||
            original.Parameters[0].ParameterType.FullName != "StardewValley.GameLocation" ||
            original.Parameters[1].ParameterType.FullName != "Microsoft.Xna.Framework.Point")
            throw new InvalidOperationException("Unexpected world map lookup signature.");
        var method = new MethodDefinition("StarDuoMapPosition", MethodAttributes.Private | MethodAttributes.Static, original.ReturnType);
        page.Methods.Add(method);
        foreach (var arg in original.Parameters)
            method.Parameters.Add(new ParameterDefinition(arg.ParameterType));
        var il = method.Body.GetILProcessor();
        method.Body.InitLocals = true;
        method.Body.Variables.Add(new VariableDefinition(method.Parameters[1].ParameterType));
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stloc_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc_0);
        il.Emit(OpCodes.Call, original);
        il.Emit(OpCodes.Ret);
        lookup.Operand = method;
    }

    internal static void Prepare(ModuleDefinition module)
    {
        PrepareMapLookup(module);
        PrepareDialogueKey(module.GetType("StardewValley.Dialogue"));
        PrepareJunimoExit(module.GetType("StardewValley.Characters.Junimo").Methods
            .Single(m => m.FullName == JunimoConstructor));

        var monster = module.GetType("StardewValley.Monsters.Monster");
        var delegating = monster.Methods.Single(m => m.IsConstructor && m.FullName ==
            "System.Void StardewValley.Monsters.Monster::.ctor(System.String,Microsoft.Xna.Framework.Vector2)");
        var first = delegating.Body.Instructions[0];
        if (first.OpCode != OpCodes.Ldarg_0 || first.Next.OpCode != OpCodes.Ldarg_1 ||
            first.Next.Next.OpCode != OpCodes.Ldarg_2 || first.Next.Next.Next.Next.Operand is not MethodReference
            { Name: ".ctor", DeclaringType.FullName: "StardewValley.Monsters.Monster" })
            throw new InvalidOperationException("Unexpected monster constructor delegation.");
        var select = new MethodDefinition("StarDuoMonsterName", MethodAttributes.Private | MethodAttributes.Static,
            module.TypeSystem.String);
        monster.Methods.Add(select);
        CopyParameters(delegating, select);
        var il = select.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        il = delegating.Body.GetILProcessor();
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(first, il.Create(OpCodes.Call, select));
        il.InsertBefore(first, il.Create(OpCodes.Starg, delegating.Parameters[0]));

        var menu = module.GetType("StardewValley.Menus.ItemGrabMenu");
        var ctor = menu.Methods.Single(m => m.IsConstructor && m.Parameters.Count == 18 &&
            m.Parameters.Any(p => p.Name == "sourceItem" && p.ParameterType.FullName == "StardewValley.Item"));
        var init = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference
            { Name: ".ctor", DeclaringType.FullName: "StardewValley.Menus.MenuWithInventory" });
        var head = ctor.Body.Instructions.TakeWhile(i => i != init.Next).ToArray();
        if (ctor.Body.ExceptionHandlers.Any(e => head.Contains(e.TryStart) || head.Contains(e.HandlerStart)
                || head.Contains(e.FilterStart)) ||
            head.Any(i => i.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch
                || i.Operand is VariableDefinition || i.OpCode.Name.Contains("loc")) ||
            ctor.Body.Instructions.Skip(head.Length).Any(i =>
                (i.Operand is Instruction target && head.Contains(target)) ||
                (i.Operand is Instruction[] targets && targets.Any(head.Contains)) ||
                (i.OpCode == OpCodes.Stfld && i.Operand is FieldDefinition { IsInitOnly: true })))
            throw new InvalidOperationException("Unsafe ItemGrabMenu initialization boundary.");
        // The capacity prefix/finalizer must bracket the storage layout, while
        // MenuWithInventory initialization stays in the real constructor.
        var layout = new MethodDefinition("StarDuoStorageLayout", MethodAttributes.Private, module.TypeSystem.Void);
        menu.Methods.Add(layout);
        CopyParameters(ctor, layout);
        layout.Body = ctor.Body;
        ctor.Body = new MethodBody(ctor);
        il = ctor.Body.GetILProcessor();
        foreach (var instruction in head)
        {
            layout.Body.Instructions.RemoveAt(0);
            il.Append(instruction);
        }
        foreach (var instruction in layout.Body.Instructions)
            if (instruction.Operand is ParameterDefinition parameter)
                instruction.Operand = layout.Parameters[parameter.Index];
        PreparedEntry.EmitArguments(il, ctor);
        il.Emit(OpCodes.Call, layout);
        il.Emit(OpCodes.Ret);
    }

    // Serene Greenhouse patches the completed Junimo. Each color branch can
    // return independently. Route only normal returns to PreparedEntry's one
    // postfix dispatch, leaving the constructor and its exception paths intact.
    private static void PrepareJunimoExit(MethodDefinition ctor)
    {
        var body = ctor.Body;
        var exits = body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray();
        if (exits.Length == 0 || exits[^1] != body.Instructions.Last() ||
            body.ExceptionHandlers.Any(h => h.TryEnd == null || h.HandlerEnd == null ||
                h.TryEnd.Offset > exits[0].Offset || h.HandlerEnd.Offset > exits[0].Offset))
            throw new InvalidOperationException("Unexpected Junimo constructor exit layout.");

        body.SimplifyMacros();
        for (int i = 0; i < exits.Length - 1; i++)
        {
            exits[i].OpCode = OpCodes.Br;
            exits[i].Operand = exits[^1];
        }
        body.OptimizeMacros();
    }

    // Only the key is replaceable. Do not expose the uninitialized instance,
    // or allow arbitrary Harmony prefixes on constructors.
    private static void PrepareDialogueKey(TypeDefinition type)
    {
        var ctor = type.Methods.Single(v => v.IsConstructor && v.Parameters.Count == 3
            && v.Parameters[0].ParameterType.FullName == "StardewValley.NPC"
            && v.Parameters[1].Name == "translationKey" && v.Parameters[2].Name == "dialogueText");
        var store = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld
            && i.Operand is FieldReference { Name: "TranslationKey" });
        if (store.Previous.OpCode != OpCodes.Ldarg_2 || store.Previous.Previous.OpCode != OpCodes.Ldarg_0)
            throw new InvalidOperationException("Unexpected Dialogue key initialization.");
        var select = new MethodDefinition("StarDuoDialogueKey", MethodAttributes.Private | MethodAttributes.Static,
            type.Module.TypeSystem.String);
        type.Methods.Add(select);
        CopyParameters(ctor, select);
        var il = select.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ret);
        il = ctor.Body.GetILProcessor();
        var where = store.Previous.Previous;
        il.InsertBefore(where, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(where, il.Create(OpCodes.Ldarg_2));
        il.InsertBefore(where, il.Create(OpCodes.Ldarg_3));
        il.InsertBefore(where, il.Create(OpCodes.Call, select));
        il.InsertBefore(where, il.Create(OpCodes.Starg, ctor.Parameters[1]));
    }

    private static void CopyParameters(MethodDefinition from, MethodDefinition to)
    {
        foreach (var p in from.Parameters)
            to.Parameters.Add(new ParameterDefinition(p.Name, ParameterAttributes.None, p.ParameterType));
    }
}
