using StardewValley;
using StardewValley.GameData.Objects;
using StardewValley.GameData.Machines;
using StardewValley.GameData.Weapons;
using StardewValley.GameData.Crops;
using StardewValley.GameData.FarmAnimals;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Buildings;
using StardewValley.GameData.BigCraftables;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Check in-memory game data, not just content.json or the list of mods.
    // A passed assertion applies to that feature only, not the whole mod.
    private void CheckFeatures()
    {
        void Check(string id, string test, Func<bool> action)
        {
            // The reserved control batch runs exactly the same assertions
            // with no target mods selected. A vanilla hit is not evidence.
            if (token != "controlfarm" && !token.StartsWith("cpbase", StringComparison.Ordinal) && !Helper.ModRegistry.IsLoaded(id)) return;
            try { Log($"feature {id} {test} {(action() ? "hit" : "miss")}"); }
            catch (Exception ex) { Log($"feature {id} {test} exception {ex.GetBaseException().GetType().Name}"); }
        }
        if (token == "packcompat")
        {
            CheckHostedPacks(Check);
            return;
        }
        if (token.StartsWith("cp", StringComparison.Ordinal))
        {
            if (token.StartsWith("cpbasering", StringComparison.Ordinal) || token.StartsWith("cpgrowring", StringComparison.Ordinal))
            {
                CheckRingGrowth(Check);
                return;
            }
            if (token.StartsWith("cpbasehutch", StringComparison.Ordinal) || token.StartsWith("cpslim", StringComparison.Ordinal))
            {
                CheckSlimPlacement(Check);
                return;
            }
            if (token.StartsWith("cpbasegreen", StringComparison.Ordinal) || token.StartsWith("cpserene", StringComparison.Ordinal))
            {
                CheckSereneRegistration(Check);
                return;
            }
            if (token is "cpbasecenter" or "cpcenterpack")
            {
                // Only the 31 slots in this farm can be replaced. Rare Crops
                // belongs to a different bundle set and isn't in these slots.
                Check("alja.CCCB", "bundle-goals", () =>
                {
                    var current = Game1.netWorldState.Value.BundleData;
                    if (current.Count != 31) return false;
                    // Use the author's Pure Vanilla definitions for the 31
                    // keys in the unmodified fixture, excluding translated names.
                    var canonical = current.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x =>
                        x.Key + "=" + x.Value[..(x.Value.LastIndexOf('/') + 1)]);
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(string.Join("\n", canonical))));
                    return hash == "48C11385E99C57E242A04CA0F6AF5ECE29D57193D64A6ED4CFAA1A05B61D64B0";
                });
                return;
            }
            if (token is "cpbasepast" or "cppastchecks")
            {
                CheckPackPriorControls(Check);
                return;
            }
            CheckPackMaps(Check);
            CheckPackSprites(Check);
            CheckPackData(Check);
            CheckPackIntegrations(Check);
            return;
        }
        Dictionary<string,T> Load<T>(string asset) => Helper.GameContent.Load<Dictionary<string,T>>(asset);
        bool ObjectExists(string id) => Load<ObjectData>("Data/Objects").ContainsKey(id) &&
                                        ItemRegistry.Create("(O)" + id, allowNull: true)?.ItemId == id;
        bool Output(string machine, string rule) =>
            Load<MachineData>("Data/Machines")[machine].OutputRules.Any(x => x.Id == rule);

        bool BigItem(string id) =>
            Load<BigCraftableData>("Data/BigCraftables").ContainsKey(id) &&
            ItemRegistry.Create("(BC)" + id, allowNull: true)?.QualifiedItemId == "(BC)" + id;

        // Content-only packages can ship separately from the mod that consumes
        // their assets. Inspect the actual data supplied to the game. A texture
        // check addresses the asset, not every interaction of the consuming mod.
        bool Recipe(string name) => Load<string>("Data/CraftingRecipes").ContainsKey(name);
        bool Image(string name, int width, int height)
        {
            var game = Helper.GameContent;
            if (!game.DoesAssetExist<Microsoft.Xna.Framework.Graphics.Texture2D>(game.ParseAssetName(name)))
                return false;
            var image = game.Load<Microsoft.Xna.Framework.Graphics.Texture2D>(name);
            return !image.IsDisposed && image.Width == width && image.Height == height;
        }
        Check("lycanglass.CP.JCR", "cola", () =>
            ObjectExists("lycanglass.CP.JCR_DoctorJo") && ObjectExists("lycanglass.CP.JCR_JojaColaAMPED"));
        Check("moonslime.MultipleConstructionOrders.CP", "workers", () =>
            Image("Mods/moonslime.MultipleConstructionOrders/textures",64,32));
        Check("moonslime.ManaBarApi.CP", "mana-images", () =>
            Image("Mods/moonslime.ManaBarApi/textures",12,56) && Image("Mods/moonslime.ManaBarApi/manaSymbol",10,10));
        Check("JohnPeters.DiagonalSprinklerCP", "sprinkler", () =>
            ObjectExists("JohnPeters.DiagonalSprinkler") && Recipe("JohnPeters.CraftDiagonalSprinkler"));
        Check("slimerrain.grainsoverhullcp", "barley", () =>
            ObjectExists("slimerrain.grainsoverhullcp_Barley_Seeds") &&
            Load<CropData>("Data/Crops").ContainsKey("slimerrain.grainsoverhullcp_Barley_Seeds"));
        Check("moonslime.Bibliocraft.CP", "printing-press", () =>
            BigItem("moonslime.Bibliocraft.Letterpress_Workstation"));
        Check("JohnPeters.CraftableDiagonalFloorsCP", "diagonal-floor", () =>
            Recipe("JohnPeters.CraftWoodFloor_NW") && ObjectExists("JohnPeters.WoodFloor_NW"));
        Check("Frostiverse.DeluxeAutoPetter.CP", "petter", () =>
            BigItem("Frostiverse.DeluxeAutoPetter.DeluxeAutoPetter") && Recipe("Deluxe Auto-Petter"));
        Check("NormanPCN.CraftingRecipies", "shard", () =>
            Recipe("Prismatic Shard") && Recipe("Transmute(Ir)"));
        Check("DH.BuffCrops.BuffCropDataPack", "crop-icon", () =>
            Image("Mods/DecidedlyHuman/BuffCrops/CropBuffImage",16,16));
        Check("GlitchedDeveloper.CP.TerrariaBosses", "ore", () =>
            ObjectExists("GlitchedDeveloper.TerrariaBosses_CrimtaneOre") &&
            ObjectExists("GlitchedDeveloper.TerrariaBosses_DemoniteOre"));
        Check("BarleyZP.SpringerSpaniel", "dog", () =>
            Load<StardewValley.GameData.Pets.PetData>("Data/Pets")["Dog"].Breeds
                .Any(b => b.Id == "BarleyZP.SpringerSpaniel.Spaniel" && b.CanBeAdoptedFromMarnie));
        Check("moonslime.ArchaeologySkill.CP", "archaeology", () =>
            Recipe("moonslime.Archaeology.preservation_chamber"));
        Check("neroyuki.rlvalleycpitems", "canteen", () =>
            ObjectExists("neroyuki.rlvalleycpitems_Canteen"));
        Check("moonslime.LuckSkill.CP", "slots", () =>
            Recipe("moonslime.Luck.slots_copper"));
        Check("selph.SimpleFlowerMead", "mead-name", () =>
            Load<string>("Strings/Objects").ContainsKey("selph.FlavoredMead.name"));
        Check("JohnPeters.SpeedBobberCP", "bobber", () =>
            ObjectExists("JohnPeters.SpeedBobber") && Recipe("JohnPeters.CraftSpeedBobber"));
        Check("moonslime.AthleticSkill.CP", "farm-warp", () =>
            Recipe("moonslime.Athletic.warp_totem:_farm"));
        Check("AlphaMeece.CP.SkillRings", "forage-ring", () =>
            Recipe("AlphaMeece.SkillRings_Foraging1Recipe") && ObjectExists("AlphaMeece.SkillRings_ForagingRing1"));
        Check("AlphaMeece.CP.GluttonyRing", "peckish", () =>
            ObjectExists("AlphaMeece.GluttonyRing_PeckishRing"));
        Check("ThatBritishMo.Stairdew.CP", "stairs", () =>
            new[] { "Copper", "Steel", "Gold", "Iridium" }.All(metal => {
                string item = "ThatBritishMo.Stairdew.CP_" + metal + "Staircase";
                return BigItem(item) &&
                    Load<string>("Data/CraftingRecipes").TryGetValue(metal + " Staircase",out string? recipe) &&
                    recipe.Contains("/(BC)" + item + "/",StringComparison.Ordinal);
            }));
        Check("jibb.tradegalaxyweapons", "trade", () =>
            Load<StardewValley.GameData.Shops.ShopData>("Data/Shops")["AdventureShop"].Items
                .Any(item => item.Id == "jibb.tradegalaxyweapons.TradeSwordForDagger" && item.TradeItemId == "(W)4"));
        Check("Esca.CustomTrackerCP", "tracker", () =>
            Image("LooseSprites/CustomTracker",12,12) && Image("LooseSprites/CustomTrackerForageBG",16,16));
        Check("moonslime.PoisonBarAPI.CP", "poison", () =>
            Image("Mods/moonslime.PoisonBarApi/poisonSymbol",10,10));
        Check("JohnPeters.PendingSecretNotesCP", "note", () =>
            Image("Mods/JohnPeters.PendingSecretNotesCP/PendingNoteOrScrap",32,16));

        Check("rsjww.BetterStormLightning","storm-totems",() =>
            ObjectExists("rsjww.BetterStormLightning.LightningTotem") &&
            ObjectExists("rsjww.BetterStormLightning.StormTotem"));
        Check("NCarigon.RabbitsHaveBabies","rabbit-pregnancy",() =>
            Load<FarmAnimalData>("Data/FarmAnimals")["Rabbit"].CanGetPregnant);
        Check("MindMeltMax.PiggyBank","piggy-bank",() =>
            BigItem("MindMeltMax.PiggyBank") && Load<string>("Data/CraftingRecipes").ContainsKey("Piggy Bank"));
        Check("Guniism.GuniismUnicycle","unicycle",() =>
            ObjectExists("Guniism.GuniismUnicycle_GuniismUnicycle"));
        Check("TheMightyAmondee.Pravoloxinone","drink",() => {
            const string key = "TheMightyAmondee.Pravoloxinone_Pravoloxinone";
            return ObjectExists(key) && Load<ObjectData>("Data/Objects")[key].IsDrink;
        });
        Check("MindMeltMax.ParrotPerch","perch",() =>
            BigItem("MindMeltMax.ParrotPerch.Perch") &&
            Load<string>("Data/CraftingRecipes").ContainsKey("MindMeltMax.ParrotPerch.Perch"));
        Check("Kronosta.TypableBooks","journals",() =>
            ObjectExists("Kronosta.TypableBooks_Journal") && ObjectExists("Kronosta.TypableBooks_JournalSigned"));
        Check("Goldenrevolver.MushroomRancher","incubator",() =>
            BigItem("Goldenrevolver.MushroomRancher.MushroomIncubator"));
        Check("mistyspring.GreenRainTotem","rain-totem",() => ObjectExists("mistyspring.GreenRainTotem"));
        Check("MindMeltMax.QualityBait","silver-bait",() =>
            Load<string>("Data/CraftingRecipes").ContainsKey("Bait (Silver)"));
        Check("vincebel.YearRoundCrops","parsnip-seasons",() =>
            Load<CropData>("Data/Crops")["472"].Seasons.Distinct().Count() == 4);
        Check("MindMeltMax.SharedCCRewards","bundle-mail",() =>
            Load<string>("Data/mail").Keys.Any(id => id.StartsWith("CC_Shared_Reward_",StringComparison.Ordinal)));
        Check("MeGustanLasOtakusHondurenas.RotateBuildings","rotated-coop",() => {
            var data = Load<BuildingData>("Data/Buildings");
            return new[]{"_l","_b","_r"}.All(s => data.ContainsKey("Coop" + s) && data.ContainsKey("Barn" + s));
        });
        Check("MindMeltMax.CAF","craft-types",() =>
            Helper.GameContent.DoesAssetExist<Dictionary<string, string>>(
                Helper.GameContent.ParseAssetName("MindMeltMax.CAF/CraftResultTypes")) &&
            Load<string>("MindMeltMax.CAF/CraftResultTypes") != null);
        Check("shivaGuy.BetterTrashCan","gold-recovery",() => {
            // Query a scratch item without discarding anything. Restore the
            // farmer's upgrade even if another mod throws during the query.
            var player = Game1.player;
            var oldLevel = player.trashCanLevel;
            try
            {
                player.trashCanLevel = 4;
                var item = (StardewValley.Object)ItemRegistry.Create("(O)24",3);
                int sell = item.sellToStorePrice(-1L);
                return sell > 0 && Utility.getTrashReclamationPrice(item,player) == 3 * sell;
            }
            finally { player.trashCanLevel = oldLevel; }
        });

        Check("selph.WhiteCoconuts","coconut-white",() =>
            Load<ObjectData>("Data/Objects")["88"].ContextTags.Contains("color_white"));
        Check("GZhynko.CP.Pufferfish_Chickens","egg-item",() =>
            ObjectExists("GZhynko.PufferfishChickens_PufferfishEgg"));
        Check("kanto.MagicAtlasCP","atlas-item",() => ObjectExists("ragdollkb.MagicAtlas"));
        Check("spacechase0.MoreRingsCP","ring-items",() =>
            ObjectExists("Ring_of_Wide_Nets") && ObjectExists("Ring_of_Regeneration"));
        Check("Jibb.RecycleJojaCola","recycling-rule",() => Output("(BC)20","JojaCola"));
        Check("Rafia.SmeltLuckyRings","furnace-rule",() => Output("(BC)13","Rafia.SmeltRings.LuckyRing"));
        Check("TechnicalityCreations.QiFruitRegrowth","qi-fruit-regrows",() =>
            Load<CropData>("Data/Crops")["890"].RegrowDays > 0);
        Check("gellingly.IndoorPigs","pig-overnight",() => {
            var pig = Load<FarmAnimalData>("Data/FarmAnimals")["Pig"];
            return pig.CanEatGoldenCrackers && pig.HarvestType.ToString() == "DropOvernight";
        });
        Check("smallfire.CookingShowdown","npc-data",() => Load<CharacterData>("Data/Characters").ContainsKey("SmallFire"));
        Check("jennisimone.ExpandedWitch","witch-data",() =>
            Load<CharacterData>("Data/Characters").ContainsKey("jennisimone.ExpandedWitch_Hazel"));
        Check("Goldenrevolver.ForageSurvivalBurger","seasonal-recipes",() => {
            var recipes = Load<string>("Data/CraftingRecipes");
            return recipes.ContainsKey("Survival Burger (Sp)") && recipes.ContainsKey("Survival Burger (Su)");
        });
        Check("Arannya.Weapons.Boomerangs.CP","boomerang-data",() =>
            Load<WeaponData>("Data/Weapons").ContainsKey("Arannya.Weapons.Boomerangs.WoodenBoomerang"));
        Check("JohnPeters.PublicAccessTVCP","railroad-event",() =>
            Load<string>("Data/Events/Railroad").ContainsKey("79400101/n kdau.never"));
        Check("mouse.moremapseats","chair-tile",() =>
            Load<string>("Data/ChairTiles").ContainsKey("spring_outdoorsTileSheet/19/10"));

        // Keep regular matrix runs passive. Only controlled, isolated profiles
        // opt into gameplay probes. The same assertions run on both launches.
        if (token == "controlfarm" || token.StartsWith("trial", StringComparison.Ordinal))
        {
            CheckTranspilers(Check);
            CheckConstructorEffects(Check);
            CheckGameEffects(Check);
            CheckPairBehaviors(Check);
            CheckFieldBehaviors(Check);
            CheckOceanBehaviors(Check);
            CheckExtraBehaviors(Check);
            CheckFieldMoreBehaviors(Check);
            CheckOrchardFieldBehaviors(Check);
            CheckOceanMoreBehaviors(Check);
            if (token == "controlfarm" || token.StartsWith("trialplay", StringComparison.Ordinal))
            {
                CheckFieldActions(Check);
                CheckFieldEvents(Check);
                CheckOceanEvents(Check);
                CheckWaterActions(Check);
                CheckCalciferBehavior(Check);
            }
            if (token is "trialorchard" or "controlfarm") CheckOrchardBehaviors(Check);
            Check("ofts.jojaExp", "jpad-item-and-texture", () =>
            {
                if (!ItemRegistry.Exists("(T)ofts.jojaExp.item.jpad")) return false;
                var image = Game1.content.Load<Microsoft.Xna.Framework.Graphics.Texture2D>("JojaExp/assets/JPad");
                return !image.IsDisposed && image.Width >= 16 && image.Height >= 16;
            });
        }
    }
}
