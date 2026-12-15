using StardewModdingAPI;
using StardewValley;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void PrepareChildFixture()
    {
        CheckRoots();
        Require(requested && !reloading && !Context.IsMultiplayer &&
            Constants.CurrentSavePath == Path.Combine(root, slot), "unexpected child save");
        var house = Utility.getHomeOfFarmer(Game1.player);
        Require(house.getChildren().Count == 0, "fixture already has children");
        var child = new StardewValley.Characters.Child("Sprout", false, false, Game1.player);
        child.daysOld.Value = 90;
        child.Age = 3;
        child.setTilePosition(Game1.player.TilePoint);
        house.addCharacter(child);
        Game1.player.friendshipData.Add(child.Name, new Friendship(100));
        Log("fixture child age=90");
    }

    private void CheckChildDialogue()
    {
        var house = Utility.getHomeOfFarmer(Game1.player);
        var converted = house.characters.SingleOrDefault(c => c.GetType().Name == "LittleNPC"
            && c.displayName == "Sprout");
        Log($"feature Candidus42.LittleNPCs converted {(converted != null ? "hit" : "miss")}");
        if (converted == null) return;
        var text = Game1.content.Load<Dictionary<string,string>>("Characters/Dialogue/" + converted.Name);
        bool ownLines = text.TryGetValue("Mon", out var monday) && monday.Contains("院子里数小鸡")
            && text.TryGetValue("Tue", out var tuesday) && tuesday.Contains("找蜗牛");
        Log($"feature Candidus42.LittleNPCs dialogue {(ownLines ? "hit" : "miss")}");
    }

    private void CheckCommunityPack()
    {
        var info = Helper.ModRegistry.Get("alja.CCCB")!;
        var mod = HarmonyLib.AccessTools.Property(info.GetType(), "Mod").GetValue(info)!;
        var prepared = (Dictionary<string,string>)HarmonyLib.AccessTools.Field(mod.GetType(), "NewBundleData")
            .GetValue(mod)!;
        var prior = (Dictionary<string,string>)HarmonyLib.AccessTools.Field(mod.GetType(), "OldBundleData")
            .GetValue(mod)!;
        var current = Game1.netWorldState.Value.BundleData;
        // The fixture contains localized bundle names. SetBundleData pads
        // optional fields 5-6 and preserves the game's translated name in
        // field 7. Check each actual field and the original localized name.
        int matched = 0, changed = 0;
        foreach (var pair in prepared)
        {
            if (!current.TryGetValue(pair.Key, out var actual) || !prior.TryGetValue(pair.Key, out var old))
                continue;
            string[] configured = pair.Value.Split('/');
            string[] localized = old.Split('/');
            if (configured.Length is < 4 or > 6 || localized.Length != 7 || localized[6].Length == 0)
                continue;
            var expected = pair.Value + new string('/', 7 - configured.Length) + localized[6];
            if (actual != expected) continue;
            matched++;
            if (old != actual) changed++;
        }
        bool ok = prepared.Count == 31 && matched == prepared.Count && current.Count == prepared.Count
            && (reloading || changed > 0);
        Log($"feature alja.CCCB bundles {(ok ? "hit" : "miss")} configured={prepared.Count} loaded={current.Count} matching={matched} changed={changed}");
    }

    private void CheckJoja()
    {
        void Test(string key, Func<bool> action)
        {
            try { Log($"feature ofts.jojaExp {key} {(action() ? "hit" : "miss")}"); }
            catch (Exception ex) { Log($"feature ofts.jojaExp {key} exception {ex.GetBaseException().GetType().Name}"); }
        }
        Test("jpad", () =>
        {
            var texture = Game1.content.Load<Microsoft.Xna.Framework.Graphics.Texture2D>("JojaExp/assets/JPad");
            return texture.Width >= 16 && texture.Height >= 16 && ItemRegistry.Exists("(T)ofts.jojaExp.item.jpad");
        });
        Test("order-choices", () =>
        {
            var api = Helper.ModRegistry.GetApi("ofts.jojaExp")!;
            api.GetType().GetMethod("openJojaExpressShoppingMenu")!.Invoke(api, null);
            return Game1.activeClickableMenu is StardewValley.Menus.DialogueBox;
        });
    }

    // Test both maps and loaded records. Lack of a CP warning alone isn't
    // proof of a working station or of a cask which actually ages products.
    private void CheckContentEffects()
    {
        if (token is "caskverify" or "trialcaskcheck")
        {
            var machines = DataLoader.Machines(Game1.content);
            foreach (string kind in new[] { "HardwoodCask", "RadioactiveCask" })
            {
                bool found = machines.TryGetValue("(BC)Digus.AdvancedCasksMod_" + kind, out var data);
                int rules = data?.OutputRules?.Count ?? 0;
                int effects = data?.LoadEffects?.Count ?? 0;
                var hit = found && rules > 0 && effects > 0 ? "hit" : "miss";
                Log($"feature Digus.AdvancedCasksMod {kind} {hit} rules={rules} effects={effects}");
            }
            return;
        }

        var town = Game1.getLocationFromName("Town");
        var destinations = DataLoader.Minecarts(Game1.content)["Default"].Destinations
            .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        var action = town.doesTileHaveProperty(105, 79, "Action", "Buildings");
        bool arrival = destinations.Contains("Town");
        bool restored = arrival && action == "MinecartTransport Default Town"
            && (token != "trialtrackcheck" || destinations.Contains("jibb.CommunityCenter"));
        bool bypassed = town.isWaterTile(105, 79) && !arrival &&
            !destinations.Contains("jibb.CommunityCenter") && string.IsNullOrEmpty(action);
        bool ok = destinations.Contains("Bus") && destinations.Contains("Mines") &&
            (token == "cartwet" ? bypassed : restored);
        Log($"feature jibb.minecarts {token} {(ok ? "hit" : "miss")} town={arrival} action={action}");
    }
}
