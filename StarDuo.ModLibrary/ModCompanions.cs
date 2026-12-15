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
