using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using StardewValley.GameData;
using StardewValley.GameData.Locations;
using StardewValley.GameData.FarmAnimals;

namespace StardewModdingAPI.Framework.ContentManagers;

// Applied to the final asset, not the source files. Only touch exact known
// values. An already corrected entry, including one from an old helper,
// must be a no-op. Audio starts are handled by the MonoGame queue.
internal static partial class ExpansionAssets
{
    internal static int Festival(IDictionary<string,string> data)
    {
        if (data.IsReadOnly || !data.TryGetValue("conditions",out var conditions)
            || conditions!="Custom_Ridgeside_RidgesideVillage/900 1800"
            || !data.TryGetValue("set-up",out var start) || start==null ||
            !start.Contains("/changeToTemporaryMap Custom_Ridgeside_RSVGathering/loadActors Set-Up/", StringComparison.Ordinal))
            return 0;
        // Observe the final actor lists rather than predicting quest progress. Keep
        // the original if an editor supplies Kiwi at any year or either stage.
        foreach (var (key,line) in data)
        {
            if(string.IsNullOrEmpty(line))continue;
            if (key.Contains("additionalCharacters",StringComparison.OrdinalIgnoreCase)
                && line.Split('/').Any(part=>part.TrimStart().StartsWith("Kiwi ",StringComparison.OrdinalIgnoreCase)))return 0;
            if ((key is "set-up" or "mainEvent") && line.Split('/').Any(part=>
                !part.StartsWith("animate Kiwi ",StringComparison.Ordinal) && part.Split(' ').Contains("Kiwi",StringComparer.OrdinalIgnoreCase)))return 0;
        }
        int changes=0;
        foreach(string key in new[]{"set-up","mainEvent"})
        {
            if(!data.TryGetValue(key,out var script)||string.IsNullOrEmpty(script))continue;
            string[] commands=script.Split('/');
            int load=Array.IndexOf(commands, key=="set-up"?"loadActors Set-Up":"loadActors MainEvent");
            if(load<0)continue;
            int index=Array.FindIndex(commands,load+1,x=>x.StartsWith("animate Kiwi false true 100 ",StringComparison.Ordinal));
            if(index<0)continue;
            // Keep command indices intact, including branches supplied by other editors.
            commands[index]="pause 1";
            data[key]=string.Join("/",commands);
            changes++;
        }
        return changes;
    }
    internal static int Stream(IDictionary<string, AudioCueData> cues, string packRoot)
    {
        int n=0;
        foreach(var (id,name) in TrackNames)
        {
            if(!cues.TryGetValue(id,out var row)||row==null||row.Id!=id||row.Category!="Music"||!row.Looped||
               row.FilePaths?.Count!=1||row.FilePaths[0] is not string file||
               !file.EndsWith("/Assets/Music/"+name,StringComparison.Ordinal)||!Path.IsPathFullyQualified(file)||!File.Exists(file))continue;
            string? root=Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(file)));
            if(root==null || !Path.IsPathFullyQualified(packRoot) || !String.Equals(Path.TrimEndingDirectorySeparator(packRoot),root,StringComparison.Ordinal) || !File.Exists(Path.Combine(root,"Data","Music.json"))||!File.Exists(Path.Combine(root,"manifest.json")))continue;

            if(row.StreamedVorbis)continue;
            row.StreamedVorbis=true;
            ++n;
        }
        return n;
    }
}

