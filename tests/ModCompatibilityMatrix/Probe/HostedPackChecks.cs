using System.Collections;
using System.Reflection;
using HarmonyLib;
using StardewValley;
using StardewValley.GameData;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.Triggers;

namespace StarDuo.Tests.Matrix;

// Only on the disposable, unupgraded farmhouse fixture. Keep the event observer
// off every other test. Its own hook must not outlive either action.
public sealed partial class MatrixProbe
{
    private static int packShopCount, packKillCount;

    private static void ObservePackTrigger(string __0, Item __4)
    {
        if (__0 == "Spiderbuttons.BETAS_ShopOpened") packShopCount++;
        if (__0 == "Spiderbuttons.BETAS_MonsterKilled" &&
            __4?.modData.ContainsKey("BETAS/MonsterKilled/MaxHealth") == true) packKillCount++;
    }

    private static bool CheckPackTrigger(bool shop)
    {
        var target = AccessTools.Method(typeof(TriggerActionManager), "Raise");
        var watcher = new Harmony("StarDuoQA.SceneCheck.PackTrigger");
        var location = Game1.currentLocation;
        var before = location.debris.ToHashSet();
        try
        {
            watcher.Patch(target, prefix: new HarmonyMethod(typeof(MatrixProbe), nameof(ObservePackTrigger)));
            if (!shop)
            {
                int old = packKillCount;
                var pos = Game1.player.Position;
                location.monsterDrop(new GreenSlime(pos, 5), (int)pos.X, (int)pos.Y, Game1.player);
                return packKillCount == old + 1;
            }

            var constructors = typeof(ShopMenu).GetConstructors();
            if (constructors.Length != 3 || !constructors.All(c => Harmony.GetPatchInfo(c)?.Postfixes
                    .Any(p => p.PatchMethod?.DeclaringType?.FullName == "BETAS.Triggers.ShopOpened") == true))
                return false;
            int opened = packShopCount;
            var menu = new ShopMenu("SeedShop", new List<ISalable> { ItemRegistry.Create("(O)472") },
                0, null, null, null, false);
            try { return packShopCount == opened + 1 && menu.forSale.Count == 1; }
            finally { AccessTools.Method(typeof(ShopMenu), "cleanupBeforeExit")?.Invoke(menu, null); }
        }
        finally
        {
            watcher.Unpatch(target, HarmonyPatchType.Prefix, watcher.Id);
            if (!shop)
                foreach (var extra in location.debris.ToList().Except(before))
                    location.debris.Remove(extra);
        }
    }

    private void CheckHostedPacks(Action<string, string, Func<bool>> check)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        static Assembly AssemblyFor(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Single(a => a.GetName().Name == name);

        check("Juppa.VampireSebbyCode", "npc-key", () =>
        {
            const string key = @"Strings\StringsFromCSFiles:NPC.cs.3962";
            string Read(string npc) => new Dialogue(Game1.getCharacterFromName(npc), key, "test").TranslationKey;
            return Read("Sebastian") == @"Data\ExtraDialogue:VampireSebby_3962" && Read("Sam") == key;
        });
        check("Juppa.VampireSebby", "dialogue-four-cues", () =>
        {
            var cues = Game1.content.Load<Dictionary<string, AudioCueData>>("Data/AudioChanges");
            var text = Game1.content.Load<Dictionary<string, string>>("Data/ExtraDialogue");
            string[] names = { "blood_drip", "Juppa.VampireSebby_ColorMeBlue",
                "Juppa.VampireSebby_cloth", "Juppa.VampireSebby_fruitbat" };
            return text.ContainsKey("VampireSebby_3962") && names.All(key =>
                cues.TryGetValue(key, out var cue) && cue.FilePaths?.Count == 1 && File.Exists(cue.FilePaths[0]));
        });
        foreach (var (id, name, width, height, sheet) in new[]
        {
            ("IoPT.Alex", "JoshHouse", 30, 25, "z_MullnerResidence"),
            ("IoPT.Pam", "Trailer", 28, 12, "z_pampenny"),
            ("DustBeauty.SeasonalGardenFarmhouse.v2", "FarmHouse", 20, 24, "z_sgf_v2")
        })
        {
            check(id, "map-layer-and-exit", () =>
            {
                var location = Game1.getLocationFromName(name);
                var layer = location.Map.GetLayer("Back");
                return layer.LayerWidth == width && layer.LayerHeight == height && location.warps.Count > 0
                    && location.Map.TileSheets.Any(s => s.Id == sheet);
            });
        }
        check("shekurika.EventLookup", "event-index", () =>
        {
            var type = AssemblyFor("EventTable").GetType("EventTable.EventManager", true)!;
            var dirty = type.GetField("StarDuoPending", flags)!;
            var get = type.GetMethod("GetEventById", flags)!;
            bool pending = dirty.GetValue(null) is true;
            var known = get.Invoke(null, new object[] { "719926" });
            var index = (IDictionary)type.GetField("ID_event", flags)!.GetValue(null)!;
            return pending && dirty.GetValue(null) is false && known != null
                && ReferenceEquals(known, index["719926"])
                && ReferenceEquals(known, get.Invoke(null, new object[] { "719926" }));
        });
        check("Espy.PreciseFurniture", "hhd-chair-tank", () =>
        {
            const string root = "PreciseFurniture.Framework.Patches.StandardObjects.";
            foreach (var (type, method) in new[] { ("FurniturePatch", "GetSeatPositionsPrefix"),
                ("FishTankFurniturePatch", "GetTankBoundsPostfix") })
            {
                var hook = AssemblyFor("PreciseFurniture").GetType(root + type, true)!.GetMethod(method, flags)!;
                if (Harmony.GetPatchInfo(hook)?.Owners.Contains("tlitookilakin.HappyHomeDesigner") != true) return false;
            }
            var chair = (Furniture)ItemRegistry.Create("(F)0");
            var bounds = ((FishTankFurniture)ItemRegistry.Create("(F)2304")).GetTankBounds();
            return chair.GetSeatPositions().Count > 0 && bounds.Width > 0 && bounds.Height > 0;
        });
        check("Spiderbuttons.BETAS", "shop-trigger", () => CheckPackTrigger(true));
        check("Spiderbuttons.BETAS", "kill-trigger", () => CheckPackTrigger(false));
    }
}
