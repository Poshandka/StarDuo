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
    private bool dirty = true;
    private bool full, ordinaryStackRules;

    private DebrisInventory(Inventory inventory)
    {
        inventory.OnSlotChanged += (_, _, _, _) => dirty = true;
        inventory.OnInventoryReplaced += (_, _, _) => dirty = true;
    }

    private static bool NativeCapacity(Skip reason) { DebrisCapacity.SkipNative(reason); return false; }
    private static object? NativeCollector(Skip reason) { DebrisCapacity.SkipNative(reason); return null; }

    internal static bool Reject(object owner, string qualifiedId, object? incoming, int stack)
    {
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
        var index = indices.GetValue(inventory, static bag => new DebrisInventory(bag));
        if (index.dirty) index.Rebuild(inventory);
        if (!index.full || (incoming != null && !index.ordinaryStackRules))
            return NativeCapacity(Skip.PartialOrCustomBag);

        int offered = incoming is Item item ? item.Stack : stack;
        if (offered <= 0) return NativeCapacity(Skip.CapacityRule);
        index.slots.TryGetValue(qualifiedId, out ulong candidates);
        while (candidates != 0)
        {
            int slot = BitOperations.TrailingZeroCount(candidates);
            candidates &= candidates - 1;
            var existing = inventory[slot];
            // Always read capacity live. A partial stack, special subtype or a newly freed
            // slot gets the complete native test (including quality, names and Mod data).
            if (existing?.GetType() != typeof(SObject) || unchecked(existing.Stack + offered) <= existing.maximumStackSize())
                return NativeCapacity(Skip.CompatibleStack);
        }
        return true;
    }

    internal static object? SingleFarmer(object candidate, object location)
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
