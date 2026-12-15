#if PRECOMPILED_PC_CORE
using System.Numerics;
using System.Runtime.CompilerServices;
using Netcode;
using StarDuo.ModRuntime;
using Skip = StarDuo.ModRuntime.DebrisCapacity.Skip;
using StardewValley;
using StardewValley.Inventories;
using SObject = StardewValley.Object;

/// <summary>Index slot identities while a crowded room repeatedly offers items to the same full backpack.</summary>
internal sealed class DebrisInventory
{
    private static readonly ConditionalWeakTable<Inventory, DebrisInventory> indices = new();
    private readonly Dictionary<string, ulong> slots = new(StringComparer.Ordinal);
    private readonly List<NetString> ids = new();
    // Keep only structural evidence. A slot can become available immediately,
    // even between two debris calls within one game update. Never cache Stack,
    // maximumStackSize(), a Mod response, or a final acceptance decision.
    private readonly record struct Candidate(string Id, int Slot);
    private readonly Candidate[] recent = new Candidate[16];
    private readonly Inventory bag;
    [ThreadStatic] private static WeakReference<DebrisInventory>? lastIndex;
    private bool dirty = true, inCapacityCheck;
    private bool full, ordinaryStackRules;

    private DebrisInventory(Inventory inventory)
    {
        bag = inventory;
        inventory.OnSlotChanged += (_, _, _, _) => dirty = true;
        inventory.OnInventoryReplaced += (_, _, _) => dirty = true;
    }

    private static DebrisInventory For(Inventory inventory, bool reuse)
    {
        if (reuse && lastIndex != null && lastIndex.TryGetTarget(out var index) &&
            ReferenceEquals(index.bag, inventory)) return index;
        var current = indices.GetValue(inventory, static bag => new DebrisInventory(bag));
        if (reuse)
        {
            if (lastIndex == null) lastIndex = new WeakReference<DebrisInventory>(current);
            else lastIndex.SetTarget(current);
        }
        return current;
    }

    private static bool NativeCapacity(Skip reason) { DebrisCapacity.SkipNative(reason); return false; }
    private static object? NativeCollector(Skip reason) { DebrisCapacity.SkipNative(reason); return null; }

    internal static bool IsPlainMineStone(object value) =>
        value is SObject obj && obj.GetType() == typeof(SObject) && !obj.IsRecipe &&
        Game1.currentLocation is { } location &&
        location.GetType() == typeof(StardewValley.Locations.MineShaft) && obj.Name == "Stone";

    internal static bool Reject(object owner, string qualifiedId, object? incoming, int stack)
        => RejectFrom(owner, qualifiedId, incoming, stack, out _);

