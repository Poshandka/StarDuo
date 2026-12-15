using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Characters;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    // The first check independently verifies the original CP content.
    // The constructor test observes effects, not just patch registration.
    private void CheckSereneRegistration(Action<string,string,Func<bool>> check)
    {
        const string core = "PeacefulEnd.SereneGreenhouse";
        CheckPackMaps((id, name, action) => {
            if (id == core + ".CP") check(id, name, action);
        });
        check(core + ".CP", "expansion-tokens", () =>
        {
            // Sample one changed tile per stage on the actual CP-resolved
            // Back layer. Only change progress within this disposable check.
            var progress = Game1.MasterPlayer.mailReceived;
            var keys = Enumerable.Range(1, 3).Select(n => "SG_Treehouse_Expansion_" + n).ToArray();
            Require(!keys.Any(progress.Contains), "unexpected expansion already unlocked");
            bool Matches(int stage)
            {
                if (!RefreshPackContext()) return false;
                var map = Helper.GameContent.Load<xTile.Map>("Maps/Greenhouse");
                var layer = map.GetLayer("Back");
                if (layer == null || layer.LayerWidth != 50 || layer.LayerHeight != 50) return false;
                int? At(int x, int y) => layer.Tiles[x,y]?.TileIndex;
                Log($"serene stage={stage} back={At(26,4)},{At(5,9)},{At(16,9)}");
                return At(26,4) == (stage >= 1 ? 1121 : 405) &&
                    At(5,9) == (stage >= 2 ? 275 : 255) && At(16,9) == (stage >= 3 ? 353 : 351);
            }
            try
            {
                if (!Matches(0)) return false;
                for (int i = 0; i < keys.Length; i++)
                {
                    progress.Add(keys[i]);
                    if (!Matches(i + 1)) return false;
                }
            }
            finally
            {
                foreach (var key in keys) progress.Remove(key);
                RefreshPackContext();
            }
            return Matches(0);
        });
        check(core, "junimo-constructor", () =>
        {
            var ctor = AccessTools.Constructor(typeof(Junimo), new[] { typeof(Vector2), typeof(int), typeof(bool) });
            int count = Harmony.GetPatchInfo(ctor)?.Postfixes.Count(p => p.owner == core) ?? 0;
            var view = AccessTools.Field(typeof(Game1), "instanceGameLocation");
            var field = AccessTools.Field(typeof(Junimo), "color");
            Color Sample(int kind)
            {
                var junimo = new Junimo(Vector2.Zero, kind, false);
                return ((Netcode.NetColor)field.GetValue(junimo)!).Value;
            }
            var normal = new Color(160, 20, 220);
            var home = Game1.currentLocation;
            var room = Game1.getLocationFromName("Greenhouse");
            Require(home.Name == "FarmHouse" && room != null, "invalid greenhouse fixture");
            var a = Sample(5);
            var b = Sample(6);
            Require(a == Color.BlanchedAlmond && b == normal, "non-greenhouse color changed");
            var palette = new[] { Color.Red, Color.Goldenrod, Color.Yellow, Color.Lime,
                new Color(0,255,180), new Color(0,100,255), Color.MediumPurple, Color.Salmon, Color.White,
                Color.LimeGreen, Color.Orange, Color.LightGreen, Color.Tan, Color.GreenYellow, Color.LawnGreen,
                Color.PaleGreen, Color.Turquoise };
            var prior = view.GetValue(Game1.game1);
            try
            {
                view.SetValue(Game1.game1, room);
                Require(Game1.currentLocation.Name == "Greenhouse", "wrong viewed room");
                var first = Sample(5);
                var last = Sample(6);
                Log($"serene callbacks={count} house={a.PackedValue:X8},{b.PackedValue:X8} greenhouse={first.PackedValue:X8},{last.PackedValue:X8}");
                return count == 1 && palette.Contains(first) && palette.Contains(last);
            }
            finally { view.SetValue(Game1.game1, prior); }
        });
    }
}
