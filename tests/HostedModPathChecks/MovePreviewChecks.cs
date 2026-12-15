using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;
using Assembly = System.Reflection.Assembly;

internal static class MovePreviewChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // Exercise the emitted IL without shipping a game or Mod assembly.
        using var fixture = AssemblyDefinition.CreateAssembly(new("PreviewFixture", new Version(0, 7, 1, 0)), "PreviewFixture.dll", ModuleKind.Dll);
        var module = fixture.MainModule;
        TypeDefinition Type(string ns, string name, bool value = false)
        {
            var t = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Sealed,
                value ? module.ImportReference(typeof(ValueType)) : module.TypeSystem.Object);
            module.Types.Add(t);
            return t;
        }
        var vector = Type("Microsoft.Xna.Framework", "Vector2", true);
        vector.Fields.Add(new FieldDefinition("X", FieldAttributes.Public, module.TypeSystem.Int32));
        FieldDefinition Field(TypeDefinition t, string name)
        {
            var f = new FieldDefinition(name, FieldAttributes.Static | FieldAttributes.Public, vector);
            t.Fields.Add(f);
            return f;
        }
        var game = Type("StardewValley", "Game1");
        var cursor = Field(game, "currentCursorTile");
        var selection = Type("LetsMoveIt.SelectionUtils", "Selection");
        var result = Field(selection, "Result");
        var target = Field(selection, "Target");
        const MethodAttributes flags = MethodAttributes.Public | MethodAttributes.Static;
        var draw = new MethodDefinition("Draw", flags, module.TypeSystem.Void);
        selection.Methods.Add(draw);
        draw.Parameters.Add(new ParameterDefinition(Type("Microsoft.Xna.Framework.Graphics", "SpriteBatch")));
        var location = Type("StardewValley", "GameLocation");
        draw.Parameters.Add(new ParameterDefinition(location));
        draw.Parameters.Add(new ParameterDefinition(vector));
        var il = draw.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Stsfld, result);
        il.Emit(OpCodes.Ret);
        var read = new MethodDefinition("Read", flags, vector);
        selection.Methods.Add(read);
        il = read.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, target);
        il.Emit(OpCodes.Ret);
        var handler = new MethodDefinition("OnRenderedWorld", flags, module.TypeSystem.Void);
        Type("LetsMoveIt", "ModEntry").Methods.Add(handler);
        il = handler.Body.GetILProcessor();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldnull);
        var load = il.Create(OpCodes.Ldsfld, target);
        il.Append(load);
        il.Emit(OpCodes.Call, draw);
        il.Emit(OpCodes.Ret);

        var viewport = Type("xTile.Dimensions", "Rectangle", true);
        var bounds = new FieldDefinition("uiViewport", FieldAttributes.Public | FieldAttributes.Static, viewport);
        game.Fields.Add(bounds);
        var height = new MethodDefinition("get_Height", MethodAttributes.Public, module.TypeSystem.Int32);
        viewport.Methods.Add(height);
        il = height.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4, 920);
        il.Emit(OpCodes.Ret);
        var hint = new FieldDefinition("HintY", FieldAttributes.Public | FieldAttributes.Static, module.TypeSystem.Int32);
        selection.Fields.Add(hint);
        foreach (string evt in new[] { "RenderingHud", "ButtonPressed" })
        {
            var desktop = new MethodDefinition("On" + evt, flags, module.TypeSystem.Void);
            desktop.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            desktop.Parameters.Add(new ParameterDefinition(Type("StardewModdingAPI.Events", evt + "EventArgs")));
            handler.DeclaringType.Methods.Add(desktop);
            il = desktop.Body.GetILProcessor();
            if (evt == "RenderingHud")
            {
                il.Emit(OpCodes.Ldsflda, bounds);
                il.Emit(OpCodes.Call, height);
                il.Emit(OpCodes.Ldc_I4, 140);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stsfld, hint);
            }
            il.Emit(OpCodes.Ldsfld, cursor);
            il.Emit(OpCodes.Stsfld, result);
            il.Emit(OpCodes.Ret);
        }

        const string id = "Exblosis.LetsMoveIt";
        check(!HostedMovePreview.Prepare(id, module), "require the cursor source");
        load.Operand = cursor;
        check(!HostedMovePreview.Prepare("Another.Mod", module), "require the right plugin");
        check(!HostedMovePreview.Prepare(id, module) && !selection.Fields.Any(f => f.Name == "StarDuoPreviewTile"),
            "unknown placement implementation leaves the whole adapter untouched");
        // Model Furniture.GetAdditionalFurniturePlacementStatus writing the
        // proposed tile to its receiver, even for a preview with no drop.
        var mask = Type("StardewValley", "CollisionMask");
        mask.BaseType = module.ImportReference(typeof(Enum));
        mask.Fields.Add(new FieldDefinition("value__", FieldAttributes.Public | FieldAttributes.SpecialName |
            FieldAttributes.RTSpecialName, module.TypeSystem.Int32));
        var item = Type("StardewValley", "Item");
        item.IsSealed = false;
        var seat = Type("StardewValley.Objects", "Furniture");
        seat.BaseType = item;
        var clone = new FieldDefinition("Copy", FieldAttributes.Public, item);
        var tile = new FieldDefinition("Origin", FieldAttributes.Public, vector);
        item.Fields.Add(clone);
        item.Fields.Add(tile);
        var copy = new MethodDefinition("getOne", MethodAttributes.Public, item);
        item.Methods.Add(copy);
        il = copy.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, clone);
        il.Emit(OpCodes.Ret);
        var valid = new MethodDefinition("canBePlacedHere", MethodAttributes.Public, module.TypeSystem.Boolean);
        item.Methods.Add(valid);
        foreach (var p in new TypeReference[] {location, vector, mask, module.TypeSystem.Boolean})
            valid.Parameters.Add(new ParameterDefinition(p));
        il = valid.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Stfld, tile);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        var token = Type("LetsMoveIt.TargetData", "Target");
        var get = new MethodDefinition("CopySObject", flags, item);
        get.Parameters.Add(new ParameterDefinition(item));
        token.Methods.Add(get);
        il = get.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, copy);
        il.Emit(OpCodes.Ret);
        // Reproduce the two distinct operations in 0.7.1's CopySObject:
        // place a new machine, then attempt to feed it the original's output.
        var machine = Type("StardewValley", "Object");
        var output = new FieldDefinition("heldObject", FieldAttributes.Public, machine);
        machine.Fields.Add(output);
        var objects = new FieldDefinition("objects", FieldAttributes.Public, module.TypeSystem.Object);
        location.Fields.Add(objects);
        var getOutput = new MethodDefinition("get_Value", MethodAttributes.Public, machine);
        machine.Methods.Add(getOutput);
        il = getOutput.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        MethodDefinition Counter(string name)
        {
            var counter = new FieldDefinition(name + "Count", FieldAttributes.Public, module.TypeSystem.Int32);
            machine.Fields.Add(counter);
            var method = new MethodDefinition(name, MethodAttributes.Public, module.TypeSystem.Void);
            machine.Methods.Add(method);
            var op = method.Body.GetILProcessor();
            op.Emit(OpCodes.Ldarg_0);
            op.Emit(OpCodes.Dup);
            op.Emit(OpCodes.Ldfld, counter);
            op.Emit(OpCodes.Ldc_I4_1);
            op.Emit(OpCodes.Add);
            op.Emit(OpCodes.Stfld, counter);
            op.Emit(OpCodes.Ret);
            return method;
        }
        var copyItem = new MethodDefinition("CopySObject", MethodAttributes.Public, module.TypeSystem.Void);
        token.Methods.Add(copyItem);
        foreach (var type in new[] { machine, location, vector }) copyItem.Parameters.Add(new ParameterDefinition(type));
        il = copyItem.Body.GetILProcessor();
        var finish = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, Counter("placementAction"));
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, output);
        il.Emit(OpCodes.Callvirt, getOutput);
        il.Emit(OpCodes.Brfalse_S, finish);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldfld, objects);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, Counter("performObjectDropInAction"));
        il.Append(finish);

        var body = new FieldDefinition("Body", FieldAttributes.Public, seat);
        token.Fields.Add(body);
        var test = new MethodDefinition("IsTileOccupied", MethodAttributes.Public, module.TypeSystem.Boolean);
        token.Methods.Add(test);
        test.Parameters.Add(new ParameterDefinition(location));
        test.Parameters.Add(new ParameterDefinition(vector));
        var live = new VariableDefinition(seat);
        test.Body.Variables.Add(live);
        il = test.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, body);
        il.Emit(OpCodes.Stloc_S, live);
        il.Emit(OpCodes.Ldloc_S, live);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldc_I4, 255);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Callvirt, valid);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        check(HostedMovePreview.Prepare(id, module) && !HostedMovePreview.Prepare(id, module), "hook exactly once");
        using var stream = new MemoryStream();
        fixture.Write(stream);
        var runtime = Assembly.Load(stream.ToArray());
        var installed = runtime.GetType(selection.FullName, true)!;
        var hook = installed.GetField("StarDuoPreviewTile")!;
        var frame = runtime.GetType(handler.DeclaringType.FullName, true)!.GetMethod(handler.Name)!;
        var hardware = runtime.GetType(game.FullName, true)!.GetField(cursor.Name)!;
        object Tile(int x)
        {
            var v = Activator.CreateInstance(hardware.FieldType)!;
            v.GetType().GetField("X")!.SetValue(v, x);
            return v;
        }
        var mouse = Tile(51);
        var finger = Tile(63);
        object Instance(TypeDefinition type) => System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            runtime.GetType(type.FullName, true)!);
        var picked = Instance(token);
        var originalMachine = Instance(machine);
        var product = Instance(machine);
        var held = originalMachine.GetType().GetField(output.Name)!;
        held.SetValue(originalMachine, product);
        var skip = installed.GetField("StarDuoSkipFeed")!;
        int Count(string action) => (int)originalMachine.GetType().GetField(action + "Count")!.GetValue(originalMachine)!;
        void Place(Predicate<object>? filter)
        {
            skip.SetValue(null, filter);
            picked.GetType().GetMethod(copyItem.Name, new[] {originalMachine.GetType(),
                Instance(location).GetType(), mouse.GetType()})!.Invoke(picked, new[] {originalMachine, Instance(location), mouse});
        }
        Place(null);
        Place(_ => false);
        check(Count("placementAction") == 2 && Count("performObjectDropInAction") == 2,
            "unhosted and ordinary copies retain their post-placement behaviour");
        Place(obj => ReferenceEquals(obj, originalMachine));
        check(Count("placementAction") == 3 && Count("performObjectDropInAction") == 2 &&
              ReferenceEquals(held.GetValue(originalMachine), product),
            "a paid machine is placed once without feeding or changing the original output");

        var hud = frame.DeclaringType!.GetMethod("OnRenderingHud")!;
        var position = installed.GetField(hint.Name)!;
        var inset = installed.GetField("StarDuoHintInset")!;
        hud.Invoke(null, new object?[] {null, null});
        check((int)position.GetValue(null)! == 780, "unhosted hint retains desktop offset");
        inset.SetValue(null, new Func<int>(() => 207));
        hud.Invoke(null, new object?[] {null, null});
        check((int)position.GetValue(null)! == 713, "only the shortcut hint accounts for the raised toolbar");
        var chair = Instance(seat);
        var preview = Instance(seat);
        var pos = chair.GetType().GetField(tile.Name)!;
        picked.GetType().GetField(body.Name)!.SetValue(picked, chair);
        pos.SetValue(chair, mouse);
        bool Occupied(object? candidate)
        {
            chair.GetType().GetField(clone.Name)!.SetValue(chair, candidate);
            return (bool)picked.GetType().GetMethod(test.Name)!.Invoke(picked, new object?[] {null, finger})!;
        }
        check(!Occupied(preview) && finger.Equals(pos.GetValue(preview)) && mouse.Equals(pos.GetValue(chair)),
            "only the detached chair sees placement changes");
        check(Occupied(chair) && Occupied(null) && Occupied(Instance(item)) && mouse.Equals(pos.GetValue(chair)),
            "bad furniture copies are blocked before they can move the source");
        hardware.SetValue(null, mouse);
        installed.GetField(target.Name)!.SetValue(null, finger);
        var last = installed.GetField(result.Name)!;
        frame.Invoke(null, null);
        check(mouse.Equals(last.GetValue(null)), "no adapter uses native cursor");
        hook.SetValue(null, installed.GetMethod(read.Name)!.CreateDelegate(hook.FieldType));
        frame.Invoke(null, null);
        check(finger.Equals(last.GetValue(null)) && mouse.Equals(hardware.GetValue(null)), "only selection sees the preview");
        var buttons = frame.DeclaringType!.GetMethod("OnButtonPressed")!;
        buttons.Invoke(null, new object?[] { null, null });
        position.SetValue(null, 0);
        hud.Invoke(null, new object?[] { null, null });
        check((int)position.GetValue(null)! == 0, "adjusted keyboard hint still hidden for touch");
        check(finger.Equals(last.GetValue(null)), "keyboard shortcuts and hints suspended while selected");
        hook.SetValue(null, null);
        buttons.Invoke(null, new object?[] { null, null });
        check(mouse.Equals(last.GetValue(null)), "keyboard restored immediately on release");
        last.SetValue(null, finger);
        frame.Invoke(null, null);
        check(mouse.Equals(last.GetValue(null)), "native cursor on disconnect");
    }
}
