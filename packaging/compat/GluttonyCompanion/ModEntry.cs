using System.Security.Cryptography;
using HarmonyLib;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buffs;
using StardewValley.GameData.Shops;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace StarDuo.GluttonyCompanion;

// This is a separately installed extension. The reviewed mod has an empty
// Entry, so none of the progression rules below can be attributed to its author.
public sealed class ModEntry : Mod
{
    private const string Core = "AlphaMeece.GluttonyRing";
    private const string Companion = "StarDuo.GluttonyCompanion";
    private const string FoodKey = Companion + "/Foods";
    private const string Boost = Companion + "/Growth";
    private static readonly string[] Ids = {
        Core + "_PeckishRing", Core + "_HungryRing", Core + "_StarvingRing",
        Core + "_RavenousRing", Core + "_GluttonousRing", Core + "_GluttonousRingTrue"
    };
    private static readonly int[] Threshold = { 0, 1, 3, 6, 10, 15 };
    private sealed record Meal(Farmer Owner, Ring Equipped, SObject Food, int Stack);
    private static Meal? pending;
    private static bool enabled;

    public override void Entry(IModHelper helper)
    {
        helper.Events.GameLoop.GameLaunched += (_, _) =>
        {
            if (!ReviewedBuild())
            {
                Monitor.Log("没有检测到已核对的暴食戒指空入口和配套包，成长补充保持关闭。", LogLevel.Warn);
                return;
            }
            var h = new Harmony(Companion);
            HarmonyMethod Handler(string name) => new(typeof(ModEntry), name);
            h.Patch(AccessTools.Method(typeof(Farmer), "eatHeldObject", Type.EmptyTypes),
                Handler(nameof(StartMeal)), Handler(nameof(VerifyConsumption)));
            h.Patch(AccessTools.Method(typeof(Farmer), "doneEating", Type.EmptyTypes),
                Handler(nameof(Completing)), Handler(nameof(FinishMeal)));
            h.Patch(AccessTools.DeclaredMethod(typeof(Ring), "onEquip", new[] { typeof(Farmer) }),
                postfix: Handler(nameof(Equipped)));
            h.Patch(AccessTools.DeclaredMethod(typeof(Ring), "onUnequip", new[] { typeof(Farmer) }),
                postfix: Handler(nameof(Removed)));
            helper.Events.Content.AssetRequested += Stock;
            helper.Events.GameLoop.SaveLoaded += (_, _) => { pending = null; Refresh(Game1.player); };
            helper.Events.GameLoop.DayStarted += (_, _) => { pending = null; Refresh(Game1.player); };
            helper.Events.GameLoop.ReturnedToTitle += (_, _) => pending = null;
            enabled = true;
        };
    }

    private bool ReviewedBuild()
    {
        var info = Helper.ModRegistry.Get(Core);
        if (info?.Manifest.Version.ToString() != "1.0.0" ||
            Helper.ModRegistry.Get("AlphaMeece.CP.GluttonyRing")?.Manifest.Version.ToString() != "1.0.0" ||
            AccessTools.Property(info.GetType(), "Mod")?.GetValue(info) is not IMod mod) return false;
        // Match the original file, not an assembly after SMAPI's runtime rewrites.
        string path = Path.Combine(mod.Helper.DirectoryPath, "GluttonyRing.dll");
        if (!File.Exists(path)) return false;
        using var file = File.OpenRead(path);
        using var hash = SHA256.Create();
        return Convert.ToHexString(hash.ComputeHash(file)) is
            "6F001290B23C8DF554812FBBE2B8B26096C688F612BE9731728DE4F7DC927A2D" or
            "17E98F4826527B9923FCD1868A8E485BA4D1EA6F7E084873143707B5C8971F4B";
    }

    private static void Stock(object? sender, AssetRequestedEventArgs e)
    {
        if (!e.NameWithoutLocale.IsEquivalentTo("Data/Shops")) return;
        e.Edit(asset =>
        {
            if (!asset.AsDictionary<string, ShopData>().Data.TryGetValue("SeedShop", out var shop)) return;
            string item = "(O)" + Ids[0];
            if (!shop.Items.Any(x => x.Id == Companion || x.ItemId == item))
            {
                // Pierre can apply his shop's markup to non-seed merchandise.
                // Only our own listing has a fixed final price.
                shop.Items.Add(new ShopItemData
                {
                    Id = Companion, ItemId = item, Price = 500, Condition = "!IS_MULTIPLAYER",
                    IgnoreShopPriceModifiers = true, ApplyProfitMargins = false
                });
            }
        });
    }