    internal static bool RejectFrom(object owner, string qualifiedId, object? incoming, int stack, out int firstSlot)
    {
        firstSlot = 0;
        // Leave the native failure path in charge of creating the inventory-full HUD message.
        if (Game1.hudMessages.Count == 0 || Game1.IsMultiplayer || !ReferenceEquals(owner, Game1.player)
            || Game1.currentLocation?.debris.Count is not >= 64 || !qualifiedId.StartsWith("(O)", StringComparison.Ordinal)
            || (incoming != null && incoming.GetType() != typeof(SObject)))
            return NativeCapacity(Skip.CapacityContext);

        var who = (Farmer)owner;
        var inventory = who.Items;
        int count = inventory.Count;
        if (count is < 1 or > 64 || count != who.MaxItems || inventory.GetType() != typeof(Inventory))
            return NativeCapacity(Skip.CapacityRule);
        bool reuse = DebrisCapacity.ReuseSlotEvidence;
        var index = For(inventory, reuse);
        if (index.inCapacityCheck) return NativeCapacity(Skip.CapacityRule);
        if (index.dirty) index.Rebuild(inventory);
        if (!index.full || (incoming != null && !index.ordinaryStackRules))
            return NativeCapacity(Skip.PartialOrCustomBag);

        int offered = incoming is Item item ? item.Stack : stack;
        if (offered <= 0) return NativeCapacity(Skip.CapacityRule);
        if (DebrisCapacity.RestrictedCapacity)
        {
            // Only ordinary object drops emitted by the supported game's
            // breakStone, OnStoneDestroyed and checkStoneForItems paths.
            if (who.GetType() != typeof(Farmer) || Game1.currentLocation is not { } map ||
                (map.GetType() != typeof(StardewValley.Locations.MineShaft) &&
                 map.GetType() != typeof(StardewValley.Locations.Desert)) ||
                (incoming is Item drop && (drop.IsRecipe || drop.QualifiedItemId != qualifiedId)))
                return NativeCapacity(Skip.CapacityRule);

            ref Candidate entry = ref index.recent[qualifiedId[^1] & 15];
            bool hit = reuse && entry.Id == qualifiedId;
            DebrisCapacity.ObserveSlot(hit);
            int slot;
            if (hit) slot = entry.Slot;
            else
            {
                if (qualifiedId is not ("(O)60" or "(O)62" or "(O)64" or "(O)66" or "(O)68" or "(O)70" or "(O)72" or "(O)74"
                    or "(O)330" or "(O)378" or "(O)380" or "(O)382" or "(O)384" or "(O)386" or "(O)390"
                    or "(O)535" or "(O)536" or "(O)537" or "(O)719" or "(O)749" or "(O)823" or "(O)824"
                    or "(O)848" or "(O)881" or "(O)890" or "(O)909"))
                    return NativeCapacity(Skip.CapacityRule);
                index.slots.TryGetValue(qualifiedId, out ulong mask);
                if (mask != 0 && !BitOperations.IsPow2(mask)) return NativeCapacity(Skip.CapacityRule);
                slot = mask == 0 ? -1 : BitOperations.TrailingZeroCount(mask);
                if (reuse) entry = new Candidate(qualifiedId, slot);
            }
            // A complete ordinary bag with no matching ID cannot accept this
            // object. With one candidate its current contents remain authoritative.
            if (slot < 0) return true;
            var match = inventory[slot];
            if (match is null || match.GetType() != typeof(SObject) || match.QualifiedItemId != qualifiedId)
                return NativeCapacity(Skip.CapacityRule);
            int before = match.Stack;
            index.inCapacityCheck = true;
            int limit;
            try { limit = match.maximumStackSize(); }
            finally { index.inCapacityCheck = false; }
            // A content load in SpaceCore may synchronously run another callback.
            if (index.dirty || !ReferenceEquals(who.Items, inventory) || who.MaxItems != count ||
                inventory.Count != count || match.Stack != before || Game1.hudMessages.Count == 0 ||
                (incoming is Item now && (now.Stack != offered || now.QualifiedItemId != qualifiedId)))
                return NativeCapacity(Skip.CapacityRule);
            if (unchecked(before + offered) > limit) return true;
            // All earlier slots are occupied and cannot match this ordinary ID.
            // Let the original loop check the candidate itself, including quality,
            // live stack rules and canStackWith, and handle any failure as usual.
            if (ReferenceEquals(map, Game1.currentLocation) && !Game1.IsMultiplayer &&
                ReferenceEquals(who, Game1.player) && ReferenceEquals(match, inventory[slot]) &&
                match.QualifiedItemId == qualifiedId && !index.dirty)
                firstSlot = slot;
            return NativeCapacity(Skip.CompatibleStack);
        }
        index.slots.TryGetValue(qualifiedId, out ulong candidates);
        while (candidates != 0)
        {
            int slot = BitOperations.TrailingZeroCount(candidates);
            candidates &= candidates - 1;
            var existing = inventory[slot];
            // Always read capacity live. A partial stack, special subtype or a newly freed
            // slot gets the complete native test (including quality, names and Mod data).
            if (existing is null || existing.GetType() != typeof(SObject) ||
                unchecked(existing.Stack + offered) <= existing.maximumStackSize())
                return NativeCapacity(Skip.CompatibleStack);
        }
        return true;
    }

