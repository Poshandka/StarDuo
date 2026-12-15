using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // The paired pass uses disposable menus and only counts observable changes.
    // Hook-presence diagnostics remain limited to the separate reload run.
    private void CheckConstructorEffects(Action<string,string,Func<bool>>? behavior = null)
    {
        void Check(string id, string test, Func<bool> run)
        {
            if (behavior != null)
            {
                if (test is "collections-constructor" or "pond-constructor" or "pond-postfix") return;
                behavior(id, test, run);
                return;
            }
            try { Log($"feature {id} {test} {(run() ? "hit" : "miss")}"); }
            catch (Exception ex) { Log($"feature {id} {test} exception {ex.GetBaseException().GetType().Name}"); }
        }

        static MethodInfo? Handler(Type menu, string name) => menu.GetConstructors()
            .SelectMany(c => Harmony.GetPatchInfo(c)?.Postfixes.Select(p => p.PatchMethod)
                ?? Enumerable.Empty<MethodInfo>()).FirstOrDefault(m => m.Name == name);
        Check("RafiaBee.BiggerAutoGrabber", "chest-resize-and-release", () =>
        {
            var expanded = new Chest(true);
            expanded.modData["BiggerAutoGrabber/Capacity"] = "60";
            var menu = new ItemGrabMenu(new List<Item>(), false, true, null, null, null, null, sourceItem: expanded);
            var ordinary = new Chest(true);
            var next = new ItemGrabMenu(new List<Item>(), false, true, null, null, null, null, sourceItem: ordinary);
            return menu.ItemsToGrabMenu.inventory.Count == 60 && expanded.GetActualCapacity() == 60 &&
                next.ItemsToGrabMenu.inventory.Count == 36 && ordinary.GetActualCapacity() == 36;
        });
        Check("JollyLlama.PrismaticDinosaurMonster", "rex-name-and-other", () =>
        {
            // Test the actual detoured selector without spawning monsters.
            var method = AccessTools.DeclaredMethod(typeof(Monster), "StarDuoMonsterName");
            if (method == null) return false;
            string Get(string name) => (string)method.Invoke(null, new object[] { name, Vector2.Zero })!;
            if (Get("Green Slime") != "Green Slime") return false;
            for (int i = 0; i < 256; ++i)
                if (Get("Pepper Rex") == "JollyLlama.PrismaticDinosaur.Prismatic Pepper Rex") return true;
            return false;
        });
        Check("wrongcoder.TuneBobbers", "trap-bobber-factor", () =>
        {
            BobberBar Bar(List<string> tackle) => new("128", .5f, false, tackle, null, false, null, false);
            float plain = Bar(new()).distanceFromCatchPenaltyModifier;
            return plain > 0 && Math.Abs(Bar(new() { "(O)694" }).distanceFromCatchPenaltyModifier - plain * .75f) < .0001f;
        });
        Check("Poplinp.HatsOnAnimals", "hat-button", () =>
        {
            var animal = new FarmAnimal("White Chicken", 123, Game1.player.UniqueMultiplayerID);
            animal.modData["Poplinp.HatsOnAnimals.HatId"] = "0";
            var menu = new AnimalQueryMenu(animal);
            var handler = Handler(typeof(AnimalQueryMenu), "constructor_Postfix")!;
            if (handler == null) return false;
            return AccessTools.Field(handler.DeclaringType, "Buttons").GetValue(null)
                is ConditionalWeakTable<AnimalQueryMenu, ClickableTextureComponent> buttons && buttons.TryGetValue(menu, out _);
        });
        Check("JohnPeters.PendingSecretNotes", "collections-constructor", () =>
        {
            _ = new CollectionsPage(0, 0, 1024, 768);
            return Handler(typeof(CollectionsPage), "CollectionsPage_Constructor_Postfix") != null;
        });
        Check("NCarigon.BetterFishPonds", "pond-constructor", () =>
        {
            var pond = new FishPond(Vector2.Zero);
            pond.fishType.Value = "128";
            _ = new PondQueryMenu(pond);
            return Handler(typeof(PondQueryMenu), "Postfix_PondQueryMenu_ctor") != null;
        });
        Check("selph.Aquaponics", "pond-postfix", () =>
            Handler(typeof(PondQueryMenu), "PondQueryMenu_Constructor_Postfix") != null);
    }
}
