using StardewValley;
using Water = StardewModdingAPI.Framework.ModLoading.RadianceScreenSpaceCompatibility;

internal static class ProjectedWaterChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var desert = new GameLocation();
        Game1.currentLocation = desert;
        void Expect(bool projected, string scenario)
        {
            foreach (var requested in new[] { true, false })
            {
                float fade = .75f;
                bool allowed = requested && !projected;
                check(Water.AllowPlanarWater(requested) == allowed, scenario + " animation");
                check(Water.AllowPlanarMask(requested, ref fade) == allowed, scenario + " mask");
                check(fade == (projected ? 0f : .75f), scenario + " residual fade");
            }
        }
        Expect(false, "Radiance alone");
        Water.NoteProjection(true);
        Expect(true, "projected shore");
        Game1.currentLocation = new GameLocation();
        Expect(false, "warp during the same tick");
        Game1.currentLocation = desert;
        Game1.ticks++;
        Expect(false, "no projection on the next draw");
        Water.NoteProjection(true);
        Expect(true, "perspective re-enabled");
        Water.NoteProjection(false);
        Expect(false, "disabled or failed projection");
        Game1.currentLocation = null;
        Water.NoteProjection(true);
        Expect(false, "return to title");
        Water.NoteProjection(false);
    }
}

// Test-only stand-ins for the game state and batch type used by the adapter.
namespace StardewValley
{
    public class GameLocation { }
    internal static partial class Game1
    {
        internal static System.Random random = new(1);
        internal static int ticks;
        internal static GameLocation? currentLocation;
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public class SpriteBatch
    {
        public void End() => throw new InvalidOperationException("Water policy cannot submit a batch");
    }
}
