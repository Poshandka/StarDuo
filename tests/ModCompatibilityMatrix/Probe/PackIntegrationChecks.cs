using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Machines;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Offline contract for the two CP EditData targets, also present in the
    // negative control. Never start a conversation or send data off-device.
    private void RegisterPackBios()
    {
        Helper.Events.Content.AssetRequested += (_, e) =>
        {
            if (e.NameWithoutLocale.IsEquivalentTo("ValleyTalk/Bios/Abigail") ||
                e.NameWithoutLocale.IsEquivalentTo("ValleyTalk/Bios/Sophia"))
                e.LoadFrom(() => new Dictionary<string,object>(), AssetLoadPriority.Low);
        };
    }

    // Additional matched control for four older checks that only had
    // positive observations. A child on the same two dates is required.
    private void CheckPackPriorControls(Action<string,string,Func<bool>> check)
    {
        foreach (string kind in new[] { "HardwoodCask", "RadioactiveCask" })
            check("Digus.AdvancedCasksMod", kind, () =>
                DataLoader.Machines(Game1.content).TryGetValue("(BC)Digus.AdvancedCasksMod_" + kind, out var machine) &&
                machine.OutputRules?.Count > 0 && machine.LoadEffects?.Count > 0);
        check("jibb.minecarts", "town-tracks", () =>
        {
            var stations = DataLoader.Minecarts(Game1.content)["Default"].Destinations
                .Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            return new[] { "Bus", "Mines", "Town", "jibb.CommunityCenter" }.All(stations.Contains)
                && Game1.getLocationFromName("Town").doesTileHaveProperty(105, 79, "Action", "Buildings")
                    == "MinecartTransport Default Town";
        });
        check("Candidus42.LittleNPCs", "converted-lines", () =>
        {
            var person = Utility.getHomeOfFarmer(Game1.player).characters.SingleOrDefault(c =>
                c.GetType().Name == "LittleNPC" && c.displayName == "Sprout");
            if (person == null) return false;
            var lines = Game1.content.Load<Dictionary<string,string>>("Characters/Dialogue/" + person.Name);
            return lines.GetValueOrDefault("Mon")?.Contains("院子里数小鸡") == true &&
                lines.GetValueOrDefault("Tue")?.Contains("找蜗牛") == true;
        });
    }

    private void CheckPackIntegrations(Action<string,string,Func<bool>> check)
    {
        IMod? ModFor(string id) => Helper.ModRegistry.Get(id) is { } info
            ? AccessTools.Property(info.GetType(), "Mod")?.GetValue(info) as IMod : null;
        static object? Read(object? o, string name) => o == null ? null
            : o.GetType().GetProperty(name)?.GetValue(o) ?? o.GetType().GetField(name)?.GetValue(o);
        var game = Helper.GameContent;
        bool Bio(string name, string intro) =>
            game.Load<Dictionary<string, object>>("ValleyTalk/Bios/" + name)
                .GetValueOrDefault("Biography")?.ToString() is { Length: > 100 } value &&
                value.StartsWith(intro, StringComparison.Ordinal);
        check("dandm1.CPValleyTalk", "abigail-bio", () => Bio("Abigail", "Abigail, a vibrant 19-year-old"));
        check("dandm1.ValleyTalkSVE", "sophia-bio", () => Bio("Sophia", "Sophia is the young owner and operator of Blue Moon Vineyard"));
        check("jibb.bluemooncasks", "wine-cask-recipe", () =>
        {
            const string key = "(BC)Jibb.BlueMoonCask_BlueMoonCask";
            var machine = game.Load<Dictionary<string,MachineData>>("Data/Machines").GetValueOrDefault(key);
            return machine?.OutputRules?.Any(x => x.Id == "AgeBlueMoonWine" &&
                    x.Triggers.Any(t => t.Id == "PlaceBlueMoonWine")) == true && ItemRegistry.Exists(key) &&
                game.Load<Dictionary<string,string>>("Data/CraftingRecipes").GetValueOrDefault("Blue Moon Cask")
                    ?.StartsWith("388 100 709 25 FlashShifter.StardewValleyExpandedCP_Blue_Moon_Wine 1 ", StringComparison.Ordinal) == true;
        });
        check("Fishbloc.GrianFashion", "fashion-textures", () =>
        {
            var api = ModFor("PeacefulEnd.FashionSense")?.GetApi();
            var get = api?.GetType().GetMethod("GetAppearanceTexture", new[] { typeof(string), typeof(bool) });
            bool Look(string path)
            {
                var pair = get?.Invoke(api, new object[] { "Fishbloc.GrianFashion/" + path, false });
                var image = Read(pair, "Value");
                return Read(pair, "Key") is true && Read(image, "Width") is int w && Read(image, "Height") is int h &&
                    Read(image, "Data") is Color[] colors && colors.Length == w * h && colors.Any(x => x.A != 0);
            }
            return Look("Shirt/Fisherman") && Look("Shoes/MCC P23 - Shoes");
        });
        check("FlashShifter.StardewValleyExpandedCP", "sve-sophia-wine", () =>
            Game1.getCharacterFromName("Sophia")?.Name == "Sophia" &&
            ItemRegistry.Exists("(O)FlashShifter.StardewValleyExpandedCP_Blue_Moon_Wine"));
        check("FlashShifter.SVE-FTM", "sve-actual-spawns", () =>
        {
            var utility = ModFor("Esca.FarmTypeManager")?.GetType().GetNestedType("Utility", BindingFlags.NonPublic);
            if (utility?.GetField("FarmDataList", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                is not IEnumerable farmData) return false;
            foreach (var data in farmData)
            {
                if (Read(data, "Pack") is not IContentPack pack || pack.Manifest.UniqueID != "FlashShifter.SVE-FTM") continue;
                var config = Read(data, "Config");
                if (Read(config, "ForageSpawnEnabled") is true &&
                    Read(Read(config, "Forage_Spawn_Settings"), "Areas") is IEnumerable areas)
                    return areas.Cast<object>().Any(a => Read(a, "UniqueAreaID") is "Monster Splitter Chest" &&
                        Read(a, "MapName") is "Custom_CastleVillageOutpost" && Read(a, "MinimumSpawnsPerDay") is 1 &&
                        Read(a, "IncludeCoordinates") is string[] coords && coords.Contains("29,37;29,37"));
            }
            return false;
        });
    }
}
