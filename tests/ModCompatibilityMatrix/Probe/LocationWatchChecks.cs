using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Use the live SMAPI implementation without subscribing an extra tracker
    // to the player's map or inserting any new objects into the test save.
    private void CheckLocationWatchers()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Type TrackerType(string name) => typeof(IModHelper).Assembly.GetType(
            "StardewModdingAPI.Framework.StateTracking." + name, throwOnError: true)!;
        object Value(object owner, string field) => owner.GetType().GetProperty(field, flags)!.GetValue(owner)!;

        var room = new GameLocation();
        using var tracker = (IDisposable)Activator.CreateInstance(TrackerType("LocationTracker"), room)!;
        var snapshot = Activator.CreateInstance(TrackerType("Snapshots.LocationSnapshot"), room)!;
        bool Changed(string field) => (bool)Value(Value(snapshot, field), "IsChanged");
        bool Quiet() => (bool)Value(tracker, "HostedQuiet");
        int ChestDiffs() => ((IDictionary)Value(snapshot, "ChestItems")).Count;
        void Tick()
        {
            tracker.GetType().GetMethod("Update")!.Invoke(tracker, null);
            snapshot.GetType().GetMethod("Update")!.Invoke(snapshot, new object[] { tracker });
            tracker.GetType().GetMethod("Reset")!.Invoke(tracker, null);
        }

        Tick(); Tick(); Tick();
        Require(Quiet() && !Changed("Objects"), "initial empty snapshot");
        var tile = new Vector2(5, 2);
        room.objects.Add(tile, ItemRegistry.Create<StardewValley.Object>("(O)388", 3));
        Require(!Quiet(), "object addition must wake the tracker");
        Tick();
        Require(Changed("Objects") && Quiet(), "new object diff");
        Tick();
        Require(!Changed("Objects"), "clear previous addition");
        Tick();
        Require(!Changed("Objects"), "no duplicate addition");
        room.objects.Remove(tile);
        Require(!Quiet(), "object removal must wake the tracker");
        Tick();
        Require(Changed("Objects"), "object removal diff");
        Tick(); Tick();
        Require(Quiet() && !Changed("Objects"), "clear previous removal");

        var chest = new Chest(true);
        var wood = ItemRegistry.Create("(O)388", 17);
        chest.Items.Add(wood);
        room.objects.Add(tile, chest);
        Tick(); Tick(); Tick();
        Require(!Quiet(), "keep polling chests");
        wood.Stack = 14;
        Tick();
        Require(ChestDiffs() == 1, "in-place chest stack change");
        Tick();
        Require(ChestDiffs() == 0, "clear previous chest diff");
        room.objects.Remove(tile);
        Tick();
        Require(Changed("Objects"), "chest removal");
        Tick(); Tick();
        Require(Quiet() && !Changed("Objects"), "quiet after removing the last chest");

        var debris = new Debris();
        room.debris.Add(debris);
        Require(!Quiet(), "debris must wake the tracker");
        Tick();
        Require(Changed("Debris"), "debris addition");
        Tick();
        Require(!Changed("Debris"), "clear previous debris diff");
        room.debris.Remove(debris);
        Tick();
        Require(Changed("Debris"), "debris removal");
        Tick(); Tick();
        Require(Quiet() && !Changed("Debris"), "quiet after debris");
        room.objects.Add(tile, chest);
        room.objects.Remove(tile);
        Tick();
        Require(Changed("Objects"), "same-tick addition and removal");
        Log("Location watchers passed");
    }
}
