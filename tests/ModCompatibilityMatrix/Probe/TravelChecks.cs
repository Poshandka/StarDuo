using System.Collections;
using HarmonyLib;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using Microsoft.Xna.Framework.Graphics;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private static readonly (string Name, int X, int Y)[] TravelRoute =
    {
        ("FarmHouse",5,6), ("Farm",64,15), ("Town",44,60), ("Saloon",10,17), ("Town",44,60),
        ("Mountain",35,12), ("Tent",2,4), ("Mountain",35,12), ("Forest",88,20),
        ("Woods",30,16), ("Town",44,60), ("Saloon",10,17), ("Town",44,60),
        ("Mountain",35,12), ("Tent",2,4), ("Mountain",35,12), ("FarmHouse",5,6)
    };

    private GameMenu? travelMenu;
    private int menuFrame, menuPhase, leg, arrived, entered, maxFish;
    private bool Travel => token.StartsWith("travel", StringComparison.Ordinal);
    private bool HasRings => Helper.ModRegistry.IsLoaded("bcmpinc.WearMoreRings");

    // Exercise the frame between the last update and the Mod's MenuChanged.
    private void OpenLate()
    {
        if (stopped || menuPhase != 1 || Game1.activeClickableMenu != null) return;
        Game1.activeClickableMenu = travelMenu = new GameMenu();
        menuFrame = frames;
        menuPhase = 2;
        Log($"late menu pages={travelMenu.pages.Count} frame={frames}");
    }

    private object TravelMod(string id)
    {
        var entry = Helper.ModRegistry.Get(id) ?? throw new Exception("missing " + id);
        return AccessTools.Property(entry.GetType(), "Mod").GetValue(entry)!;
    }

    private bool MenuStep()
    {
        if (menuPhase == 0 || menuPhase == 4) return false;
        if (travelMenu == null || frames - menuFrame < 12) return true;
        const string page = "UIInfoSuite2.Options.ModOptionsPage";
        Require(travelMenu.pages.Count(v => v.GetType().FullName == page) == 1, "missing or duplicate options page");
        if (menuPhase == 2)
        {
            var suite = TravelMod("Annosz.UiInfoSuite2");
            var handler = AccessTools.Field(suite.GetType(), "_modOptionsPageHandler").GetValue(suite)!;
            var button = AccessTools.Field(handler.GetType(), "_modOptionsPageButton").GetValue(handler)!;
            Require(AccessTools.Property(button.GetType(), "Value").GetValue(button) != null, "missing options button");
            var inventory = (InventoryPage)travelMenu.pages[0];
            if (HasRings) CheckEquipment(inventory);
            AccessTools.Method(handler.GetType(), "ChangeToOurTab").Invoke(handler, new[] { travelMenu });
            menuFrame = frames;
            menuPhase = 3;
            return true;
        }
        Require(travelMenu.pages[travelMenu.currentTab].GetType().FullName == page, "options page not selected");
        Log($"options ready and rendered frames={frames - menuFrame}");
        Game1.exitActiveMenu();
        travelMenu = null;
        menuPhase = 4;
        return true;
    }

    private void CheckEquipment(InventoryPage? inventory)
    {
        var api = Helper.ModRegistry.GetApi("bcmpinc.WearMoreRings")!;
        var type = api.GetType();
        int count = (int)AccessTools.Method(type,"RingSlotCount").Invoke(api,null)!;
        Require(count == 6, "expected six rings with default settings");
        Ring? Get() => (Ring?)AccessTools.Method(type,"GetRing").Invoke(api,new object[] {count - 1});
        if (inventory != null)
        {
            Require(Get() == null, "expected empty extra slot");
            var icons = inventory.equipmentIcons;
            Require(icons.Count(icon => icon.name.StartsWith("Ring ", StringComparison.Ordinal)) == count &&
                icons.Any(icon => icon.name == "Boots") && icons.Any(icon => icon.name == "Hat"), "inventory icons");
            var center = icons.Single(icon => icon.name == "Ring 5").bounds.Center;
            inventory.performHoverAction(center.X, center.Y);
            int before = Game1.player.MagneticRadius;
            var ring = ItemRegistry.Create<Ring>("(O)519");
            Require(Game1.player.CursorSlotItem == null, "occupied cursor");
            Game1.player.CursorSlotItem = ring;
            void Click() => inventory.receiveLeftClick(center.X, center.Y);
            Click();
            Log($"slot 6 ring={Get()?.ItemId} worn={Game1.player.isWearingRing("519")} radius={before}->{Game1.player.MagneticRadius}");
            Require(Game1.player.CursorSlotItem == null && Get() == ring && Game1.player.isWearingRing("519") && Game1.player.MagneticRadius > before,
                "sixth ring has no effect");
            Click();
            Require(Game1.player.CursorSlotItem == ring && Get() == null && !Game1.player.isWearingRing("519") && Game1.player.MagneticRadius == before,
                "ring effect on removal");
            Click();
            Log("six ring icons, slot 6 equip and remove ok");
        }
        Require(Get()?.ItemId == "519" && Game1.player.isWearingRing("519"), "lost extra ring");
        Log("ring present " + (reloading ? "reload" : sleeping ? "overnight" : "equipped"));
    }

    private void CheckFish(string name)
    {
        var mod = TravelMod("shekurika.WaterFish");
        var managers = AccessTools.Field(mod.GetType(), "FishManagers").GetValue(null)!;
        var manager = AccessTools.Property(managers.GetType(), "Value").GetValue(managers)!;
        var tank = AccessTools.Field(manager.GetType(), "fishTank").GetValue(manager);
        if (tank != null)
        {
            int count = ((IList)AccessTools.Field(tank.GetType(), "tankFish").GetValue(tank)!).Count;
            maxFish = Math.Max(maxFish, count);
            Log($"visible fish {name} count={count}");
        }
        if (name == "Woods" && Helper.ModRegistry.IsLoaded("FlashShifter.StardewValleyExpandedCP"))
        {
            var sheet = Helper.GameContent.Load<Texture2D>("Maps/VFStatue");
            var map = Game1.currentLocation.Map;
            Require(sheet.Width == 32 && sheet.Height == 32 &&
                map.GetLayer("Buildings").Tiles[72,26]?.TileSheet.Id.Contains("VFStatue", StringComparison.OrdinalIgnoreCase) == true,
                "missing Visible Fish statue");
            Log("statue tile and image ok");
        }
    }

    private bool Visit()
    {
        if (leg >= TravelRoute.Length) return true;
        if (leg == 0 && menuPhase == 0) { menuPhase = 1; return false; }
        if (Game1.fadeToBlack || Game1.fadeIn || Game1.eventUp) return false;
        var target = TravelRoute[leg];
        Require(Game1.currentLocation.Name == target.Name, $"wanted {target.Name} got {Game1.currentLocation.Name}");
        if (arrived == 0) { arrived = frames; entered = ticks; }
        if (frames - arrived < 12 || ticks - entered < 22) return false;
        var map = Game1.currentLocation.Map;
        Require(map.GetLayer("Back") != null && map.TileSheets.Count > 0, "missing map");
        Log($"visited {leg} {target.Name} rendered={frames-arrived} heap={GC.GetTotalMemory(false) / 1048576}");
        if (leg == 0) Game1.timeOfDay = 1310;
        if (target.Name is "Town" or "Mountain" or "Forest" or "Woods") CheckFish(target.Name);
        if (++leg == TravelRoute.Length)
        {
            Require(maxFish > 0, "no visible fish spawned");
            return true;
        }
        target = TravelRoute[leg];
        arrived = 0;
        Log("warp " + target.Name);
        Game1.warpFarmer(target.Name, target.X, target.Y, false);
        return false;
    }
}