    private static int Tier(Ring? ring) => ring?.GetType() == typeof(Ring) && ring.Stack == 1
        ? Array.IndexOf(Ids, ring.ItemId) : -1;
    private static bool Local(Farmer who) => enabled && !Context.IsMultiplayer &&
        Context.IsWorldReady && who.IsLocalPlayer && ReferenceEquals(who, Game1.player);

    private static void StartMeal(Farmer __instance, out Meal? __state)
    {
        __state = null;
        if (!Local(__instance)) return;
        pending = null;
        if (__instance.isEating || Game1.eventUp || __instance.ActiveObject is not { Edibility: > 0 } food ||
            food.QualifiedItemId == "(O)434" || food.QualifiedItemId.Contains(',') || food.Stack < 1) return;
        var left = __instance.leftRing.Value;
        var right = __instance.rightRing.Value;
        var ring = Tier(left) is >= 0 and < 5 ? left : Tier(right) is >= 0 and < 5 ? right : null;
        if (ring != null) __state = new Meal(__instance, ring, food, food.Stack);
    }

    private static void VerifyConsumption(Farmer __instance, Meal? __state)
    {
        // Require a real, single vanilla consumption, not just an animation,
        // a cancelled prompt or a scripted eatObject call.
        if (__state is not { } m || !__instance.isEating || !ReferenceEquals(__instance.itemToEat, m.Food)) return;
        bool used = m.Stack == 1 ? !__instance.Items.Any(x => ReferenceEquals(x, m.Food))
                                : m.Food.Stack == m.Stack - 1;
        if (used) pending = m;
    }

    private static void Completing(Farmer __instance, out Meal? __state)
    {
        __state = null;
        if (pending is not { } m || !ReferenceEquals(m.Owner, __instance)) return;
        pending = null;
        if (Local(__instance) && __instance.isEating && ReferenceEquals(__instance.itemToEat, m.Food) &&
            __instance.mostRecentlyGrabbedItem != null) __state = m;
    }

    private static void FinishMeal(Farmer __instance, Meal? __state)
    {
        if (__state is not { } m || __instance.isEating || !Local(__instance)) return;
        var slot = ReferenceEquals(__instance.leftRing.Value, m.Equipped) ? __instance.leftRing : __instance.rightRing;
        if (!ReferenceEquals(slot.Value, m.Equipped)) return;
        int level = Tier(m.Equipped);
        if (level < 0 || level >= Threshold.Length - 1) return;
        var known = m.Equipped.modData.TryGetValue(FoodKey, out string? text)
            ? text.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
        if (known.Count >= Threshold[^1] || known.Contains(m.Food.QualifiedItemId)) return;
        known.Add(m.Food.QualifiedItemId);
        string history = string.Join(",", known);
        if (known.Count < Threshold[level + 1])
        {
            m.Equipped.modData[FoodKey] = history;
            return;
        }
        if (ItemRegistry.Create("(O)" + Ids[level + 1], allowNull: true) is not Ring next ||
            Tier(next) != level + 1) return;
        foreach (var pair in m.Equipped.modData.Pairs) next.modData[pair.Key] = pair.Value;
        next.modData[FoodKey] = history;
        next.Quality = m.Equipped.Quality;
        __instance.Equip(next, slot);
        Game1.addHUDMessage(new HUDMessage(next.DisplayName + "  ·  攻击 +" + (level + 1)));
    }

    private static void Equipped(Ring __instance, Farmer __0)
    {
        if (Tier(__instance) >= 0) Refresh(__0);
    }

    private static void Removed(Ring __instance, Farmer __0)
    {
        if (Tier(__instance) < 0) return;
        if (ReferenceEquals(__instance, pending?.Equipped)) pending = null;
        Refresh(__0, __instance);
    }

    private static void Refresh(Farmer who, Ring? removing = null)
    {
        if (!Local(who)) return;
        int Power(Ring? ring) => ReferenceEquals(ring, removing) ? -1 : Tier(ring);
        int level = Math.Max(Power(who.leftRing.Value), Power(who.rightRing.Value));
        who.buffs.Remove(Boost);
        if (level < 1) return;
        var stats = new BuffEffects();
        stats.Attack.Value = level;
        who.buffs.Apply(new Buff(Boost, source: Companion, duration: Buff.ENDLESS, effects: stats,
            displayName: "暴食戒指", description: "攻击 +" + level));
    }
}
