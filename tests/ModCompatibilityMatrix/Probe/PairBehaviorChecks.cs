using System.Reflection;
using StardewValley;
using StardewValley.GameData.Buildings;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // Test the item/pond/cue decisions separately from the constructor and
    // prefix diagnostics. Do not open menus or send a sound to the mixer.
    private void CheckPairBehaviors(Action<string, string, Func<bool>> check)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        Type? Entry(string id)
        {
            if (Helper.ModRegistry.Get(id) is not { } info) return null;
            return HarmonyLib.AccessTools.Property(info.GetType(), "Mod").GetValue(info)!.GetType();
        }

        check("NCarigon.BetterFishPonds", "rule-pond-quality", () =>
        {
            var type = Entry("NCarigon.BetterFishPonds");
            if (type == null) return false;
            var clamp = type.Assembly.GetType("BetterFishPonds.Patches", true)!.GetMethod("ClampQuality", flags)!;
            int Quality(int q) => (int)clamp.Invoke(null, new object[] { q })!;
            return Quality(-1) == 0 && Quality(1) == 1 && Quality(2) == 2 && Quality(3) == 4 && Quality(8) == 4;
        });
        check("selph.Aquaponics", "pond-upgrade", () =>
        {
            var types = Helper.GameContent.Load<Dictionary<string,BuildingData>>("Data/Buildings");
            return types.TryGetValue("selph.Aquaponics_AquaponicsFishPond", out var pond) &&
                   pond.Size.X == 5 && pond.Size.Y == 5 && pond.BuildCost == 15000 &&
                   pond.BuildMaterials.Any(m => m.ItemId == "(O)388" && m.Amount == 200);
        });
        check("JohnPeters.PendingSecretNotes", "rule-note-reward", () =>
        {
            var type = Entry("JohnPeters.PendingSecretNotes");
            if (type == null) return false;
            var method = type.Assembly.GetType("PendingSecretNotes.ObjectPatches", true)!
                .GetMethod("IsNotePending", flags)!;
            bool Pending(int n) => (bool)method.Invoke(null, new object[] { n })!;
            const string reward = "SecretNote16_done";
            var mail = Game1.player.mailReceived;
            if (mail.Contains(reward) || !Pending(16) || Pending(9999)) return false;
            try
            {
                mail.Add(reward);
                return !Pending(16);
            }
            finally { mail.Remove(reward); }
        });
        check("MindMeltMax.SoundsPatcher", "rule-sound-filter", () =>
        {
            var type = Entry("MindMeltMax.SoundsPatcher");
            if (type == null) return false;
            var config = type.GetField("IConfig", flags)!.GetValue(null)!;
            var sounds = (Dictionary<string,bool>)config.GetType().GetProperty("Sounds")!.GetValue(config)!;
            var rule = type.Assembly.GetType("SoundsPatcher.Patches", true)!.GetMethod("canPlaySound", flags)!;
            const string name = "StarDuoQA.UnplayedSound";
            bool CanPlay() => (bool)rule.Invoke(null, new object[] { name })!;
            if (sounds.ContainsKey(name) || !CanPlay()) return false;
            try
            {
                sounds.Add(name, true);
                if (CanPlay()) return false;
                sounds[name] = false;
                return CanPlay();
            }
            finally { sounds.Remove(name); }
        });
    }
}