internal static partial class ExpansionAssets {
    private static readonly (string Cue,string File)[] TrackNames = {
        ("AlissaConcert","AlissaConcert.ogg"),
        ("AlissaVocals","AlissaVocals.ogg"),
        ("AlissaWithPiano","AlissaWithPiano.ogg"),
        ("YsaDance","YsaDance.ogg"),
        ("EmberNight","EmberNight.ogg"),
        ("WinterMountain","WinterMountain.ogg"),
        ("CaveDrip","CaveDrip.ogg"),
        ("AlissaSerenade","AlissaSerenade.ogg"),
        ("AweAmbience","AweAmbience.ogg"),
        ("HypeUpShutUp","HypeUpShutUp.ogg"),
        ("doremi","DoReMi.ogg"),
        ("JunePiano","JunePiano.ogg"),
        ("AlissaTheme","SweetNightingale.ogg"),
        ("CorineTheme","TreetopDawn.ogg"),
        ("DaiaTheme","EmbraceAfterDusk.ogg"),
        ("FlorTheme","CuriousHeart.ogg"),
        ("IanTheme","MailMeBackHome.ogg"),
        ("JericTheme","Playdate.ogg"),
        ("JioTheme","SelfWhispers.ogg"),
        ("KennethTheme","Tinkering.ogg"),
        ("MaddieTheme","SmilingTears.ogg"),
        ("PhilipTheme","SubtlyComfy.ogg"),
        ("ShiroTheme","BeforeAcceptance.ogg"),
        ("YsabelleTheme","Poise.ogg"),
        ("SeanTheme","Fidget.ogg"),
        ("KiarraTheme","SubtleGestures.ogg"),
        ("AntonTheme","Compunctious.ogg"),
        ("PaulaTheme","Compathy.ogg"),
        ("BlairTheme","GrownGuppy.ogg"),
        ("Satiety","Satiety.ogg"),
        ("Saliency","Saliency.ogg"),
        ("Daydreaming","Daydreaming.ogg"),
        ("Defending","Defending.ogg"),
        ("FallInRidgeside","FallInRidgeside.ogg"),
        ("AntonPaulaTheme","Companion.ogg"),
        ("SincereSteps","SincereSteps.ogg"),
        ("Delighting","Delighting.ogg"),
        ("InTuneWithYou","InTuneWithYou.ogg"),
    };
}

internal static class ExpansionVenue
{
    private const string Prefix="FlashShifter.StardewValleyExpandedCP_";
    private static readonly string[] Rooms={"Custom_ZCCC_MainHall","Custom_ZCCC_FoodCourt","Custom_ZCCC_Stage","Custom_ZCCC_VendorFloor"};
    internal static int Apply(IDictionary<string,LocationData> rows)
    {
        int n=0;
        foreach(string room in Rooms)
        {
            if(!rows.TryGetValue(room,out var data) || data?.Music==null)continue;
            foreach(var entry in data.Music)
            {
                if(entry?.Id!=Prefix+"MapMusic" || entry.Track!=Prefix+"ZuzuCity_Crowd_Ambience"
                    || !string.IsNullOrEmpty(entry.Condition))continue;
                entry.Track=Prefix+"ZCCC_Crowd_Ambience";
                n++;
            }
        }
        return n;
    }
}

internal static class ExpansionSchedules
{
    // A route changed by another pack must win. Match the entire unmodified
    // schedule, then derive the correction using only the installed content.
    private static bool Matches(string? raw, string hash) => !string.IsNullOrEmpty(raw) &&
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))) == hash;

    internal static int Apply(IDictionary<string,string> rows, bool susan)
    {
        if (!susan)
        {
            if (!rows.TryGetValue("fall_Thu", out string? entry) ||
                !Matches(entry, "C4586F574D6FE27B87059EFEE00B923EDCDF6DEE690417B6BB00BC13FA5FAE7C")) return 0;
            // The off-stage NPC cannot walk out of the backstage room. Use
            // the same zero-time placement as the preceding three weekdays.
            string first = entry.Split('/')[0];
            string[] cell = first.Split(' ');
            if (cell.Length != 5 || cell[0] != "610" || cell[1] != "Custom_ScarlettHouse") return 0;
            rows["fall_Thu"] = "0" + first.Substring(first.IndexOf(' ')) + "/" + entry;
            return 1;
        }

        int edits = 0;
        foreach (string key in new[] {"summer_10", "fall_10", "winter_10"})
        {
            if (!rows.TryGetValue(key, out var entry) || !Matches(entry, "AFF6DC8CD14657CB88632241FB091507D23026AC30309AB98539232AEB1B2151")) continue;
            var steps = entry.Split('/');
            int idx = Array.FindIndex(steps, step => step.StartsWith("1030 ", StringComparison.Ordinal));
            if (idx < 0) continue;
            string[] cell = steps[idx].Split(' ');
            if (cell.Length != 6 || cell[1] != "Custom_SusanHouse" || cell[0] != cell[2]) continue;
            steps[idx] = string.Join(' ', cell.Where((_, i) => i != 2));
            rows[key] = string.Join('/',steps);
            edits++;
        }
        return edits;
    }
}

