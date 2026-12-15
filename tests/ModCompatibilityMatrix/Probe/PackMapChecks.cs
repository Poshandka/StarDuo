using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley.GameData.Buildings;
using xTile;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void CheckPackMaps(Action<string, string, Func<bool>> check)
    {
        // Read the resolved assets without touching the farm or warping the player.
        var game = Helper.GameContent;
        T? Read<T>(string path) where T : class =>
            game.DoesAssetExist<T>(game.ParseAssetName(path)) ? game.Load<T>(path) : null;

        static bool Size(Map? map, int width, int height) =>
            map?.GetLayer("Back") is { } layer && layer.LayerWidth == width && layer.LayerHeight == height;

        // A blank tile is significant in several of the edits. A missing layer
        // or a point outside the map must never satisfy an empty-tile check.
        static bool At(Map? map, string name, int x, int y, int? index) =>
            map?.GetLayer(name) is { } layer && x < layer.LayerWidth && y < layer.LayerHeight &&
            layer.Tiles[x, y]?.TileIndex == index;

        static bool Warp(Map? map, string target) =>
            map != null && map.Properties.TryGetValue("Warp", out var value) && value.ToString() == target;

        bool Artwork(string path, int width, int height, params (int X, int Y, Color Value)[] samples)
        {
            var image = Read<Texture2D>(path);
            if (image == null || image.IsDisposed || image.Width != width || image.Height != height) return false;
            var pixels = new Color[width * height];
            image.GetData(pixels);
            return samples.All(p => pixels[p.Y * width + p.X] == p.Value);
        }

        check("Jessebot.moddingFarm", "map-modding-farm", () =>
        {
            var map = Read<Map>("Maps/Farm");
            return Size(map, 115, 65) && At(map, "Back", 90, 10, 1240) && At(map, "Back", 114, 63, 7359);
        });
        check("jessebot.biggersheds", "map-stone-shed", () =>
        {
            var map = Read<Map>("Maps/Shed");
            return Size(map, 32, 24) && Warp(map, "6 23 Farm 21 22") &&
                At(map, "Back", 30, 5, 389) && At(map, "Back", 27, 19, 373);
        });
        check("regnander.MoveBackwoodsFence", "map-backwoods-fence", () =>
        {
            var map = Read<Map>("Maps/Backwoods");
            return At(map, "Buildings", 23, 18, null) && At(map, "Buildings", 24, 18, 383) &&
                At(map, "Front", 24, 17, 358) && At(map, "Buildings", 17, 22, null) &&
                At(map, "Buildings", 18, 22, 383) && At(map, "Buildings", 17, 23, 113);
        });
        check("regnander.MoveGraveyardFence", "map-graveyard-fence", () =>
        {
            var map = Read<Map>("Maps/Town");
            return At(map, "Front", 52, 85, 361) && At(map, "Buildings", 52, 92, 436) &&
                Enumerable.Range(86, 6).All(y =>
                    At(map, "Buildings", 52, y, 411) && At(map, "Buildings", 53, y, null));
        });
        check("regnander.MoveMullnersMailbox", "map-town-mailbox", () =>
        {
            var map = Read<Map>("Maps/Town");
            return At(map, "Buildings", 49, 63, null) && At(map, "Buildings", 50, 63, null) &&
                At(map, "Front", 51, 62, 9) && At(map, "Buildings", 51, 63, 41) &&
                map!.GetLayer("Buildings").Tiles[51, 63].Properties.TryGetValue("Action", out var action) &&
                action.ToString() == "TownMailbox 2";
        });
        check("regnander.RemoveObstructiveFoliage", "map-clear-trees", () =>
        {
            var map = Read<Map>("Maps/Farm");
            return At(map, "Front", 73, 55, 439) && At(map, "Front", 74, 55, 413) &&
                At(map, "AlwaysFront", 72, 59, 100) && At(map, "AlwaysFront", 75, 57, 100) &&
                Enumerable.Range(71, 6).All(x => Enumerable.Range(x < 74 ? 55 : 53, 4)
                    .All(y => At(map, "AlwaysFront", x, y, null)));
        });
        check("Jessebot.halloweenmill", "map-eve-mill", () =>
            Artwork("Buildings/Mill", 224, 128, (25, 41, new Color(205, 1, 1)),
                (21, 70, new Color(185, 10, 10)), (94, 110, new Color(234, 56, 20))));

        check("CosmicKillsSouls.GreenhouseUpgradesCP", "map-upgrade-greenhouse", () =>
        {
            var data = Read<Dictionary<string, BuildingData>>("Data/Buildings");
            if (data == null || !data.TryGetValue("GreenhouseUpgrades.GreenhouseUpgrade1", out var upgrade) ||
                upgrade.BuildingToUpgrade != "GreenhouseUpgrades.Greenhouse" ||
                upgrade.BuildCost != 10000 || upgrade.IndoorMap != "GreenhouseUpgrade1") return false;
            var map = Read<Map>("Maps/" + upgrade.IndoorMap);
            return Size(map, 25, 31) && Warp(map, "12 31 Farm 28 16");
        });
        check("PeacefulEnd.SereneGreenhouse.CP", "map-serene-greenhouse", () =>
        {
            var map = Read<Map>("Maps/Greenhouse");
            return Size(map, 50, 50) && Warp(map, "25 50 Farm 28 16") &&
                map!.TileSheets.Any(sheet => sheet.Id == "z_serene_greenhouse");
        });

        // This older pack edits Data/Blueprints. Test the effective 1.6
        // footprint independently, even when the new artwork is visible.
        check("Wellbott.SlimHutch", "map-slim-hutch-art", () =>
            Helper.ModRegistry.IsLoaded("StarDuo.SlimHutchFix")
                ? MatchesPaddedHutch(Read<Texture2D>("Buildings/Slime Hutch"))
                : Artwork("Buildings/Slime Hutch", 111, 112, (2, 35, new Color(57, 33, 91)),
                (59, 35, new Color(110, 88, 150)), (102, 95, new Color(105, 224, 155))));
        check("Wellbott.SlimHutch", "map-slim-hutch-size", () =>
        {
            var data = Read<Dictionary<string, BuildingData>>("Data/Buildings");
            return data != null && data.TryGetValue("Slime Hutch", out var hutch) &&
                hutch.Size.X == 7 && hutch.Size.Y == 4 && hutch.HumanDoor.X == 3 && hutch.HumanDoor.Y == 3;
        });
    }
}