    internal static object? SingleFarmer(object candidate, object location)
        => Select(candidate, location, false, 0, 0);

    internal static object? SingleFarmerAt(object candidate, object location, float x, float y)
        => Select(candidate, location, true, x, y);

    private static readonly Func<StardewValley.Network.FarmerCollection, bool>? localFarmer =
        typeof(StardewValley.Network.FarmerCollection).GetMethod("__StarDuo_AnyForDebris",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?
            .CreateDelegate<Func<StardewValley.Network.FarmerCollection, bool>>();

    private static object? Select(object candidate, object location, bool verify, float x, float y)
    {
        if (location is not GameLocation map || map.debris.Count < 64 ||
            (map.GetType() != typeof(StardewValley.Locations.MineShaft) && map.GetType() != typeof(StardewValley.Locations.Desert)) ||
            !ReferenceEquals(map, Game1.currentLocation) || map.IsTemporary || Game1.IsMultiplayer)
            return NativeCollector(Skip.SelectorMapOrDensity);
        if (candidate is not Debris drop || drop.GetType() != typeof(Debris) || drop.player.defined.Value ||
            drop.debrisType.Value is not (Debris.DebrisType.OBJECT or Debris.DebrisType.RESOURCE) ||
            drop.item != null && drop.item.GetType() != typeof(SObject))
            return NativeCollector(Skip.SelectorDropOrOwner);
        var who = Game1.player;
        if (who == null || who.GetType() != typeof(Farmer) || !ReferenceEquals(who.currentLocation, map)) return NativeCollector(Skip.SelectorPlayer);
        if (verify)
        {
            // isEssentialItem may have dispatched other code since the first
            // centre read. Re-check the actual live position and location filter
            // at the search site. Never retain either across an update.
            if (!DebrisBounds.TryCentre(drop, out float nowX, out float nowY) || nowX != x || nowY != y)
                return NativeCollector(Skip.SelectorChunks);
            if (localFarmer == null || map.farmers == null || !localFarmer(map.farmers))
                return NativeCollector(Skip.SelectorFarmers);
            return who;
        }
        // A queued pause/resume or interpolation must still be observed by the original
        // coordinate getters. Multiple chunks may change independently between reads.
        using var chunks = drop.Chunks.GetEnumerator();
        if (!chunks.MoveNext() || !DebrisBounds.CanReusePosition(chunks.Current) || chunks.MoveNext()) return NativeCollector(Skip.SelectorChunks);
        using var farmers = map.farmers.GetEnumerator();
        if (!farmers.MoveNext() || !ReferenceEquals(farmers.Current, who) || farmers.MoveNext()) return NativeCollector(Skip.SelectorFarmers);
        return who;
    }

    private void Rebuild(Inventory inventory)
    {
        foreach (var id in ids) id.fieldChangeVisibleEvent -= IdChanged;
        ids.Clear();
        Array.Clear(recent, 0, recent.Length);
        slots.Clear();
        dirty = false;
        full = true;
        ordinaryStackRules = true;
        for (int i = 0; i < inventory.Count; i++)
        {
            var item = inventory[i];
            if (item == null || item.GetType().Assembly != typeof(Item).Assembly)
            {
                full = false;
                return;
            }
            if (item is SObject && item.GetType() != typeof(SObject)
                && item.GetType().GetMethod(nameof(Item.canStackWith))?.DeclaringType != typeof(Item))
                ordinaryStackRules = false;
            // Index the unqualified ID under (O) even for other types. False positives take
            // the normal path. This also remains conservative when the item's type prefix changes.
            string key = "(O)" + item.ItemId;
            slots.TryGetValue(key, out ulong mask);
            slots[key] = mask | (1UL << i);
            item.itemId.fieldChangeVisibleEvent += IdChanged;
            ids.Add(item.itemId);
        }
    }

    private void IdChanged(NetString field, string previous, string next) => dirty = true;
}
#endif