internal static class ExpansionDialogue {
    // A translation supplied by an add-on wins over the fallback key.
    internal static int Apply(IDictionary<string, string> events, Func<string, string?> translated)
    {
        if (events.IsReadOnly) return 0;
        int count = 0;
        foreach (string name in new[] { "mistbloom", "amancay", "loverPie", "fairyFish", "nightblack" })
        {
            string id = name + "Offering", key = "Offering." + id;
            if (!events.TryGetValue(id, out var raw) || string.IsNullOrEmpty(raw) || translated(key) != null)
                continue;
            if (translated("Offering." + name) is { } text && Repair(raw, key, text) is { } corrected)
            {
                events[id] = corrected;
                count++;
            }
        }
        return count;
    }

    // Only a missing key or an explicit placeholder in the named actor's
    // speech may be replaced. Leave custom text and the rest of the event alone.
    internal static string? Repair(string raw,string bad,string text){
        if(string.IsNullOrWhiteSpace(text)||text.IndexOfAny(new[]{'/', '"', '\n', '\r'})>=0 || text.Contains("{{"))return null;
        const string cue="/speak Raeriyala \"";
        int i=raw.IndexOf(cue,StringComparison.Ordinal);
        if(i<0||i!=raw.LastIndexOf(cue,StringComparison.Ordinal))return null;
        i+=cue.Length;
        int j=raw.IndexOf("\"/",i,StringComparison.Ordinal);
        if(j<0)return null;
        string old=raw.Substring(i,j-i);
        if(old!=bad&&old!="(no translation:"+bad+")"&&old!="(no translation: "+bad+")"
            &&old!="{{i18n:"+bad+"}}"&&old!="[no translation:"+bad+"]")return null;
        return raw.Substring(0,i)+text+raw.Substring(j);
    }
}

// Use the final CP asset and its originating pack's current language. Never
// import strings from another pack, or replace a translator's existing text.
internal static class ExpansionText
{
    private static bool Missing(string? value, string key) =>
        value == "(no translation:" + key + ")" || value == "(no translation: " + key + ")"
        || value == "[no translation:" + key + "]" || value == "{{i18n:" + key + "}}";

    private static string? Lookup(Func<string, string?> read, string wrong, string correct)
    {
        if (read(wrong) != null) return null;
        var value = read(correct);
        return string.IsNullOrWhiteSpace(value) || value.Contains("{{", StringComparison.Ordinal)
            || value.Contains("no translation:", StringComparison.OrdinalIgnoreCase) ? null : value;
    }

    private const string ExpandedPrefix = "FlashShifter.StardewValleyExpandedCP_";

    internal static int Jukebox(IDictionary<string, JukeboxTrackData> tracks, Func<string, string?> read)
    {
        if (tracks.IsReadOnly) return 0;
        return Title("SDVMagicalShoes", "Music.MagiclaShoes", "Music.MagicShoes")
            + Title("HaruhiViolinSolo", "Music.HaruhViolinSolo", "Music.HaruhiViolinSolo");

        int Title(string suffix, string wrong, string correct)
        {
            if (!tracks.TryGetValue(ExpandedPrefix + suffix, out var row) || row == null
                || !Missing(row.Name, wrong) || Lookup(read, wrong, correct) is not { } title)
                return 0;
            row.Name = title;
            return 1;
        }
    }

    internal static int AnimalShop(IDictionary<string, FarmAnimalData> animals, Func<string, string?> read)
    {
        if (animals.IsReadOnly) return 0;
        return Hint("Camel", "barn") + Hint("Goose", "coop");

        int Hint(string suffix, string building)
        {
            string wrong = "animals." + building;
            if (!animals.TryGetValue(ExpandedPrefix + suffix, out var animal) || animal == null
                || !Missing(animal.ShopMissingBuildingDescription, wrong)
                || Lookup(read, wrong, "animal." + building) is not { } text)
                return 0;
            animal.ShopMissingBuildingDescription = text;
            return 1;
        }
    }

