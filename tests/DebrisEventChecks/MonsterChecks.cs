#if CHECK_DEBRIS_PATHS
using System.Reflection;
using System.Runtime.CompilerServices;
using Netcode;
using StardewValley.Monsters;
using Shot = StardewValley.Monsters.DinoMonster.BreathProjectile;

internal static class MonsterChecks
{
    private const BindingFlags Instance = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run(bool baseline)
    {
        var type = typeof(DinoMonster);
        var method = type.GetMethod("ShouldMonsterBeRemoved", Instance)!;
        var dispatch = method.CreateDelegate<Func<DinoMonster, bool>>();
        var original = dispatch;
        FieldInfo? slot = null;
        if (!baseline)
        {
            var mapping = method.CustomAttributes.Single(a =>
                a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute").ConstructorArguments;
            var body = type.GetMethod((string)mapping[0].Value!, Instance)!;
            slot = type.GetField((string)mapping[1].Value!, BindingFlags.NonPublic | BindingFlags.Static)!;
            var fast = type.GetMethod("__StarDuo_CheckBreath", Instance);
            if (!body.Name.StartsWith("__StarDuo_Original_", StringComparison.Ordinal) ||
                !slot.Name.StartsWith("__StarDuo_Detour_", StringComparison.Ordinal) || slot.GetValue(null) != null ||
                fast == null || method.GetMethodBody()!.GetILAsByteArray()!.AsSpan()
                    .IndexOf(BitConverter.GetBytes(fast.MetadataToken)) < 0)
                throw new Exception("Missing or inactive unhooked DinoMonster scan.");
            original = body.CreateDelegate<Func<DinoMonster, bool>>();
        }

        // Avoid initializing a game location or graphics. Use the game's real array, refs and fields.
        var monster = (DinoMonster)RuntimeHelpers.GetUninitializedObject(type);
        var health = new NetIntDelta();
        typeof(Monster).GetField("health", Instance)!.SetValue(monster, health);
        var shots = new NetObjectArray<Shot>(15);
        type.GetField("projectiles", Instance)!.SetValue(monster, shots);
        for (int i = 0; i < shots.Count; i++) shots[i] = new Shot();

        bool? Result(Func<DinoMonster, bool> check)
        {
            try { return check(monster); }
            catch (NullReferenceException) { return null; }
        }
        int cases = 0;
        void Compare(bool? expected, string scenario)
        {
            var before = Result(original);
            var after = Result(dispatch);
            if (before != expected || after != before)
                throw new Exception($"DinoMonster {scenario}: expected={expected}, original={before}, entry={after} (blank=NRE).");
            cases++;
        }

        foreach (int hp in new[] { 1, 0, -1 })
        {
            health.Value = hp;
            Compare(hp <= 0, $"health {hp}");
            for (int i = 0; i < shots.Count; i++)
            {
                shots[i].active.Value = true;
                Compare(false, $"active {i} at {hp}");
                shots[i].active.Value = false;
                Compare(hp <= 0, $"expired {i} at {hp}");
            }
        }
        shots[0].active.Value = true;
        shots[1] = null!;
        Compare(false, "active before null");
        shots[0].active.Value = false;
        shots[2].active.Value = true;
        Compare(null, "null before active");
        shots[1] = new Shot();
        Compare(false, "live replacement");
        shots[2].active.Value = false;
        Compare(true, "recovered after exception");

        if (slot != null)
        {
            int calls = 0;
            Func<DinoMonster, bool> hook = m => { calls++; return !original(m); };
            try
            {
                slot.SetValue(null, hook.Method.CreateDelegate(slot.FieldType, hook.Target));
                if (dispatch(monster) || calls != 1) throw new Exception("DinoMonster detour bypassed.");
                shots[0].active.Value = true;
                if (!dispatch(monster) || calls != 2) throw new Exception("Active breath bypassed detour.");
            }
            finally { slot.SetValue(null, null); }
            Compare(false, "detour removed");
            shots[0].active.Value = false;
            Compare(true, "unhooked idle scan");

            // Base patches must still be able to keep a dead monster. An active
            // projectile must short-circuit before that patch is consulted.
            var parent = typeof(Monster).GetMethod(method.Name, Instance)!;
            string name = (string)parent.CustomAttributes.Single(a =>
                a.AttributeType.FullName == "StarDuo.ModRuntime.OriginalBodyAttribute").ConstructorArguments[1].Value!;
            var parentSlot = typeof(Monster).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!;
            if (parentSlot.GetValue(null) != null) throw new Exception("Expected an empty base detour slot.");
            int baseCalls = 0;
            Func<Monster, bool> baseHook = m => { baseCalls++; return false; };
            try
            {
                parentSlot.SetValue(null, baseHook.Method.CreateDelegate(parentSlot.FieldType, baseHook.Target));
                Compare(false, "base detour");
                if (baseCalls != 2) throw new Exception("Missing base detour.");
                shots[14].active.Value = true;
                Compare(false, "early return before base detour");
                if (baseCalls != 2) throw new Exception("Unexpected base detour during active breath.");
            }
            finally
            {
                parentSlot.SetValue(null, null);
                shots[14].active.Value = false;
            }
            Compare(true, "base detour removed");
        }
        Console.WriteLine($"DinoMonster checks: {cases} passed, baseline={baseline}, detour={slot != null}.");

        if (Environment.GetEnvironmentVariable("STARDUO_BENCH_MONSTERS") != "1") return;
        void Measure(string label, Func<DinoMonster, bool> check)
        {
            const int count = 100_000;
            for (int i = 0; i < 2048; i++) check(monster);
            int removed = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) if (check(monster)) removed++;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            if (removed != count) throw new Exception("DinoMonster idle scan changed during benchmark.");
            Console.WriteLine($"DinoMonster {label}: {bytes / (double)count:F2} allocated bytes/call ({count} calls).");
        }
        Measure("original", original);
        if (!baseline) Measure("unhooked", dispatch);
    }
}
#endif
