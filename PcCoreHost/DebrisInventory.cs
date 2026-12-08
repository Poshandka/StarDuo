#if PRECOMPILED_PC_CORE
using System.Numerics;
using System.Runtime.CompilerServices;
using Netcode;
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

    internal static bool Reject(object owner, string qualifiedId, object? incoming, int stack)
    {
        // Leave the native failure path in charge of creating the inventory-full HUD message.
        if (Game1.hudMessages.Count == 0 || Game1.IsMultiplayer || !ReferenceEquals(owner, Game1.player)
            || Game1.currentLocation?.debris.Count is not >= 64 || !qualifiedId.StartsWith("(O)", StringComparison.Ordinal)
            || (incoming != null && incoming.GetType() != typeof(SObject)))
            return false;

        var who = (Farmer)owner;
        var inventory = who.Items;
        int count = inventory.Count;
        if (count is < 1 or > 64 || count != who.MaxItems || inventory.GetType() != typeof(Inventory))
            return false;
        var index = indices.GetValue(inventory, static bag => new DebrisInventory(bag));
        if (index.dirty) index.Rebuild(inventory);
        if (!index.full || (incoming != null && !index.ordinaryStackRules))
            return false;

        int offered = incoming is Item item ? item.Stack : stack;
        if (offered <= 0) return false;
        index.slots.TryGetValue(qualifiedId, out ulong candidates);
        while (candidates != 0)
        {
            int slot = BitOperations.TrailingZeroCount(candidates);
            candidates &= candidates - 1;
            var existing = inventory[slot];
            // Always read capacity live. A partial stack, special subtype or a newly freed
            // slot gets the complete native test (including quality, names and Mod data).
            if (existing?.GetType() != typeof(SObject) || unchecked(existing.Stack + offered) <= existing.maximumStackSize())
                return false;
        }
        return true;
    }

    internal static bool HasNoCollector(object candidate, object location)
    {
        if (candidate is not Debris drop || drop.GetType() != typeof(Debris)
            || location.GetType() != typeof(StardewValley.Locations.MineShaft)
            || !ReferenceEquals(location, Game1.currentLocation) || Game1.IsMultiplayer
            || !drop.chunksMoveTowardPlayer || drop.debrisType.Value != Debris.DebrisType.OBJECT
            || drop.item != null || drop.player.defined.Value)
            return false;

        var who = Game1.player;
        string id = drop.itemId.Value;
        if (who == null || !ReferenceEquals(who.currentLocation, location) || string.IsNullOrEmpty(id)
            || !Reject(who, id, null, 1))
            return false;
        // Run the actual game predicate as well. Special collectibles and registry
        // aliases can bypass the ordinary inventory loop. Reject already requires
        // a visible HUD message, so probing here cannot display an out-of-range warning.
        return !who.couldInventoryAcceptThisItem(id, 1, drop.itemQuality);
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
