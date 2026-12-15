using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Network;

// Pass the directory containing the prepared game first, then its dependency
// directories. Use --baseline with the original game or a build before 223.
bool baseline = args.Contains("--baseline");
var folders = args.Where(s => s != "--baseline").Select(Path.GetFullPath).ToArray();
if (folders.Length == 0) throw new ArgumentException("Supply a local game assembly directory.");
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    foreach (string folder in folders)
    {
        string file = Path.Combine(folder, name.Name + ".dll");
        if (File.Exists(file)) return context.LoadFromAssemblyPath(file);
    }
    return null;
};
Checks.Run(baseline);
#if CHECK_DEBRIS_PATHS
MonsterChecks.Run(baseline);
if (!baseline)
{
    try { PathChecks.Run(); }
    catch (Exception e)
    {
        Console.Error.WriteLine(e);
        Environment.ExitCode = 1;
    }
}
#endif

internal static class Checks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private sealed class CustomQueue : List<AbstractNetEvent1<bool>.EventRecording>, ICollection
    {
        int ICollection.Count => throw new InvalidOperationException("A custom list was polled through ICollection.");
    }

    internal static void Run(bool baseline)
    {
        var chunk = new Chunk();
        var root = new NetRoot<Chunk>(chunk);
        var position = chunk.position;
        var field = typeof(NetPosition).BaseType!;
        var events = (NetEvent1Field<bool, NetBool>)field.GetField("pauseEvent", Fields)!.GetValue(position)!;
        // Some offline NetFields are detached. Give the private test event a real
        // clock so a future packet cannot be treated as immediately available.
        if (events.Root == null)
            typeof(AbstractNetSerializable).GetProperty("Root")!.SetValue(events, root);
        var queueField = typeof(AbstractNetEvent1<bool>).GetField("incomingEvents", Fields)!;
        var incoming = (IList)queueField.GetValue(events)!;
        var idle = field.GetMethod("__StarDuo_IdlePosition", Fields)?.CreateDelegate<Func<NetPosition, bool>>();
        if (!baseline && idle == null) throw new Exception("Prepared position guard is missing.");
        void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }
        void ExpectIdle(bool expected)
        {
            if (idle != null) Check(idle(position) == expected, "Incorrect position-read guard");
        }
        void Queue(bool value, uint tick) => incoming.Add(new AbstractNetEvent1<bool>.EventRecording(value, tick));

        List<bool> seen = [];
        bool reenter = false;
        events.onEvent += value =>
        {
            seen.Add(value);
            if (reenter && value) { reenter = false; events.Fire(false); }
        };
        ExpectIdle(true);
        events.Poll();
        Check(seen.Count == 0, "Empty poll dispatched a callback");
        uint next = root.Clock.GetLocalTick() + 1;
        Queue(true, next);
        ExpectIdle(false);
        events.Poll();
        Check(seen.Count == 0 && incoming.Count == 1, "Future event dispatched early");
        root.TickTree();
        events.Poll();
        Check(seen.SequenceEqual([true]) && position.Paused, "Due pause was lost");
        ExpectIdle(false);
        Queue(false, 0);
        ExpectIdle(false);
        Check(!position.Paused && seen.SequenceEqual([true, false]), "Live getter did not deliver resume");
        ExpectIdle(true);
        seen.Clear();
        Queue(true, 0);
        Queue(false, 0);
        events.Poll();
        events.Poll();
        Check(seen.SequenceEqual([true, false]), "Events were reordered or redelivered");
        seen.Clear();
        reenter = true;
        events.Fire(true);
        Check(seen.SequenceEqual([true, false]) && incoming.Count == 0, "Reentrant event was lost");
        ExpectIdle(true);
        // A Mod may supply a subclass with different interface semantics.
        // The original loop reads its List<T> members and must stay in charge.
        seen.Clear();
        var custom = new CustomQueue();
        queueField.SetValue(events, custom);
        try
        {
            events.Poll();
            custom.Add(new(true, 0));
            custom.Add(new(false, 0));
            events.Poll();
            Check(seen.SequenceEqual([true, false]) && custom.Count == 0, "Lost an event on a custom queue");
        }
        finally { queueField.SetValue(events, incoming); }
        seen.Clear();
        ExpectIdle(true);
        // Drive the actual coordinate accessor. A due callback can change the
        // coordinate synchronously, even on the first read of a stationary drop.
        Game1.netWorldState ??= new NetRoot<NetWorldState>(new NetWorldState());
        var world = Game1.netWorldState.Value;
        var originalMode = Game1.multiplayerMode;
        bool originalPause = world.IsPaused;
        var initialPoint = new Vector2(7, 19);
        var changedPoint = new Vector2(31, 47);
        void MoveOnPause(bool paused) { if (paused) position.Field.Set(changedPoint); }
        events.onEvent += MoveOnPause;
        try
        {
            foreach (byte mode in new byte[] { 0, 1, 2 })
            {
                Game1.multiplayerMode = mode;
                world.IsPaused = false;
                position.Field.Set(initialPoint);
                Check(position.Get() == initialPoint, "Idle position was stale");
                seen.Clear();
                Queue(true, root.Clock.GetLocalTick() + 1);
                Check(position.Get() == initialPoint && incoming.Count == 1 && seen.Count == 0, "Future pause was consumed early");
                root.TickTree();
                Check(position.Get() == changedPoint && seen.SequenceEqual([true]), "Position read missed a pause callback's movement");
                world.IsPaused = true;
                Queue(false, 0);
                Check(position.Get() == changedPoint && seen.SequenceEqual([true, false]) && incoming.Count == 0,
                    "Host pause prevented delivery of a queued resume");
            }
        }
        finally
        {
            events.onEvent -= MoveOnPause;
            Game1.multiplayerMode = originalMode;
            world.IsPaused = originalPause;
        }
        Console.WriteLine($"Passed native event order, future delivery, pause/resume and reentrancy. Position guard present: {idle != null}.");
    }
}
