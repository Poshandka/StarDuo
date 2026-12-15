using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Characters;
using System.Security.Cryptography;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private const string PackIconAsset = "Mods/jltaylor-us.ToDew/MobilePhoneIcon";
    private bool requestingPackIcon, suppliedBlankIcon;

    private void RegisterPackIcon()
    {
        // The current To-Dew ships exactly the same PNG as the patch. Provide
        // a blank texture only during this test, including on the control farm.
        Helper.Events.Content.AssetRequested += (_, e) =>
        {
            if (!requestingPackIcon || !e.NameWithoutLocale.IsEquivalentTo(PackIconAsset)) return;
            e.LoadFrom(() =>
            {
                var blank = new Texture2D(Game1.spriteBatch.GraphicsDevice, 48, 48);
                blank.SetData(new Color[48 * 48]);
                suppliedBlankIcon = true;
                return blank;
            }, AssetLoadPriority.Low);
        };
    }

    private void CheckPackSprites(Action<string, string, Func<bool>> check)
    {
        var game = Helper.GameContent;

        // Fingerprint the resolved game texture, including pixel positions. The
        // reference PNGs use RGBA in row order with non-opaque pixels zeroed
        // to exclude premultiplication differences across graphics backends.
        bool Matches(string asset, Rectangle area, string expected)
        {
            if (!game.DoesAssetExist<Texture2D>(game.ParseAssetName(asset))) return false;
            var image = game.Load<Texture2D>(asset);
            if (image.IsDisposed || image.Width < area.Right || image.Height < area.Bottom) return false;
            var pixels = new Color[area.Width * area.Height];
            image.GetData(0, area, pixels, 0, pixels.Length);
            var rgba = new byte[4 * pixels.Length];
            for (int i = 0; i < pixels.Length; ++i)
            {
                var c = pixels[i];
                if (c.A != 255) continue;
                rgba[4 * i] = c.R;
                rgba[4 * i + 1] = c.G;
                rgba[4 * i + 2] = c.B;
                rgba[4 * i + 3] = c.A;
            }
            var actual = Convert.ToHexString(SHA256.HashData(rgba));
            if (actual != expected) Log($"sprite mismatch {asset} {area} {actual}");
            return actual == expected;
        }

        check("Zamiel.ElevatorBellRemover", "silent-crystal", () =>
        {
            if (!DataLoader.AudioChanges(Game1.content).TryGetValue("crystal", out var cue) ||
                cue.Looped || cue.FilePaths?.Count() != 1) return false;
            var path = cue.FilePaths.Single();
            if (!File.Exists(path) || !path.EndsWith("/assets/silent.ogg", StringComparison.OrdinalIgnoreCase) ||
                new FileInfo(path).Length != 5940) return false;
            var bytes = File.ReadAllBytes(path);
            if (Convert.ToHexString(SHA256.HashData(bytes)) !=
                "02AD3986532C0B411B28E73BE657F4994DC103EEE69DE5A958E8F3C21DDBB780") return false;
            using var stream = new MemoryStream(bytes);
            using var sound = SoundEffect.FromStream(stream);
            return sound.Duration > TimeSpan.Zero;
        });

        check("DaisyNiko.EarthyRecolour", "earthy-grass", () =>
            Matches("TerrainFeatures/grass", new Rectangle(0, 0, 64, 32),
                "E4689A5668BF656358EF3958B3BC4A243827CA602AA00D284916EBD905ECFAF9"));
        check("OhoDavi.SDVAnimeP", "anime-abigail", () =>
            Matches("Portraits/Abigail", new Rectangle(0, 0, 64, 64),
                "0B55ADE8791B95528536D63129B255AE79815545AC0637FB6125AA4441008394"));
        check("Latteholn.RuralsOfItaly", "alex-house", () =>
            Matches("Maps/spring_town", new Rectangle(288, 64, 64, 64),
                "067019D56D43D7BEC96C69F53EA0790817D193753F717D14BC3C4390A590FCFE"));
        check("Poltergeister.SeasonalCuteCharacters", "abigail-spring", () =>
        {
            var npcs = game.Load<Dictionary<string, CharacterData>>("Data/Characters");
            return npcs.TryGetValue("Abigail", out var npc) && npc.Appearance?.Any(a =>
                a.Id == "Poltergeister.SeasonalCuteCharacters.AbigailSpring" &&
                a.Portrait == "Portraits/Abigail_Spring" && a.Sprite == "Characters/Abigail_Spring") == true &&
                Matches("Portraits/Abigail_Spring", new Rectangle(0, 0, 64, 64),
                    "DBB15956B6E519F54039A81AE59A4B93D4B0D51346A57BA9DF2D48AC70646659") &&
                Matches("Characters/Abigail_Spring", new Rectangle(0, 20, 16, 12),
                    "861DFE0BA27B7E4B9C81FA201A27869CAB65F1FB7F16534430AE9DEBA369F7C5");
        });

        check("jltaylor-us.ToDew_MobilePhone_Icon", "todew-icon-patch", () =>
        {
            suppliedBlankIcon = false;
            requestingPackIcon = true;
            try
            {
                game.InvalidateCache(PackIconAsset);
                return Matches(PackIconAsset, new Rectangle(0, 0, 48, 48),
                    "BFE16CFC945341CE26665EDC5FB604AE216B948BD960060780807EE08C115597") && suppliedBlankIcon;
            }
            finally
            {
                requestingPackIcon = false;
                game.InvalidateCache(PackIconAsset);
            }
        });

        check("Jessebot.Tsunami", "flooded-maps", () =>
        {
            bool Flooded(string map, int width, int height, int first, int middle, int last)
            {
                var layer = game.Load<xTile.Map>("Maps/" + map).GetLayer("Back");
                return layer != null && layer.LayerWidth == width && layer.LayerHeight == height &&
                    layer.Tiles[width / 4, height / 4]?.TileIndex == first &&
                    layer.Tiles[width / 2, height / 2]?.TileIndex == middle &&
                    layer.Tiles[width * 3 / 4, height * 3 / 4]?.TileIndex == last;
            }
            return Flooded("Town", 120, 110, 1274, 1271, 1246) && Flooded("Forest", 120, 120, 1274, 1274, 1274)
                && Flooded("Beach", 104, 50, 89, 89, 89);
        });

        // Supply temporary token inputs on the isolated farm only. No warp,
        // festival script, or actual day transition is triggered by these tests.
        check("BarleyZP.SeasonalFiberSprites", "fiber-seasons", () =>
        {
            var original = Game1.season;
            var area = new Rectangle(48, 512, 16, 16);
            try
            {
                if (original != Season.Spring || !Matches("Maps/springobjects", area,
                    "515A3C8CE37DE03F3C922383655967EFD6A11746428AA823CFC4860DC13C5DC6")) return false;
                Game1.season = Season.Summer;
                return RefreshPackContext() && Matches("Maps/springobjects", area,
                    "79B509865382E137399F02A52740213BC4F5988B0CB2FB0D99E09AF7CBAD8C68");
            }
            finally
            {
                Game1.season = original;
                RefreshPackContext();
            }
        });
        check("kelly2892.flower.dance.attire", "dance-attire", () =>
        {
            var day = Game1.dayOfMonth;
            var playerLocation = Game1.player.currentLocation;
            // NetLocationRef resolves against the viewed room. Keep it in
            // sync without invoking the public setter's LocationChanged event,
            // which would add the test room to the visited locations.
            var viewed = HarmonyLib.AccessTools.Field(typeof(Game1), "instanceGameLocation");
            if (viewed == null || !ReferenceEquals(viewed.GetValue(Game1.game1), playerLocation)) return false;
            var stage = new GameLocation();
            stage.name.Value = "Temp";
            try
            {
                Game1.dayOfMonth = 24;
                viewed.SetValue(Game1.game1, stage);
                Game1.player.currentLocation = stage;
                if (Game1.player.currentLocation != stage) return false;
                var area = new Rectangle(0, 352, 16, 32);
                return RefreshPackContext() &&
                    Matches("Characters/Farmer/farmer_base", area,
                        "785143BA43D8E19C46B1B129B83C11E3C444FA609A7884D28ACBA2890B891D3D") &&
                    Matches("Characters/Farmer/farmer_girl_base", area,
                        "6EFF6482DB7A593077DD5A32795DB32F2AFEEB990F7E637978D547125137E035");
            }
            finally
            {
                Game1.dayOfMonth = day;
                viewed.SetValue(Game1.game1, playerLocation);
                Game1.player.currentLocation = playerLocation;
                RefreshPackContext();
            }
        });
    }
}
