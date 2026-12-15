using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using System.Security.Cryptography;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Run on a fresh disposable farm in BOTH arms. The modern game already
    // has a 7 x 4 hutch. Placement and geometry are required invariants, not
    // evidence of a mod-induced reduction. Only the installed art should differ.
    private void CheckSlimPlacement(Action<string,string,Func<bool>> check)
    {
        CheckRoots();
        Require(requested && !Context.IsMultiplayer && Game1.IsMasterGame &&
            Constants.CurrentSavePath == Path.Combine(root, slot), "unexpected hutch save");

        const string type = "Slime Hutch";
        const string tag = "StarDuoQA.SceneCheck/slim";
        var location = Game1.getFarm();
        Building hutch;
        if (!reloading)
        {
            Require(!location.buildings.Any(b => b.buildingType.Value == type), "hutch already present");
            // GameLocation.isBuildable checks the viewed map's Back layer.
            // The farmer remains in the house while this menu-equivalent
            // placement temporarily views the farm. Restore it before saving.
            var viewed = HarmonyLib.AccessTools.Field(typeof(Game1), "instanceGameLocation");
            var previous = viewed.GetValue(Game1.game1);
            try
            {
                viewed.SetValue(Game1.game1, location);
                Require(ReferenceEquals(Game1.currentLocation, location), "hutch farm view");
                hutch = PlaceSlimHutch(location, type);
                Game1.player.team.buildingConstructedEvent.Poll();
            }
            finally { viewed.SetValue(Game1.game1, previous); }
            hutch.modData[tag] = token;
            hutch.modData[tag + "/plot"] = $"{hutch.tileX.Value},{hutch.tileY.Value}";
        }
        else
        {
            hutch = location.buildings.Single(b => b.buildingType.Value == type &&
                b.modData.TryGetValue(tag, out var marker) && marker == token);
        }

        int left = hutch.tileX.Value, topY = hutch.tileY.Value;
        var data = hutch.GetData();
        var door = hutch.getPointForHumanDoor();
        Log($"slim-layout pos={left},{topY} size={hutch.tilesWide.Value}x{hutch.tilesHigh.Value} door={door.X-left},{door.Y-topY}");
        Require(hutch.modData.TryGetValue(tag + "/plot", out var plot) &&
            plot == $"{left},{topY}" && data != null &&
            data.Size == new Point(7, 4) && data.HumanDoor == new Point(3, 3) &&
            hutch.GetBoundingBox() == new Rectangle(left*64, topY*64, 7*64, 4*64) &&
            !hutch.isUnderConstruction(), "hutch footprint or construction");
        int blocked = 0;
        for (int dy = -1; dy <= 4; dy++)
        for (int dx = -1; dx <= 7; dx++)
        {
            int x = left + dx, y = topY + dy;
            bool inside = dx >= 0 && dx < 7 && dy >= 0 && dy < 4;
            var tile = new Vector2(x, y);
            bool wall = inside && !data!.IsTilePassable(dx, dy);
            Require(hutch.occupiesTile(tile) == inside &&
                ReferenceEquals(location.getBuildingAt(tile), hutch) == inside &&
                hutch.isTilePassable(tile) != wall &&
                hutch.intersects(new Rectangle(x*64+12, y*64+12, 40, 40)) == wall,
                $"hutch collision {dx},{dy}");
            if (wall) blocked++;
        }
        Require(blocked > 0 && door == new Point(left+3, topY+3) &&
            hutch.isActionableTile(door.X, door.Y, Game1.player) &&
            hutch.GetIndoors() is { } interior && interior.warps.Any(w => w.TargetName == location.NameOrUniqueName &&
                w.TargetX == door.X && w.TargetY == door.Y+1), "hutch entry or return warp");
        var texture = hutch.texture.Value;
        var rect = hutch.getSourceRect();
        Log($"slim-placed occupied=28 outside=26 blocked={blocked} door=ok warp=ok texture={texture.Width}x{texture.Height} source={rect.X},{rect.Y},{rect.Width},{rect.Height}");
        Require(!texture.IsDisposed && rect.Width > 0 && rect.Height > 0 && texture.Bounds.Contains(rect),
            "hutch sprite outside texture");

        CheckPackMaps((id, name, action) =>
        {
            if (id != "Wellbott.SlimHutch") return;
            if (name == "map-slim-hutch-size")
                Require(action(), "resolved size differs from game footprint");
            else check(id, name, action);
        });
        check("Wellbott.SlimHutch", "slim-placed-art", () =>
            rect == new Rectangle(0, 0, 112, 112) && MatchesPaddedHutch(texture));
    }

    // Check the resolved sprite, including the transparent padding. RGB in
    // transparent texels can change on import, so fingerprint opaque art.
    private static bool MatchesPaddedHutch(Texture2D? texture)
    {
        if (texture == null || texture.IsDisposed || texture.Width != 112 || texture.Height != 112)
            return false;
        var edge = new Color[112];
        texture.GetData(0, new Rectangle(111, 0, 1, 112), edge, 0, edge.Length);
        if (edge.Any(c => c.PackedValue != 0)) return false;
        var pixels = new Color[111 * 112];
        texture.GetData(0, new Rectangle(0, 0, 111, 112), pixels, 0, pixels.Length);
        var bytes = new byte[4 * pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            if (c.A != 255) continue;
            bytes[4*i] = c.R;
            bytes[4*i+1] = c.G;
            bytes[4*i+2] = c.B;
            bytes[4*i+3] = c.A;
        }
        return Convert.ToHexString(SHA256.HashData(bytes)) ==
            "C2844C54B7A1D5E190B0620145BBF1DB0AD8917EFA19CB493E2E37F18C72F3BA";
    }

    private Building PlaceSlimHutch(Farm location, string type)
    {
        Require(location.IsBuildableLocation(), "farm not buildable");
        var layer = location.Map.Layers[0];
        int width = layer.LayerWidth, height = layer.LayerHeight;
        var neighbor = new bool[width, height];
        var blocked = new bool[width, height];
        var loose = new bool[width, height];
        // Preflight without edits. The one-tile rim must also be free of
        // other buildings, and the centered exit needs a walkable landing.
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var tile = new Vector2(x, y);
            neighbor[x,y] = location.getBuildingAt(tile) != null;
            if (location.terrainFeatures.ContainsKey(tile) || neighbor[x,y])
                blocked[x,y] = true;
            else if (location.objects.TryGetValue(tile, out var obj))
            {
                loose[x,y] = obj.Name is "Weeds" or "Stone" or "Twig";
                blocked[x,y] = !loose[x,y];
            }
            else blocked[x,y] = !location.isBuildable(tile);
        }
        var plots = new List<(int Cost, int Y, int X)>();
        for (int y = 1; y + 4 < height; y++)
        for (int x = 1; x + 7 < width; x++)
        {
            int cost = 0;
            bool possible = true;
            for (int j = -1; possible && j <= 4; j++)
            for (int i = -1; i <= 7; i++)
            {
                bool inside = i >= 0 && i < 7 && j >= 0 && j < 4;
                bool landing = i == 3 && j == 4;
                if (neighbor[x+i,y+j] || (inside && blocked[x+i,y+j]))
                {
                    possible = false;
                    break;
                }
                if ((inside || landing) && loose[x+i,y+j]) cost++;
            }
            if (possible) plots.Add((cost, y, x));
        }

        // Stable row-major tie-break. Try naturally clear land first, then
        // only candidates needing the fewest removable debris objects.
        plots.Sort();
        int tried = 0;
        foreach (var (cost, y, x) in plots)
        {
            var exit = new Vector2(x + 3, y + 4);
            if (location.terrainFeatures.ContainsKey(exit) ||
                (location.objects.ContainsKey(exit) && !loose[x+3,y+4])) continue;
            var removed = new List<(Vector2 Tile, StardewValley.Object Item)>();
            bool placed = false;
            try
            {
                for (int j = 0; j <= 4; j++)
                for (int i = 0; i < 7; i++)
                {
                    if ((j == 4 && i != 3) || !loose[x+i,y+j]) continue;
                    var tile = new Vector2(x+i, y+j);
                    var item = location.objects[tile];
                    location.objects.Remove(tile);
                    removed.Add((tile, item));
                }
                if (!location.isBuildable(exit, true) && !location.isPath(exit)) continue;
                if (removed.Any(t => t.Tile != exit && !location.isBuildable(t.Tile))) continue;
                tried++;
                if (!location.buildStructure(type, new Vector2(x, y), Game1.player,
                    out var result, magicalConstruction: true, skipSafetyChecks: false)) continue;
                placed = true;
                Log($"slim-site candidates={plots.Count} tried={tried} cleared={cost} pos={x},{y}");
                return result;
            }
            finally
            {
                if (!placed)
                    foreach (var (tile, item) in removed) location.objects.Add(tile, item);
            }
        }
        throw new InvalidOperationException($"hutch placement refused candidates={plots.Count} tried={tried}");
    }
}
