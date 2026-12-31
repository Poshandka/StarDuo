using System.Xml.Serialization;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewModdingAPI;

namespace StarDuo.Tests.Matrix;

// No reference to a private mod DLL. Register through SpaceCore's public
// interface in both processes, and verify the restored CLR type, not just XML.
[XmlType(TypeName = "Mods_StarDuoQA_RoundTrip")]
public sealed class RoundTripItem : StardewValley.Object
{
    public string Proof = "";
    public RoundTripItem() { }
    public RoundTripItem(string proof) : base("390", 5, false, -1, 2) => Proof = proof;
}

public sealed partial class MatrixProbe
{
    private bool SerializerCase => token is "serialsolo" or "serialpair" or "savetogether" or "traveldayserial";
    private const string CustomMark = "StarDuoQA.SceneCheck/custom";

    private void RegisterTestType()
    {
        try
        {
            var api = Helper.ModRegistry.GetApi("spacechase0.SpaceCore")
                ?? throw new InvalidOperationException("SpaceCore unavailable");
            api.GetType().GetMethod("RegisterSerializerType", new[] { typeof(Type) })!
                .Invoke(api, new object[] { typeof(RoundTripItem) });
            Log("registered Mods_StarDuoQA_RoundTrip");
        }
        catch (Exception e) { stopped = true; Log("error registering custom type " + e.GetBaseException().Message); }
    }

    private void SeedModState()
    {
        CheckRoots();
        Require(!reloading && !Context.IsMultiplayer && Constants.CurrentSavePath == Path.Combine(root, slot),
            "not the disposable serializer fixture");
        var farmMap = Game1.getFarm();
        var first = farmMap.buildings.First();
        var npc = Game1.getCharacterFromName("Abigail");
        int slotIndex = Game1.player.Items.IndexOf(null);
        Require(slotIndex >= 0 && npc != null, "missing fixture inputs");
        var custom = new RoundTripItem(token);
        custom.modData[CustomMark] = token;
        Game1.player.Items[slotIndex] = custom;
        first.modData[CustomMark] = token;
        npc!.modData[CustomMark] = token;
        var tile = (from x in Enumerable.Range(20, 16) from y in Enumerable.Range(13, 20)
                    let t = new Vector2(x, y) where !farmMap.Objects.ContainsKey(t)
                    && farmMap.CanItemBePlacedHere(t) select t).First();
        var machine = ItemRegistry.Create<StardewValley.Object>("(BC)12");
        machine.TileLocation = tile;
        machine.modData[CustomMark] = token;
        machine.heldObject.Value = ItemRegistry.Create<StardewValley.Object>("(O)348", 1, 2);
        machine.readyForHarvest.Value = true;
        farmMap.Objects.Add(tile, machine);
        Log("seeded custom item building npc machine");
    }

    private void CheckModState()
    {
        var farmMap = Game1.getFarm();
        var item = Game1.player.Items.OfType<RoundTripItem>().SingleOrDefault(i => i.Proof == token);
        bool custom = item?.QualifiedItemId == "(O)390" && item.Stack == 5 && item.Quality == 2 &&
            item.modData.TryGetValue(CustomMark, out var mark) && mark == token;
        bool building = farmMap.buildings.Count(b => b.modData.TryGetValue(CustomMark, out var m) && m == token) == 1;
        bool npc = Game1.getCharacterFromName("Abigail").modData.TryGetValue(CustomMark, out var n) && n == token;
        var machine = farmMap.Objects.Values.SingleOrDefault(m => m.modData.TryGetValue(CustomMark, out var key) && key == token);
        bool keg = machine?.QualifiedItemId == "(BC)12" && machine.readyForHarvest.Value &&
            machine.heldObject.Value is { QualifiedItemId: "(O)348", Stack: 1, Quality: 2 };
        string file = Path.Combine(root, slot, "spacecore-serialization.json");
        bool sidecar = File.Exists(file) && new FileInfo(file).Length > 2;
        Log($"serializer custom={custom} building={building} npc={npc} keg={keg} sidecar={sidecar}");
        Require(custom && building && npc && keg && sidecar, "custom save mismatch");
    }
}
