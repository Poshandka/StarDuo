#if PRECOMPILED_PC_CORE
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

// Registered after checkpoint restoration, with or without SMAPI. Inspect the
// world once per load. After a warp only the local player's landing needs checking.
internal sealed class MapCompatibility(Game game, Func<bool> ready, Func<MapRepairBackup>? capture = null) : GameComponent(game)
{
    // The phone HUD can inset this multiline notice without moving pickups or other mods' messages.
    internal sealed class Warning(string text) : HUDMessage(text, 12000f, false) { }

    private WeakReference<GameLocation>? lastLocation;
    private bool pendingLanding;
    private bool pendingScan = true;
    private MapRepair? repair;

    public override void Update(GameTime gameTime)
    {
        if (Game1.gameMode is Game1.titleScreenGameMode or Game1.loadingMode || Game1.currentLoader != null)
        {
            lastLocation = null;
            pendingLanding = false;
            pendingScan = true;
            repair = null;
            return;
        }
        try
        {
            var here = Game1.currentLocation;
            bool warping = Game1.locationRequest != null || Game1.isWarping;
            GameLocation? previous = null;
            if (lastLocation != null)
            {
                // Also detect same-map warps and instant transfers to a new instance.
                if (warping || (here != null && (!lastLocation.TryGetTarget(out previous) || here != previous)))
                    pendingLanding = true;
                if (!pendingLanding && !pendingScan && repair == null) return;
            }
            if (Game1.gameMode != Game1.playingGameMode || Game1.player == null ||
                here?.map == null || SaveGame.IsProcessing || warping ||
                Game1.fadeToBlack || Game1.eventUp || Game1.currentMinigame != null || !ready()) return;

            lastLocation ??= new(here);
            // Do not inspect a transient position or move anything under a menu.
            // Keep the same backup across a brief fade or an intervening warp.
            if (Game1.fadeToBlackAlpha > .01f || Game1.freezeControls || Game1.dialogueUp ||
                Game1.activeClickableMenu != null || Game1.player.UsingTool || Game1.player.isEating ||
                here.map.Layers.Count == 0) return;

            if (pendingLanding)
            {
                lastLocation.SetTarget(here);
                pendingLanding = false;
                CheckLanding(here, previous is FarmHouse && here is Farm);
            }
            if (pendingScan)
            {
                pendingScan = false;
                var bounds = Inspect();
                if (bounds.Skipped > 0)
                    Console.WriteLine($"[StarDuo map] skipped {bounds.Skipped} unavailable entries");
                if (bounds.Total == 0) return;
                Console.WriteLine($"[StarDuo map] outside map: farmhouse={bounds.Farmhouses}, characters={bounds.Characters}, buildings={bounds.Buildings}");
                bool zh = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.zh;
                if (!bounds.CanMove || Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer)
                {
                    Game1.addHUDMessage(new Warning(Format(bounds, zh)) { noIcon = true });
                    return;
                }
                repair = new MapRepair(bounds, zh, capture ?? MapRepairBackup.Capture);
            }
            if (repair != null && !repair.Update()) repair = null;
        }
        catch (Exception error)
        {
            repair = null;
            Console.WriteLine("[StarDuo map] check failed: " + error.GetType().Name);
        }
    }

    private static void CheckLanding(GameLocation here, bool leavingHouse)
    {
        var player = Game1.player;
        var from = MapBounds.StandingTile(player);
        var grid = here.map.Layers[0];
        if ((uint)from.X < grid.LayerWidth && (uint)from.Y < grid.LayerHeight &&
            (!leavingHouse || MapCharacterRepair.SafeExit(here, from.X, from.Y))) return;

        // Adjust only the live landing. No save, checkpoint, building, NPC or
        // permanent warp edits, even when there was no room to move the house.
        bool zh = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.zh;
        string report;
        if (Game1.multiplayerMode != Game1.singlePlayer || Game1.IsMultiplayer)
            report = zh ? "切图落点异常，请联系房主检查地图。" : "Unsafe landing. Ask the host to check the map.";
        else if (MapCharacterRepair.TryMove(here, player, landing: true))
        {
            var to = MapBounds.StandingTile(player);
            Console.WriteLine($"[StarDuo map] landing ({from.X},{from.Y}) -> ({to.X},{to.Y})");
            return;
        }
        else report = zh ? "无法安全落地，请检查地图 Mod 和障碍物。" :
            "No safe landing. Check the map mod and obstacles.";
        Console.WriteLine($"[StarDuo map] landing ({from.X},{from.Y}): {report}");
        Game1.addHUDMessage(new Warning(report) { noIcon = true, timeLeft = 4500f });
    }

    internal static MapBounds Inspect(MapBounds? beforeBackup = null)
    {
        var bounds = new MapBounds(beforeBackup);
        bounds.CheckFarmer(Game1.player, Game1.currentLocation);
        if (Game1.IsMultiplayer)
            foreach (var other in Game1.getOnlineFarmers())
                if (other != Game1.player && other.currentLocation is { } location)
                    bounds.CheckFarmer(other, location);

        var seen = new HashSet<GameLocation>(ReferenceEqualityComparer.Instance);
        bool Visit(GameLocation location)
        {
            if (location != null && seen.Add(location))
            {
                try { bounds.CheckLocation(location); }
                catch (Exception error) { Console.WriteLine("[StarDuo map] skipped location: " + error.GetType().Name); }
            }
            return true;
        }
        Visit(Game1.currentLocation); // A checkpoint can resume inside a generated mine.
        Utility.ForEachLocation(Visit, includeInteriors: true, includeGenerated: false);
        return bounds;
    }

    internal static string Format(MapBounds result, bool zh)
    {
        string title = zh ? "地图越界，保存前请核对地图 Mod 和配置。" : "Out of bounds. Check map mods before saving.";
        var lines = new List<string> { title };
        void Add(string label, int count, MapBounds.Example? example)
        {
            if (example == null) return;
            string map = (zh, example.Location) switch
            {
                (true, "Farm") => "农场",
                (true, "FarmHouse") => "农舍",
                _ => Short(example.Location)
            };
            string subject = example.Subject is { Length: > 0 } name ? " " + Short(name) : "";
            string more = count > 1 ? $" ×{count}" : "";
            lines.Add($"{label}{more}{subject} ({example.X},{example.Y}) · {map} {example.Width}×{example.Height}");
        }
        Add(zh ? "农舍" : "Farmhouse", result.Farmhouses, result.House);
        Add(zh ? "人物" : "Character", result.Characters, result.Person is { Subject: null } player
            ? player with { Subject = zh ? "玩家" : "Player" } : result.Person);
        Add(zh ? "建筑" : "Building", result.Buildings, result.Structure);
        return string.Join("\n", lines);

        static string Short(string? name) => string.IsNullOrWhiteSpace(name) ? "?" :
            new string(name.Where(c => c != '^' && !char.IsControl(c) && !char.IsSurrogate(c)).Take(14).ToArray());
    }
}
#endif
