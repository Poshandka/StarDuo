using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Framework.ModLoading;

// Exercise the emitted instructions without including a third-party Mod in the tests.
internal static class ColdWaterChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string name = "STARDUO_SYNC_WATER_MASK";
        string? saved = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, "1");
            Exercise(check, patch: false);
            Environment.SetEnvironmentVariable(name, null);
            Exercise(check, patch: false, drift: true);
            Exercise(check, patch: true);
        }
        finally { Environment.SetEnvironmentVariable(name, saved); }
    }

    private static void Exercise(Action<bool, string> check, bool patch, bool drift = false)
    {
        using var module = ModuleDefinition.CreateModule($"ColdWater{patch}{drift}", ModuleKind.Dll);
        var types = module.TypeSystem;
        TypeDefinition Class(string name)
        {
            var t = new TypeDefinition("DynamicShader.Core.Rendering.Water", name, TypeAttributes.Public, types.Object);
            module.Types.Add(t);
            return t;
        }
        static FieldDefinition Field(TypeDefinition t, string name, TypeReference type)
        {
            var f = new FieldDefinition(name, FieldAttributes.Public, type);
            t.Fields.Add(f);
            return f;
        }
        MethodDefinition Method(TypeDefinition t, string name, TypeReference result, int arguments = 0)
        {
            var m = new MethodDefinition(name, MethodAttributes.Public, result);
            for (int i = 0; i < arguments; i++) m.Parameters.Add(new ParameterDefinition(types.Boolean));
            t.Methods.Add(m);
            return m;
        }
        var builder = Class("WaterMaskBuilder");
        Field(builder, "_cancelled", new RequiredModifierType(module.ImportReference(typeof(IsVolatile)), types.Boolean));
        var ran = Field(builder, "Ran", types.Boolean);
        var run = Method(builder, "Run", types.Void, 1);
        var il = run.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stfld, ran);
        il.Emit(OpCodes.Ret);

        var window = Class("WaterMaskWindow");
        Field(window, "_prepared", types.Boolean);
        Field(window, "_backgroundFaulted", types.Boolean);
        Field(window, "_texture", types.Object);
        Field(window, "_shoreDistanceTexture", types.Object);
        var task = Field(window, "_activeTask", types.Object);
        var result = Field(window, "Result", types.Boolean);
        var visible = Method(window, "get_HasVisibleWater", types.Boolean);
        il = visible.Body.GetILProcessor();
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        var wait = Method(window, "<Ensure>g__Waiting|90_1", types.Boolean);
        il = wait.Body.GetILProcessor();
        var yes = il.Create(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, visible);
        il.Emit(OpCodes.Brtrue_S, yes);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(yes);
        il.Emit(OpCodes.Ret);

        var collect = Method(window, drift ? "Unrecognized" : "CollectInputs", types.Void);
        collect.Body.GetILProcessor().Emit(OpCodes.Ret);
        var start = Method(window, "StartBuild", types.Void, 7);
        il = start.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, collect);
        var store = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse_S, store);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Call, module.ImportReference(typeof(Task).GetMethod(nameof(Task.Run), [typeof(Action)])!));
        il.Emit(OpCodes.Pop);
        il.Append(store);
        il.Emit(OpCodes.Ldarg_S, start.Parameters[6]);
        il.Emit(OpCodes.Stfld, result);
        il.Emit(OpCodes.Ret);
        var ensure = Method(window, "Ensure", types.Boolean, 7);
        ensure.Body.InitLocals = true;
        var locals = ensure.Body.Variables;
        for (int i = 0; i < 14; i++) locals.Add(new VariableDefinition(types.Boolean));
        il = ensure.Body.GetILProcessor();
        int arg = 0;
        foreach (int index in new[] { 4, 11, 13 })
        {
            il.Emit(OpCodes.Ldarg_S, ensure.Parameters[arg++]);
            il.Emit(OpCodes.Stloc_S, locals[index]);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, task);
        il.Emit(OpCodes.Pop);
        var end = il.Create(OpCodes.Ldarg_0);
        foreach (bool retry in new[] { false, true })
        {
            il.Emit(OpCodes.Ldarg_0);
            for (int i = 0; i < 6; i++) il.Emit(OpCodes.Ldc_I4_0);
            if (retry) il.Emit(OpCodes.Ldc_I4_0);
            else il.Emit(OpCodes.Ldloc_S, locals[13]);
            il.Emit(OpCodes.Call, start);
            if (retry) break;
            il.Emit(OpCodes.Ldarg_S, ensure.Parameters[3]);
            il.Emit(OpCodes.Brfalse_S, end);
        }
        il.Append(end);
        il.Emit(OpCodes.Ldfld, result);
        il.Emit(OpCodes.Ret);

        void Apply() => LightingKernelCompatibility.Apply(module, typeof(HostedLightingKernels));
        Apply();
        var lengths = module.Types.SelectMany(t => t.Methods).Select(m => m.Body.Instructions.Count).ToArray();
        Apply();
        check(lengths.SequenceEqual(module.Types.SelectMany(t => t.Methods).Select(m => m.Body.Instructions.Count)),
              "water patch is idempotent");
        using var stream = new MemoryStream();
        module.Write(stream);
        var asm = System.Reflection.Assembly.Load(stream.ToArray());
        var type = asm.GetType(window.FullName, true)!;
        var target = RuntimeHelpers.GetUninitializedObject(type);
        void Set(string field, object? value) => type.GetField(field)!.SetValue(target, value);
        var invoke = type.GetMethod(ensure.Name)!;
        for (int bits = 0; bits < 128; bits++)
        {
            bool Flag(int bit) => (bits & (1 << bit)) != 0;
            Set("_prepared", Flag(3));
            Set("_texture", Flag(4) ? new object() : null);
            Set("_shoreDistanceTexture", Flag(5) ? new object() : null);
            Set("_backgroundFaulted", Flag(6));
            bool actual = (bool)invoke.Invoke(target, [Flag(0), Flag(1), Flag(2), false, false, false, false])!;
            // Bit 2 is the existing refresh decision. Only bit 0 alone is a new cold build.
            check(actual == (Flag(2) || patch && bits == 1), $"water policy {patch}/{drift}/{bits}");
        }
        Set("_prepared", false);
        Set("_texture", null);
        Set("_shoreDistanceTexture", null);
        Set("_backgroundFaulted", false);
        check(!(bool)invoke.Invoke(target, [true, false, false, true, false, false, false])!, "synchronous water retry");
        check((bool)type.GetMethod(wait.Name)!.Invoke(target, null)! == !patch, "pending cold output");
        Set("_prepared", true);
        check((bool)type.GetMethod(wait.Name)!.Invoke(target, null)!, "prepared output retained");
        var worker = asm.GetType(builder.FullName, true)!;
        var instance = RuntimeHelpers.GetUninitializedObject(worker);
        foreach (bool cancel in new[] { true, false })
        {
            worker.GetField("_cancelled")!.SetValue(instance, cancel);
            worker.GetMethod(run.Name)!.Invoke(instance, [false]);
            check((bool)worker.GetField(ran.Name)!.GetValue(instance)! == !(patch && cancel), "worker cancellation");
        }
    }
}
