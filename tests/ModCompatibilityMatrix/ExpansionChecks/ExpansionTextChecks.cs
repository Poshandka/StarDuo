using StardewModdingAPI.Framework.ContentManagers;
using StardewValley.GameData;

internal static class ExpansionTextChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string id = "FlashShifter.StardewValleyExpandedCP_SDVMagicalShoes";
        var translations = new Dictionary<string,string>
        {
            ["Music.MagicShoes"] = "track",
            ["Apples.RoommateDialogue.cs.010"] = "roommate",
            ["Jio.MarriageDialogue.funReturn_Jio.1-1"] = "first"
        };
        string? Get(string key) => translations.GetValueOrDefault(key);
        var tracks = new Dictionary<string, JukeboxTrackData>
        {
            [id] = new() { Name = "(no translation:Music.MagiclaShoes)" }
        };
        var existing = tracks[id];
        check(ExpansionText.Jukebox(tracks, Get) == 1 && tracks[id] == existing && existing.Name == "track"
            && ExpansionText.Jukebox(tracks, Get) == 0, "only fix track title, once");
        existing.Name = "user title";
        check(ExpansionText.Jukebox(tracks, Get) == 0 && existing.Name == "user title", "keep other music editor");
        const string first = "(no translation:Jio.MarriageDialogue.funReturn.Jio.1-1)";
        const string gift = "[Rafseazz.RSVCP_Arugula_Roll ItemB]#$b#another line";
        var rows = new Dictionary<string,string>
        {
            ["funReturn_Jio"] = first + gift,
            ["NPC.cs.4498"] = "(no translation:Apples.RoommateDialogue.cs.0010)",
            ["winter_14"] = "(no translation:Zayne.MarriageDialogue.winter_14)",
            ["winter_1"] = "winter"
        };
        check(ExpansionText.Jio(rows, _ => null) == 0 && ExpansionText.Jio(rows, _ => "authored") == 0
            && ExpansionText.Jio(rows, s => s.EndsWith("_Jio.1-1") ? "[item]" : null) == 0,
            "absent target, corrected author key, gift injection");
        check(ExpansionText.Jio(rows, Get) == 1 && rows["funReturn_Jio"] == "first" + gift
            && ExpansionText.Jio(rows, Get) == 0, "preserve the gift and next line");
        rows["funReturn_Jio"] = "translated" + gift;
        check(ExpansionText.Jio(rows, Get) == 0, "keep custom introduction");
        check(ExpansionText.Roommate(rows, Get) == 1 && rows["NPC.cs.4498"] == "roommate"
            && ExpansionText.Roommate(rows, Get) == 0, "only the missing roommate line");
        rows["NPC.cs.4498"] = "normal spouse";
        check(ExpansionText.Roommate(rows, Get) == 0 && rows["NPC.cs.4498"] == "normal spouse", "vanilla spouse");
        check(ExpansionText.Zayne(rows, _ => "authored") == 0 && ExpansionText.Zayne(rows, Get) == 1
            && !rows.ContainsKey("winter_14") && rows["winter_1"] == "winter", "only missing date defers to game");
        rows["winter_14"] = "holiday override";
        check(ExpansionText.Zayne(rows, Get) == 0 && rows["winter_14"] == "holiday override", "keep another pack's line");
        Console.WriteLine("PASS SVE jukebox and roommate, RSV gift and date fallback");
    }
}
