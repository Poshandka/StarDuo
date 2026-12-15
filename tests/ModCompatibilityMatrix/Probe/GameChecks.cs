using HarmonyLib;
using Microsoft.Xna.Framework.Audio;
using StardewValley;
using StardewValley.GameData;
using StardewValley.Tools;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private void CheckGameEffects(Action<string,string,Func<bool>>? behavior = null)
    {
        void Check(string id, string test, Func<bool> run)
        {
            if (behavior != null)
            {
                if (test is "cue-prefix" or "decode-ogg") return;
                // API calls require a concrete instance. The landslide flag can
                // also be inspected in the unmodded control.
                behavior(id, test, () => (test == "landslide" || Helper.ModRegistry.IsLoaded(id)) && run());
                return;
            }
            try { Log($"feature {id} {test} {(run() ? "hit" : "miss")}"); }
            catch (Exception ex) { Log($"feature {id} {test} exception {ex.GetBaseException().GetType().Name}"); }
        }

        object Instance(string id)
        {
            var info = Helper.ModRegistry.Get(id)!;
            return AccessTools.Property(info.GetType(), "Mod").GetValue(info)!;
        }

        Check("Zamiel.ElevatorBellRemover", "decode-ogg", () =>
        {
            string path = DataLoader.AudioChanges(Game1.content)["crystal"].FilePaths.Single();
            if (!path.EndsWith("/assets/silent.ogg", StringComparison.OrdinalIgnoreCase)) return false;
            using var stream = File.OpenRead(path);
            using var sound = SoundEffect.FromStream(stream);
            return stream.CanRead && sound.Duration > TimeSpan.Zero;
        });
        Check("MindMeltMax.SoundsPatcher", "cue-prefix", () =>
        {
            var method = AccessTools.Method(typeof(Cue), "Play", Type.EmptyTypes);
            Game1.playSound("crystal");
            return Harmony.GetPatchInfo(method)?.Prefixes.Any(p => p.PatchMethod.Name == "PlayPrefix") == true;
        });
        Check("NCarigon.GardenPotOptions", "ancient-seeds-toggle", () =>
        {
            var target = Instance("NCarigon.GardenPotOptions");
            var config = AccessTools.Field(target.GetType(), "ModConfig").GetValue(target)!;
            var flag = AccessTools.Property(config.GetType(), "AllowAncientSeeds");
            var before = flag.GetValue(config);
            var rule = new PlantableRule { Id = "NoGardenPots", DeniedMessage = "AncientFruit",
                PlantedIn = PlantableRuleContext.GardenPot };
            try
            {
                flag.SetValue(config, false);
                if (!rule.ShouldApplyWhen(true)) return false;
                flag.SetValue(config, true);
                if (rule.ShouldApplyWhen(true)) return false;
                rule.DeniedMessage = "OtherCrop";
                return rule.ShouldApplyWhen(true);
            }
            finally { flag.SetValue(config, before); }
        });
        Check("lolmaj.AutoToolSelect", "select-axe", () =>
        {
            var target = Instance("lolmaj.AutoToolSelect");
            var player = Game1.player;
            int prior = player.CurrentToolIndex;
            int index = Enumerable.Range(0, 12).First(i => player.Items[i] is Axe);
            try
            {
                player.CurrentToolIndex = (index + 1) % 12;
                AccessTools.Method(target.GetType(), "SetTool").Invoke(null, new object[] { typeof(Axe), 12, 0 });
                return player.CurrentToolIndex == index;
            }
            finally { player.CurrentToolIndex = prior; }
        });
        Check("CrimsonIsStupid.ItemEverySecond", "one-drop", () =>
        {
            var target = Instance("CrimsonIsStupid.ItemEverySecond");
            var debris = Game1.currentLocation.debris;
            var before = debris.ToHashSet();
            try
            {
                AccessTools.Method(target.GetType(), "GenerateItem").Invoke(target, null);
                return debris.Count == before.Count + 1 && before.All(debris.Contains);
            }
            finally
            {
                foreach (var drop in debris.Where(d => !before.Contains(d)).ToArray())
                    debris.Remove(drop);
            }
        });
        Check("Darkmushu.MineOnDay1", "landslide", () =>
            Game1.player.mailReceived.Contains("landslideDone") && Game1.Date.TotalDays < 4);
    }
}