    internal static int Garden(IDictionary<string, LocationData> maps, Func<string, string?> read)
    {
        if (maps.IsReadOnly || !maps.TryGetValue("Custom_Garden", out var garden) || garden == null
            || !Missing(garden.DisplayName, "Garden")
            || Lookup(read, "Garden", "LocationData.Custom_Garden") is not { } name)
            return 0;
        garden.DisplayName = name;
        return 1;
    }

    // Only known copies of a named location. Do not guess names for unrelated
    // cutscene maps or change any ID, map asset, event condition, or warp.
    private static readonly (string Variant, string Original)[] RidgeLocations =
    {
        ("RSVCliff_AlissaDate", "RSVCliff"), ("RSVCliff_FayeDate", "RSVCliff"),
        ("RidgesideVillage_CookOff", "RidgesideVillage"), ("RidgesideVillage_Fashion", "RidgesideVillage"),
        ("Ridge_KennethDate_OFF", "Ridge"), ("Ridge_KennethDate_ON", "Ridge"),
        ("PurpleMansion_Ball", "PurpleMansion"), ("RSVTheRide_static", "RSVTheRide"),
        ("RSVSummitHouseNew", "RSVSummitHouse"),
        ("AguarCaveFixed", "AguarCave"), ("AguarCaveFixed_alt", "AguarCave")
    };

    internal static int RidgeNames(IDictionary<string, LocationData> maps, Func<string, string?> read)
    {
        if (maps.IsReadOnly) return 0;
        const string prefix = "Custom_Ridgeside_";
        int count = 0;
        foreach (var (variant, original) in RidgeLocations)
        {
            string id = prefix + variant;
            if (!maps.TryGetValue(id, out var row) || row == null) continue;
            string wrong = id + ".Name";
            if (Missing(row.DisplayName, wrong)
                && Lookup(read, wrong, prefix + original + ".Name") is { } name)
            {
                row.DisplayName = name;
                count++;
            }
        }
        return count;
    }

    internal static int Roommate(IDictionary<string, string> rows, Func<string, string?> read)
    {
        const string wrong = "Apples.RoommateDialogue.cs.0010";
        if (rows.IsReadOnly || !rows.TryGetValue("NPC.cs.4498", out var line) || !Missing(line, wrong)
            || Lookup(read, wrong, "Apples.RoommateDialogue.cs.010") is not { } text)
            return 0;
        rows["NPC.cs.4498"] = text;
        return 1;
    }

    internal static int Jio(IDictionary<string, string> rows, Func<string, string?> read)
    {
        // The original line includes a random gift and a second speech bubble.
        // Only replace the missing lead-in. Keep every control code after it.
        const string wrong = "Jio.MarriageDialogue.funReturn.Jio.1-1";
        if (rows.IsReadOnly || !rows.TryGetValue("funReturn_Jio", out var line) || string.IsNullOrEmpty(line)) return 0;
        int gift = line.IndexOf("[Rafseazz.RSVCP_Arugula_Roll ", StringComparison.Ordinal);
        if (gift <= 0 || !Missing(line.Substring(0, gift), wrong)
            || Lookup(read, wrong, "Jio.MarriageDialogue.funReturn_Jio.1-1") is not { } first
            || first.IndexOfAny(new[] { '[', ']' }) >= 0)
            return 0;
        rows["funReturn_Jio"] = first + line.Substring(gift);
        return 1;
    }

    internal static int Zayne(IDictionary<string, string> rows, Func<string, string?> read)
    {
        // Neither the default nor the zh pack supplies this date-specific key.
        // No override lets the game choose its regular dialogue for that day.
        const string missing = "Zayne.MarriageDialogue.winter_14";
        return !rows.IsReadOnly && rows.TryGetValue("winter_14", out var line)
            && Missing(line, missing) && read(missing) == null && rows.Remove("winter_14") ? 1 : 0;
    }
}
