using System.Reflection;
using System.Reflection.Emit;
using StarDuo.ModRuntime;

internal static class TranspiledLoopChecks
{
    private delegate int Increment(ref int item);

    internal static void Run(Action<bool, string> check)
    {
        // Exercise the actual IL on the desktop without pretending to run iOS.
        var guard = typeof(TranspiledLoops).GetMethod("EmitGuard", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<ILGenerator>>();
        DynamicMethod Method(Type result, params Type[] args)
        {
            var dm = new DynamicMethod("OtherMod_Patch7", result, args);
            guard(dm.GetILGenerator());
            return dm;
        }

        var noArgs = Method(typeof(int));
        var il = noArgs.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, 42);
        il.Emit(OpCodes.Ret);
        check(noArgs.CreateDelegate<Func<int>>()() == 42, "guard does not require this or any parameter");

        var number = Method(typeof(double), typeof(double));
        il = number.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ret);
        var echo = number.CreateDelegate<Func<double, double>>();
        check(double.IsNaN(echo(double.NaN)) && echo(0) == 0, "guard is independent of the first argument");

        var increment = Method(typeof(int), typeof(int).MakeByRefType());
        il = increment.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldind_I4);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldind_I4);
        il.Emit(OpCodes.Ret);
        int value = 41;
        check(increment.CreateDelegate<Increment>()(ref value) == 42 && value == 42, "byref update exactly once");

        var throwing = Method(typeof(void), typeof(Exception));
        il = throwing.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Throw);
        var expected = new NullReferenceException("from mod");
        Exception? actual = null;
        try { throwing.CreateDelegate<Action<Exception>>()(expected); }
        catch (Exception ex) { actual = ex; }
        check(ReferenceEquals(actual, expected), "mod exceptions propagate beyond guard");
    }
}
