using StardewValley;

namespace StarDuo.Tests.Matrix;

public sealed partial class MatrixProbe
{
    private int? fashionAppliedFrame;

    // Only the trialfashion copy of the disposable farm. Keep the overnight
    // outfit intact on disk: the second process must observe it before any set.
    private bool CheckFashionOutfit()
    {
        const string framework = "PeacefulEnd.FashionSense", pack = "Fishbloc.GrianFashion";
        if (fashionAppliedFrame is int first && frames - first < 2) return false;

        Require(Helper.ModRegistry.IsLoaded(pack), "Grian Fashion is not loaded");
        var api = Helper.ModRegistry.GetApi(framework) ?? throw new InvalidOperationException("Fashion Sense API unavailable");
        var getter = api.GetType().GetMethod("GetCurrentAppearanceId") ?? throw new MissingMethodException("GetCurrentAppearanceId");
        var slotType = getter.GetParameters()[0].ParameterType;
        var slots = new[] { "Shirt", "Shoes" };
        var outfit = new[] { pack + "/Shirt/Fisherman", pack + "/Shoes/MCC P23 - Shoes" };
        var prior = Path.Combine(branch, "prior-outfit");

        string Wearing(string slot)
        {
            var result = (KeyValuePair<bool,string>)getter.Invoke(api, new[] { Enum.Parse(slotType, slot), Game1.player })!;
            return result.Key ? result.Value : "";
        }
        void Wear(string slot, string id)
        {
            var method = (id.Length == 0 ? "Clear" : "Set") + slot + "Appearance";
            object[] args = { ModManifest };
            if (id.Length > 0)
            {
                var parts = id.Split('/', 3);
                Require(parts.Length == 3 && parts[1] == slot, "invalid appearance ID for " + slot);
                args = new object[] { parts[0], parts[2], ModManifest };
            }
            var action = api.GetType().GetMethod(method) ?? throw new MissingMethodException(method);
            Require(action.Invoke(api, args) is KeyValuePair<bool,string> { Key: true } && Wearing(slot) == id,
                "Fashion Sense did not apply " + method);
        }

        if (reloading || fashionAppliedFrame == null)
        {
            bool textures = false;
            CheckPackIntegrations((id, name, run) =>
            {
                if (id == pack && name == "fashion-textures") textures = run();
            });
            Require(textures, "missing or empty shirt/shoe pixels");
            Log($"feature {pack} fashion-textures hit");
        }
        if (!reloading && fashionAppliedFrame == null)
        {
            var previous = slots.Select(Wearing).ToArray();
            File.WriteAllLines(prior, previous);
            for (int i = 0; i < slots.Length; ++i)
            {
                // Require an observable change even if the fixture already wore the item.
                if (previous[i] == outfit[i]) Wear(slots[i], "");
                Wear(slots[i], outfit[i]);
            }
            Log("fashion applied");
            fashionAppliedFrame = frames;
            return false;
        }
        Require(slots.Select(Wearing).SequenceEqual(outfit), "shirt or shoes changed unexpectedly");
        if (reloading)
        {
            Log("fashion cold-loaded");
            var previous = File.ReadAllLines(prior);
            Require(previous.Length == slots.Length, "missing outfit snapshot");
            for (int i = 0; i < slots.Length; ++i) Wear(slots[i], previous[i]);
            Require(slots.Select(Wearing).SequenceEqual(previous), "outfit restore mismatch");
            Log("fashion restored in memory");
        }
        else if (!sleeping)
        {
            Log("fashion retained after render");
            return true;
        }
        else Log("fashion retained overnight");
        Log($"feature {framework} outfit-roundtrip hit");
        return true;
    }
}
