using HarmonyLib;
using System.Reflection;
using StardewValley;
using StardewValley.Locations;
using System.Reflection.Emit;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // IL-only diagnostics stay in the opt-in reload pass. The paired check
    // uses temporary objects and restores rules and bundle state in finally.
    private void CheckTranspilers(Action<string,string,Func<bool>>? behavior = null)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static MethodInfo? HelperCall(Type target, string method, int arity, string helper)
        {
            var source = target.GetMethods(flags).Single(m => m.Name == method
                && (arity < 0 || m.GetParameters().Length == arity));
            return PatchProcessor.GetCurrentInstructions(source).Where(i => i.opcode == OpCodes.Call)
                .Select(i => i.operand as MethodInfo).FirstOrDefault(call => call?.Name == helper);
        }

        static bool Calls(Type target, string method, int arity, string helper)
            => HelperCall(target, method, arity, helper) != null;

        void Check(string id, string name, Func<bool> run)
        {
            if (behavior != null)
            {
                if (name.EndsWith("-il", StringComparison.Ordinal)) return;
                behavior(id, name, run);
                return;
            }
            try { Log($"feature {id} {name} {(run() ? "hit" : "miss")}"); }
            catch (Exception ex) { Log($"feature {id} {name} exception {ex.GetBaseException().GetType().Name}"); }
        }

        Check("MindMeltMax.WinterPigs", "pig-behavior-il", () =>
            Calls(typeof(FarmAnimal), "behaviors", -1, "getAnimalCrackerMultiplier"));
        Check("MindMeltMax.WinterPigs", "weather-happiness-il", () =>
            Calls(typeof(FarmAnimal), "updateWhenNotCurrentLocation", -1, "updateHappiness"));
        Check("Kree.PassableFarmAnimals", "collision-il", () =>
            Calls(typeof(GameLocation), "isCollidingPosition", 10, "ShouldSkipAnimalCheck"));
        Check("BarleyZP.CTU", "conversation-il", () =>
            Calls(typeof(NPC), "checkForNewCurrentDialogue", 2, "CheckForNewCurrentDialogueHelper"));
        // Exercise the helper referenced by the actual patched IL, without
        // persisting a farm animal or changing the player's live dialogue.
        Check("MindMeltMax.WinterPigs", "cracker-multiplier", () =>
        {
            var fn = HelperCall(typeof(FarmAnimal), "behaviors", -1, "getAnimalCrackerMultiplier");
            if (fn == null) return false;
            var pig = new FarmAnimal("Pig", 123, Game1.player.UniqueMultiplayerID);
            var args = new object[] { pig };
            pig.hasEatenAnimalCracker.Value = false;
            if ((double)fn.Invoke(null, args)! != 1) return false;
            pig.hasEatenAnimalCracker.Value = true;
            return (double)fn.Invoke(null, args)! == 2;
        });
        Check("Kree.PassableFarmAnimals", "farmer-only", () =>
        {
            var fn = HelperCall(typeof(GameLocation), "isCollidingPosition", 10, "ShouldSkipAnimalCheck");
            if (fn == null) return false;
            var npc = Game1.getCharacterFromName("Abigail");
            return npc != null && (bool)fn.Invoke(null, new object[] { Game1.player })!
                && !(bool)fn.Invoke(null, new object[] { npc })!;
        });
        Check("BarleyZP.CTU", "fallback-dialogue", () =>
        {
            const string topic = "StarDuoQA_CTU";
            var fn = HelperCall(typeof(NPC), "checkForNewCurrentDialogue", 2, "CheckForNewCurrentDialogueHelper");
            if (fn == null) return false;
            var npc = Game1.getCharacterFromName("Abigail")!;
            var type = fn.DeclaringType!.Assembly.GetType("Conversation_Topic_Utilities.TopicRule", true)!;
            var rulesType = typeof(List<>).MakeGenericType(type);
            var load = typeof(Microsoft.Xna.Framework.Content.ContentManager).GetMethod("Load", new[] { typeof(string) })!;
            var rules = (System.Collections.IList)load.MakeGenericMethod(rulesType)
                .Invoke(Game1.content, new object[] { "BarleyZP.CTU/TopicRules" })!;
            var rule = Activator.CreateInstance(type)!;
            type.GetProperty("Id")!.SetValue(rule, topic);
            var lineType = type.GetNestedType("DefaultDialogueRule")!;
            var line = Activator.CreateInstance(lineType)!;
            lineType.GetProperty("Id")!.SetValue(line, "check");
            lineType.GetProperty("Dialogue")!.SetValue(line, "hello");
            ((System.Collections.IList)type.GetProperty("DefaultDialogueRules")!.GetValue(rule)!).Add(line);
            var original = new Dialogue(npc, "StarDuoQA_Existing", "existing");
            rules.Add(rule);
            try
            {
                return fn.Invoke(null, new object?[] { null, topic, npc }) is Dialogue d && d.TranslationKey == topic &&
                    ReferenceEquals(original, fn.Invoke(null, new object[] { original, topic, npc }));
            }
            finally { rules.Remove(rule); }
        });
        Check("NCarigon.OpenBundlesSooner", "one-bundle", () =>
        {
            var cc = (CommunityCenter)Game1.getLocationFromName("CommunityCenter");
            var count = typeof(CommunityCenter).GetMethod("numberOfCompleteBundles", flags)!;
            var note = typeof(CommunityCenter).GetMethod("shouldNoteAppearInArea", flags)!;
            if ((int)count.Invoke(cc, null)! != 0 || (bool)note.Invoke(cc, new object[]{ 5 })!) return false;
            // Complete exactly one bundle in the initial crafts room. The
            // vanilla bulletin board still requires three completed bundles.
            var pair = cc.bundles.Pairs.First(p => p.Key == 13);
            bool[] prior = pair.Value;
            try
            {
                cc.bundles[pair.Key] = Enumerable.Repeat(true, prior.Length).ToArray();
                return (int)count.Invoke(cc, null)! == 1 && (bool)note.Invoke(cc, new object[]{ 5 })!;
            }
            finally { cc.bundles[pair.Key] = prior; }
        });
    }
}
