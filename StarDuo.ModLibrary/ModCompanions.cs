namespace StarDuo.ModLibrary;

// These releases need the matching content for their items to exist, even
// though SMAPI can register the code alone. Never synthesize manifest edges:
// some content packs already depend on their owner in the other direction.
internal sealed record ModCompanion(string Id, string Version)
{
    public static ModCompanion? For(ModPackage owner) => (owner.UniqueID.ToUpperInvariant(), owner.Version) switch
    {
        ("ALPHAMEECE.SKILLRINGS", "2.2.10") => new("AlphaMeece.CP.SkillRings", "2.2.9"),
        ("ARANNYA.WEAPONS.BOOMERANGS", "2.2") => new("Arannya.Weapons.Boomerangs.CP", "2.0"),
        ("JOHNPETERS.DIAGONALSPRINKLER", "1.0.0") => new("JohnPeters.DiagonalSprinklerCP", "1.0.0"),
        ("JOHNPETERS.CRAFTABLEDIAGONALFLOORS", "0.9.1") => new("JohnPeters.CraftableDiagonalFloorsCP", "0.9.1"),
        _ => null
    };

    public bool Matches(ModPackage pack) => !pack.PendingDelete && pack.Version == Version &&
        StringComparer.OrdinalIgnoreCase.Equals(pack.UniqueID, Id) &&
        StringComparer.OrdinalIgnoreCase.Equals(pack.ContentPackFor, "Pathoschild.ContentPatcher");
}

// Expansion code can be present without its content: e.g. SVECode declares
// no dependency on its CP pack, and RSV's CC/FTM packs primarily name their
// respective loaders. These are opt-in companions, not cyclic SMAPI edges.
internal static class ExpansionSet
{
    internal sealed record Part(string Id, string? Parent)
    {
        public bool Matches(ModPackage p) => !p.PendingDelete &&
            StringComparer.OrdinalIgnoreCase.Equals(Id, p.UniqueID) &&
            StringComparer.OrdinalIgnoreCase.Equals(Parent, p.ContentPackFor) &&
            (Parent != null || p.EntryDll != null);
    }

    private static readonly Part[] Sve =
    {
        new("FlashShifter.StardewValleyExpandedCP", "Pathoschild.ContentPatcher"),
        new("FlashShifter.SVECode", null),
        new("FlashShifter.SVE-FTM", "Esca.FarmTypeManager")
    };
    private static readonly Part[] Rsv =
    {
        new("Rafseazz.RSVCP", "Pathoschild.ContentPatcher"),
        new("Rafseazz.RidgesideVillage", null),
        new("Rafseazz.RSVCC", "PeacefulEnd.CustomCompanions"),
        new("Rafseazz.RSVFTM", "Esca.FarmTypeManager")
    };

    public static Part[]? For(ModPackage p)
    {
        var set = p.Version switch
        {
            "1.15.10" or "1.15.11" => Sve,
            "2.5.17" or "2.5.18" => Rsv,
            _ => null
        };
        return set != null && Array.Exists(set, part => part.Matches(p)) ? set : null;
    }

    public static bool Paired(Part[] set, ModPackage owner, Part part, ModPackage other)
    {
        if (!part.Matches(other)) return false;
        if (owner.Version == other.Version) return true;
        if (set != Rsv) return false;
        // Only the CC/FTM side may be 2.5.17 in a mixed set. In particular
        // don't infer a pair from adjacent versions of the CP and code packs.
        bool oldSupport = (part == Rsv[2] || part == Rsv[3]) && other.Version == "2.5.17";
        bool ownerSupport = (Rsv[2].Matches(owner) || Rsv[3].Matches(owner)) && owner.Version == "2.5.17";
        return (oldSupport && (Rsv[0].Matches(owner) || Rsv[1].Matches(owner)) && owner.Version == "2.5.18") ||
               (ownerSupport && (part == Rsv[0] || part == Rsv[1]) && other.Version == "2.5.18");
    }
}
