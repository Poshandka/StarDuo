using StardewModdingAPI.Framework.ContentManagers;
using StardewValley.GameData;

internal static class AudioChecks
{
    internal static void Run(Action<bool, string> check)
    {
        using var work = new TempFolder();
        string folder = Path.Combine(work.PathName, "Assets", "Music");
        Directory.CreateDirectory(folder);
        // File discovery only. No audio is synthesized, played or decoded.
        File.WriteAllBytes(Path.Combine(folder, "existing.ogg"), []);
        AudioCueData Cue(string name, string file) => new() { Id=name, Category="Music", FilePaths=[Path.Combine(folder,file)] };
        var previous = Cue("shared", "prior.ogg");
        var cues = new Dictionary<string,AudioCueData> { ["shared"]=previous, ["untouched"]=Cue("untouched","absent.ogg") };
        const string id = "Rafseazz.RSVCP";
        check(RidgesideAudioCompatibility.Capture("Other", "2.5.18",work.PathName,cues)==null
           && RidgesideAudioCompatibility.Capture(id,"2.5.19",work.PathName,cues)==null,"Ignore unrelated packs and versions");
        var guard = RidgesideAudioCompatibility.Capture(id,"2.5.18",work.PathName,cues)!;
        cues["shared"]=Cue("shared","absent.ogg");
        cues["missing"]=Cue("missing","missing.ogg");
        cues["present"]=Cue("present","existing.ogg");
        cues["sfx"]=Cue("sfx","other.ogg"); cues["sfx"].Category="Sound";
        cues["multiple"]=Cue("multiple","missing.ogg"); cues["multiple"].FilePaths.Add("other.ogg");
        cues["elsewhere"]=Cue("elsewhere","elsewhere.ogg");cues["elsewhere"].FilePaths[0]=Path.Combine(work.PathName,"elsewhere.ogg");
        check(guard.RestoreMissing(cues)==2 && !cues.ContainsKey("missing") && ReferenceEquals(cues["shared"],previous)
            && cues.Count==6 && guard.RestoreMissing(cues)==0, "Only unavailable RSV music is skipped");
        var next=RidgesideAudioCompatibility.Capture(id,"2.5.17",work.PathName,cues)!;
        File.WriteAllBytes(Path.Combine(folder,"missing.ogg"),[]);
        cues["missing"]=Cue("missing","missing.ogg");
        check(next.RestoreMissing(cues)==0 && cues.ContainsKey("missing"),"Restored paths are rechecked on reload");
        File.WriteAllBytes(Path.Combine(folder, "AlissaConcert.ogg"), []);
        File.WriteAllText(Path.Combine(work.PathName, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(work.PathName, "Data")).FullName, "Music.json"), "{}");
        var music = cues["AlissaConcert"] = Cue("AlissaConcert", "AlissaConcert.ogg");
        check(ExpansionAssets.Stream(cues, work.PathName) == 0, "not looped");
        music.Looped = true;
        check(ExpansionAssets.Stream(cues, folder) == 0 && !music.StreamedVorbis, "other pack with same filename");
        check(ExpansionAssets.Stream(cues, work.PathName) == 1 && music.StreamedVorbis
            && ExpansionAssets.Stream(cues, work.PathName) == 0, "one streaming conversion");
        var script = new Dictionary<string, string>
        {
            ["conditions"] = "Custom_Ridgeside_RidgesideVillage/900 1800",
            ["set-up"] = "seed/changeToTemporaryMap Custom_Ridgeside_RSVGathering/loadActors Set-Up/animate Kiwi false true 100 2/end",
            ["mainEvent"] = "seed/loadActors MainEvent/animate Kiwi false true 100 3/end",
            ["additionalCharacters"] = "Test 1 1/Kiwi 2 1"
        };
        check(ExpansionAssets.Festival(script) == 0, "actor present");
        script.Remove("additionalCharacters");
        check(ExpansionAssets.Festival(script) == 2 && script["mainEvent"].EndsWith("/pause 1/end") &&
            ExpansionAssets.Festival(script) == 0, "missing actor keeps command indices");
        var events = new Dictionary<string, string>
        {
            ["mistbloomOffering"] = "fake/speak Raeriyala \"(no translation:Offering.mistbloomOffering)\"/end",
            ["amancayOffering"] = "fake/speak Raeriyala \"custom\"/end"
        };
        check(ExpansionDialogue.Apply(events, _ => "other") == 0, "author key restored");
        check(ExpansionDialogue.Apply(events, k => k.EndsWith("Offering") ? null : "unsafe/end") == 0, "no script injection");
        check(ExpansionDialogue.Apply(events, k => k.EndsWith("Offering") ? null : "你好") == 1
            && events["mistbloomOffering"].EndsWith("\"你好\"/end") && events["amancayOffering"].Contains("custom"),
            "replace placeholder only");
        var altered = new Dictionary<string, string> { ["fall_Thu"]="610 Custom_ScarlettHouse 8 6 1/other" };
        check(ExpansionSchedules.Apply(altered,false)==0,"custom schedule unchanged");
        Console.WriteLine("PASS expansion streaming, actor guard, translations and schedule ownership");
        Console.WriteLine("PASS RSV missing music, existing files, unrelated files, collision and restoration");
    }

    private sealed class TempFolder : IDisposable
    {
        internal readonly string PathName = Directory.CreateTempSubdirectory("rsv-").FullName;
        public void Dispose() => Directory.Delete(PathName, true);
    }
}
