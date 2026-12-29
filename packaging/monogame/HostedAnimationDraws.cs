using System;

namespace Microsoft.Xna.Framework.Graphics
{
    // Owned by a single screen's CPA tracker. No Texture2D, game or mod
    // objects are retained. A collision only costs an extra original Track.
    public sealed class HostedAnimationDraws
    {
        private struct Entry
        {
            internal string Name;
            internal Rectangle? Area;
            internal int Tick;
        }

        private readonly Entry[] slots = new Entry[256];
        private readonly WeakReference<object> content;
        private readonly object localeScope;
        private HostedAnimationDraws(object helper, object scope)
        {
            content = new WeakReference<object>(helper);
            localeScope = scope;
        }

        // The observer may throw, re-enter or expire its tracker. Publish to
        // the captured table only on normal return, never on a failed parse.
        public readonly struct Pending
        {
            private readonly HostedAnimationDraws owner;
            private readonly int slot;
            private readonly Entry entry;
            internal Pending(HostedAnimationDraws owner, int slot, string name, Rectangle? area, int tick)
            {
                this.owner = owner;
                this.slot = slot;
                entry = new Entry { Name = name, Area = area, Tick = tick };
            }
            public void Commit()
            {
                if (owner != null) owner.slots[slot] = entry;
            }
        }

        public static bool Seen(ref HostedAnimationDraws table, object helper, string name,
            Rectangle? area, int tick, object localeScope, out Pending pending)
        {
            pending = default;
            if (helper == null || string.IsNullOrEmpty(name) || name.Length > 256)
                return false;
            // Without a live parser generation only undotted names are stable.
            // Never strip a suffix or merge two spellings of an asset.
            if (localeScope == null && name.IndexOf('.') >= 0) return false;
            if (table == null || table.localeScope != localeScope)
            {
                if (helper.GetType().FullName != "StardewModdingAPI.Framework.ModHelpers.GameContentHelper")
                    return false;
                // Detach the old table. A pending call from before a locale
                // change may still complete after a nested draw.
                table = new HostedAnimationDraws(helper, localeScope);
            }
            if (!table.content.TryGetTarget(out var source) || source != helper) return false;

            var r = area.GetValueOrDefault();
            int index = HashCode.Combine(name, r.X, r.Y, r.Width, r.Height) & 255;
            ref Entry old = ref table.slots[index];
            if (old.Tick == tick && old.Area == area && old.Name == name) return true;
            pending = new Pending(table, index, name, area, tick);
            return false;
        }
    }
}
