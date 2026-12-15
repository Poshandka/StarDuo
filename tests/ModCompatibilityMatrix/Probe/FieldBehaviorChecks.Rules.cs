using System.Reflection;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // rule-* is deliberately narrower than a gameplay check. Ask the actual
    // loaded mod to process positive and negative fixtures. This does not prove
    // the UI, input gesture or event which normally invokes that code.
    private void CheckFieldRules(Action<string,string,Func<bool>> check)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;
        void Rule(string id, string name, Func<object, Type, bool> test, string? owner = null)
        {
            check(id, "rule-" + name, () =>
            {
                var info = Helper.ModRegistry.Get(id);
                if (info == null) return false;
                var mod = HarmonyLib.AccessTools.Property(info.GetType(), "Mod")?.GetValue(info);
                if (mod == null) return false;
                var type = owner == null ? mod.GetType() : mod.GetType().Assembly.GetType(owner, true)!;
                return test(mod, type);
            });
        }
        static T Call<T>(object mod, Type t, string name, params object[] args)
        {
            var method = t.GetMethod(name, Any) ?? throw new MissingMethodException(t.Name, name);
            return (T)method.Invoke(method.IsStatic ? null : mod, args)!;
        }
        Rule("gellingly.AdjustBombSpeed", "bomb-speed", (mod,t) =>
        {
            bool Applies(string id) => Call<bool>(mod, t, "isBomb", ItemRegistry.Create(id));
            return !Applies("(O)388") && new[] { "(O)286", "(O)287", "(O)288" }.All(id =>
                Applies(id) && Call<float>(mod, t, "getMultiplier", ItemRegistry.Create(id)) == .5f);
        }, "AdjustBombSpeed.Patches");
        Rule("RafiaBee.BulkDerbyRewards", "golden-tag", (mod,t) =>
            Call<bool>(mod, t, "IsGoldenTag", ItemRegistry.Create("(O)TroutDerbyTag", allowNull:true)!) &&
            !Call<bool>(mod, t, "IsGoldenTag", ItemRegistry.Create("(O)388")),
            "BulkDerbyRewards.Framework.TroutDerbyPrizes");
        Rule("JohnPeters.CalendarBuffs", "buff-icon", (mod,t) =>
            Call<string>(mod,t,"GetSheetIndexFromIcon","45") == "45" &&
            Call<string>(mod,t,"GetTextureFromIcon","45") == "Maps\\Springobjects" &&
            Call<string>(mod,t,"GetSheetIndexFromIcon","Mods/Custom:19") == "19" &&
            Call<string>(mod,t,"GetTextureFromIcon","Mods/Custom:19") == "Mods/Custom");
        Rule("barteke22.CustomSpouseLocation", "spouse-tile", (mod,t) =>
            Call<Vector2>(mod,t,"TryGetVector2","Town / 24, 7") == new Vector2(24,7) &&
            Call<Vector2>(mod,t,"TryGetVector2","Town/invalid") == new Vector2(-9999f));
        Rule("MindMeltMax.FairyFix", "fairy-opt-out", (mod,t) =>
        {
            var crop = new Crop();
            var soil = new HoeDirt(0,crop);
            bool Blocked() => Call<bool>(mod,t,"shouldAvoidFairyGrowth",soil);
            if (Blocked()) return false;
            crop.modData["MindMeltMax.FairyFix/NoFairy"] = "true";
            return Blocked();
        }, "FairyFix.Patches");
        Rule("bpavol.hopper_extractor", "hopper-kind", (mod,t) =>
        {
            var chest = new Chest();
            bool Match() => Call<bool>(mod,t,"IsHopper",chest);
            if (Match()) return false;
            chest.SpecialChestType = Chest.SpecialChestTypes.AutoLoader;
            return Match();
        }, "HopperExtractor.Patches.ObjectPatches");
        Rule("chronohart.RentedToolsRefresh", "rental-exemption", (mod,t) =>
        {
            // Substitute an in-memory configuration without touching the original.
            var field = t.GetField("Config",Any)!;
            var old = field.GetValue(mod);
            var custom = Activator.CreateInstance(field.FieldType);
            field.FieldType.GetProperty("RentalFee")!.SetValue(custom, 125);
            field.FieldType.GetProperty("ApplyFeeToBasicLevel")!.SetValue(custom, false);
            try
            {
                field.SetValue(mod,custom);
                return Call<int>(mod,t,"GetToolRentalCost","CURRENT") == 125 &&
                       Call<int>(mod,t,"GetToolRentalCost","BASIC") == 0;
            }
            finally { field.SetValue(mod,old); }
        });
        Rule("Zamiel.VisibleArtifactSpots", "artifact-filter", (mod,t) =>
            Call<bool>(mod,t,"ShouldHighlightObject",ItemRegistry.Create("(O)590")) &&
            !Call<bool>(mod,t,"ShouldHighlightObject",ItemRegistry.Create("(O)388")));
        Rule("Esca.WaterproofItems", "floating-items", (mod,t) =>
        {
            var debris = new Debris();
            bool Floats(Debris.DebrisType kind)
            {
                debris.debrisType.Value = kind;
                return Call<bool>(mod,t,"IsAnItem",debris);
            }
            return Floats(Debris.DebrisType.OBJECT) && Floats(Debris.DebrisType.RESOURCE) &&
                   !Floats(Debris.DebrisType.NUMBERS);
        }, "WaterproofItems.Extensions");
        Rule("RafiaBee.CatchOfTheDay", "fish-window", (mod,t) =>
        {
            bool In(int time,int start,int end) => Call<bool>(mod,t,"IsTimeInWindow",time,start,end);
            return In(600,600,1200) && !In(1200,600,1200) && In(2330,2200,200) &&
                   In(100,2200,200) && !In(200,2200,200) && !In(1500,2200,200);
        }, "CatchOfTheDay.Framework.WeatherFishHud");
        Rule("DIGUS.CropTransplantMod", "garden-pot", (mod,t) =>
            Call<bool>(mod,t,"IsGardenPot",ItemRegistry.Create("(BC)62")) &&
            !Call<bool>(mod,t,"IsGardenPot",ItemRegistry.Create("(BC)12")) &&
            Call<bool>(mod,t,"IsTapper",ItemRegistry.Create("(BC)105")),
            "CropTransplantMod.TransplantController");
        Rule("violetlizabet.CustomizeWeddingAttire", "attire-color", (mod,t) =>
            Call<bool>(mod,t,"isValidColor",0,255,127) && !Call<bool>(mod,t,"isValidColor",0,256,0) &&
            !Call<bool>(mod,t,"isValidColor",32,127,-1), "CustomizeWeddingAttire.WeddingPatcher");
        Rule("Kree.EatUntilFull", "food-stack", (mod,t) =>
        {
            bool Food(string id,int count) => Call<bool>(mod,t,"IsEligibleFood",ItemRegistry.Create(id,count));
            return !Food("(O)24",1) && Food("(O)24",2) && !Food("(O)388",2);
        }, "EatUntilFull.Patches");
        Rule("Goldenrevolver.ObtainableCowboyBoots", "cowboy-hat", (mod,t) =>
            Call<bool>(mod,t,"IsCowboyHat",ItemRegistry.Create("(H)0")) &&
            Call<bool>(mod,t,"IsCowboyHat",ItemRegistry.Create("(H)33")) &&
            !Call<bool>(mod,t,"IsCowboyHat",ItemRegistry.Create("(H)50")), "ObtainableCowboyBoots.Patcher");
        Rule("kalik.Enchantment", "forge-choices", (mod,t) =>
        {
            var tool = (Tool)ItemRegistry.Create("(W)0");
            List<int> Choices() => Call<List<int>>(mod,t,"GetValidForgeEnchantmentsForTool",tool);
            if (!Choices().SequenceEqual(new[] {0,1,2,3,4,5})) return false;
            var forge = new StardewValley.Enchantments.EmeraldEnchantment();
            tool.enchantments.Add(forge);
            forge.SetLevel(tool,3);
            return Choices().SequenceEqual(new[] {1,2,3,4,5});
        });
        Rule("BarleyZP.ItemsHaveWeight", "stack-weight", (mod,t) =>
        {
            var method = t.GetMethod("TotalWeight",Any,null,new[] {typeof(IEnumerable<Item>)},null)!;
            Item bait = ItemRegistry.Create("(O)685",4);
            var milk = ItemRegistry.Create("(O)184",2);
            float Weight() => (float)method.Invoke(mod,new object[] {new[] {bait,milk}})!;
            if (Weight() != 6f) return false;
            bait.Stack = 2;
            return Weight() == 5f;
        });
        Rule("Typhe.MinecartIssues", "repair-day", (mod,t) =>
            Call<int>(mod,t,"GetAbsoluteDay") == Game1.Date.TotalDays &&
            Call<int>(mod,t,"GetSeasonIndex","summer") == 1 &&
            Call<int>(mod,t,"GetSeasonIndex","winter") == 3, "MinecartIssues.BreakdownManager");
        Rule("hinagiku1306.OutfitStudio", "dye-slider", (mod,t) =>
        {
            int Value(int x) => Call<int>(mod,t,"CalculateSliderValue",x,40,200);
            return Value(0) == 0 && Value(90) == 25 && Value(300) == 100 &&
                Call<int>(mod,t,"CalculateCursorX",25,40,200) == 90;
        }, "OutfitStudio.DyeColorManager");
        Rule("selph.ToggleItems", "cycle-form", (mod,t) =>
        {
            IList<string> forms = new[] {"(O)388","(O)StarDuo_Invalid_Form","(O)390"};
            bool Next(string from,string to)
            {
                object[] args = {from,forms,null!};
                return Call<bool>(mod,t,"TryGetNextForm",args) && (string?)args[2] == to;
            }
            return Next("(O)388","(O)390") && Next("(O)390","(O)388");
        });
        Rule("Goldenrevolver.AnimalsDie", "starvation-recovery", (mod,t) =>
        {
            var animal = new FarmAnimal();
            int Hunger(int fullness) => Call<int>(mod,t,"CalculateStarvation",animal,fullness);
            return Hunger(29) == 1 && Hunger(0) == 2 && Hunger(30) == 0;
        });
        Rule("TheFluffyRobot.AutoCropWatering", "watering-days", (mod,t) =>
        {
            var cfg = Activator.CreateInstance(t)!;
            var days = new[] { DayOfWeek.Monday, DayOfWeek.Friday };
            foreach (var day in Enum.GetValues<DayOfWeek>())
                t.GetProperty(day.ToString())!.SetValue(cfg,days.Contains(day));
            return Call<List<DayOfWeek>>(cfg,t,"GetDaysToWater").OrderBy(x => x).SequenceEqual(days);
        }, "EnergyConfiguration.ModConfig");
        Rule("AaronTaggart.AutoAnimalDoors", "door-time", (mod,t) =>
            Call<int>(mod,t,"GetTimePickerValueFromTime",600) == 0 &&
            Call<int>(mod,t,"GetTimePickerValueFromTime",1830) == 75 &&
            Call<int>(mod,t,"GetTimeFromTimePickerValue",75) == 1830, "AutoAnimalDoors.Menu.MenuRegistry");
        Rule("WhiteMind.AF", "fishing-speed", (mod,t) =>
            Call<float>(mod,t,"GetSpeed",2f,4f) == 4f && Call<float>(mod,t,"GetSpeed",2f,-4f) == -4f &&
            Call<float>(mod,t,"GetSpeed",2f,0f) == 0);
        Rule("MindMeltMax.ChestDisplays", "icon-item-types", (mod,t) =>
            Call<string>(mod,t,"IndexToQualifiedId","27",2,"",-1) == "(H)27" &&
            Call<string>(mod,t,"IndexToQualifiedId","516",4,"",-1) == "(O)516", "ChestDisplays.Utility.Utils");
        Rule("Digus.CustomKissingMod", "kiss-hearts", (mod,t) =>
        {
            var farmer = new Farmer();
            var npc = Game1.getCharacterFromName("Abigail");
            bool Passes(int points)
            {
                farmer.friendshipData[npc.Name] = new Friendship(points);
                return Call<bool>(mod,t,"HasRequiredFriendshipToKiss",farmer,npc);
            }
            return !Passes(1999) && Passes(2000);
        }, "CustomKissingMod.NPCOverrides");
        Rule("tylergibbs2.DefaultFarmer", "clothes", (mod,t) =>
            Call<List<string>>(mod,t,"GetValidPantsIds").SequenceEqual(Game1.pantsData
                .Where(p => p.Key == "0" || p.Value.CanChooseDuringCharacterCustomization).Select(p => p.Key)) &&
            Call<List<string>>(mod,t,"GetValidShirtIds").SequenceEqual(Game1.shirtData
                .Where(p => p.Key == "0" || p.Value.CanChooseDuringCharacterCustomization).Select(p => p.Key)),
            "DefaultFarmer.ClothingHelper");
        Rule("MindMeltMax.GeodePreview", "museum", (mod,t) =>
            Call<bool>(mod,t,"hasDonatedToMuseumOrNotDonatable",ItemRegistry.Create("(O)388")) &&
            !Call<bool>(mod,t,"hasDonatedToMuseumOrNotDonatable",ItemRegistry.Create("(O)80")), "GeodePreview.Patches");
        Rule("gellingly.KeepSpawningLadders", "ladder-distance", (mod,t) =>
        {
            var ladders = new HashSet<Vector2> { Vector2.Zero };
            return Call<bool>(mod,t,"closeToExistingLadder",ladders,new Vector2(7,7)) &&
                   !Call<bool>(mod,t,"closeToExistingLadder",ladders,new Vector2(8,0));
        });
        Rule("ChaosEnergy.LadderLocator", "node-location", (mod,t) =>
            Call<bool>(mod,t,"LocationHasNodes",Game1.getLocationFromName("Mountain")) &&
            !Call<bool>(mod,t,"LocationHasNodes",Game1.getFarm()));
        Rule("Darkmushu1.LootFilter", "block-weapon", (mod,t) =>
        {
            var type = t.GetMethod("IsBlockedByCategory",Any)!.GetParameters()[1].ParameterType;
            var filters = Activator.CreateInstance(type)!;
            type.GetProperty("Weapons")!.SetValue(filters,true);
            bool Blocked(string id) => Call<bool>(mod,t,"IsBlockedByCategory",ItemRegistry.Create(id),filters,mod);
            return Blocked("(W)0") && !Blocked("(O)388");
        }, "LootFilter.Patches.AddItemToInventoryBoolPatch");
        Rule("jhj0411jhj.MiniBarsText", "bars-gradient", (mod,t) =>
        {
            Color Shade(float amount) => Call<Color>(mod,t,"Interpolate",Color.Black,Color.White,amount);
            return Shade(0f) == Color.Black && Shade(1f) == Color.White && Shade(.5f).R is 127 or 128;
        }, "MiniBarsText.Framework.ColorHelper");
        Rule("freaksaus.preventenergyloss", "charged-tiles", (mod,t) =>
        {
            var who = new Farmer { FacingDirection = 1 };
            List<Vector2> Tiles(int power) => Call<List<Vector2>>(mod,t,"GetTilesAffected",Vector2.Zero,power,who);
            return Tiles(0).SequenceEqual(new[] { Vector2.Zero }) &&
                   Tiles(1).ToHashSet().SetEquals(new[] { Vector2.Zero, Vector2.UnitX, new Vector2(2,0) });
        }, "PreventEnergyLoss.ToolMethods");
        Rule("astro2617.SmartRangeOverlay", "circle", (mod,t) =>
        {
            var tiles = Call<IEnumerable<Vector2>>(mod,t,"GetCircularCoverage",Vector2.Zero,2f).ToHashSet();
            return tiles.Count == 9 && tiles.Contains(Vector2.One) && !tiles.Contains(new Vector2(2,0));
        });
        Rule("Jboss.VillagerCompass", "compass-bearing", (mod,t) =>
        {
            var npc = new NPC();
            float Bearing(Vector2 offset)
            {
                npc.Position = Game1.player.Position - offset;
                return Call<float>(mod,t,"CompassRotationTo",npc);
            }
            return Math.Abs(Bearing(Vector2.UnitY * 64)) < .001f &&
                   Math.Abs(Bearing(Vector2.UnitX * 64) + MathF.PI / 2) < .001f;
        }, "VillagerCompass.VillagerCompass");
        Rule("regnander.Accept-Help-Wanted-Quests-Automatically", "quest-hearts", (mod,t) =>
            Call<int>(mod,t,"GetMaximumFriendship","Abigail") == 8 &&
            Call<int>(mod,t,"GetMaximumFriendship","Robin") == 10);
        Rule("selph.ExtraFuelConfig", "fuel-stack", (mod,t) =>
        {
            var bag = new StardewValley.Inventories.Inventory();
            var stack = ItemRegistry.Create("(O)388",5);
            bag.Add(stack);
            bool Use(int count,bool dry) => Call<bool>(mod,t,"RemoveItemsFromInventory",bag,
                new List<string> { "388" },count,null!,dry);
            return Use(2,true) && stack.Stack == 5 && !Use(6,false) && stack.Stack == 5 &&
                   Use(2,false) && stack.Stack == 3;
        });
        check("CF.PermanentCellar", "cellar-entrances", () =>
        {
            var content = Helper.GameContent;
            bool Exit(string name, string expected) =>
                content.DoesAssetExist<xTile.Map>(content.ParseAssetName(name)) &&
                content.Load<xTile.Map>(name).Properties["CellarExit"].ToString() == expected;
            return Exit("Maps/FarmHouse_Cellar0","7 10") && Exit("Maps/FarmHouse_Cellar1","4 10 5 10");
        });
    }
}
