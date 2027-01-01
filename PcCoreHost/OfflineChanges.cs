#if PRECOMPILED_PC_CORE && STARDUO_NATIVE_UI && !MACOS_PC_CORE && !WINDOWS_DESKTOP
using System.Reflection;
using Netcode;
using StardewValley;
using StardewValley.TerrainFeatures;

// No full MarkClean: it would also reset dirty flags on live children.
// Only inspect the game's own location dictionaries after a completed save.
internal static class OfflineChanges
{
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly FieldInfo? Elements = typeof(NetCollection<ResourceClump>).GetField("elements", Fields);
    private static readonly bool Disabled = Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_LOCATION_CHANGES") == "1";

    internal static int AfterSave()
    {
        if (Disabled || Game1.gameMode != 3 || !Game1.IsOnMainThread() || Game1.multiplayerMode != Game1.singlePlayer ||
            Game1.IsMultiplayer || Game1.server != null || Game1.client != null ||
            GameRunner.instance?.gameInstances.Count != 1 || SaveGame.IsProcessing || Game1.currentLoader != null) return 0;
        int total = 0;
        try
        {
            Utility.ForEachLocation(location =>
            {
                total += Prune(location.netObjects);
                total += Prune(location.terrainFeatures);
                if (Elements?.GetValue(location.resourceClumps) is NetGuidDictionary<ResourceClump,NetRef<ResourceClump>> clumps)
                    total += Prune(clumps);
                return true;
            }, true, true);
        }
        catch (Exception ex) { Console.WriteLine("Skipping offline changes: " + ex.GetType().Name); }
        return total;
    }

    private static class Layout<T>
    {
        internal static readonly FieldInfo? Changes = typeof(T).GetField("outgoingChanges", Fields);
        internal static readonly FieldInfo? Incoming = typeof(T).GetField("incomingChanges", Fields);
        internal static readonly FieldInfo? Live = typeof(T).GetField("dict", Fields);
    }

    private static int Prune<TKey,TValue,TField,TSerial,TSelf>(NetDictionary<TKey,TValue,TField,TSerial,TSelf> map)
        where TKey : notnull
        where TField : class, INetObject<INetSerializable>, new()
        where TSerial : IDictionary<TKey,TValue>, new()
        where TSelf : NetDictionary<TKey,TValue,TField,TSerial,TSelf>
    {
        // Attached dictionaries must keep all deltas, even on a quiet server.
        if (map.GetType() != typeof(TSelf) || map.Root != null || map.Parent != null ||
            Layout<NetDictionary<TKey,TValue,TField,TSerial,TSelf>>.Changes?.GetValue(map) is not
                List<NetDictionary<TKey,TValue,TField,TSerial,TSelf>.OutgoingChange> { Count: >= 2 } changes ||
            Layout<NetDictionary<TKey,TValue,TField,TSerial,TSelf>>.Incoming?.GetValue(map) is not System.Collections.ICollection { Count: 0 } ||
            Layout<NetDictionary<TKey,TValue,TField,TSerial,TSelf>>.Live?.GetValue(map) is not Dictionary<TKey,TField> live)
            return 0;
        return OfflinePairs.Remove(changes, live.Values, static c => c.Field, static c => c.Removal,
            static field => field.NetFields.Parent == null,
            static (a,b) => EqualityComparer<TKey>.Default.Equals(a.Key, b.Key) && a.Reassigned.Equals(b.Reassigned));
    }
}
#endif
