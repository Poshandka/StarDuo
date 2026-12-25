using System;
using System.Collections.Generic;
using StardewValley.GameData;
using StardewValley.GameData.Locations;
using StardewValley.GameData.FarmAnimals;

namespace StardewModdingAPI.Framework.ContentManagers;

// Per invocation, including nested loads. Keep the CP owner only until all
// editors have run, so newer patches and translated packs take precedence.
internal struct ExpansionEditors
{
    private IModMetadata? ridge;
    private IModMetadata? expanded;

    internal void Edited(IModMetadata owner)
    {
        switch (owner.Manifest.UniqueID)
        {
            case "Rafseazz.RSVCP" when owner.Manifest.Version.ToString() is "2.5.17" or "2.5.18":
                ridge = owner;
                break;
            case "FlashShifter.StardewValleyExpandedCP" when owner.Manifest.Version.ToString() == "1.15.11":
                expanded = owner;
                break;
        }
    }

    private static string? Localized(IContentPack pack, string key)
    {
        var value = pack.Translation.Get(key);
        return value.HasValue() ? value.ToString() : null;
    }

    internal void Finish(IAssetName name, object data, IMonitor monitor)
    {
        if (ridge == null && expanded == null) return;
        try
        {
            int n = 0;
            if (ridge != null && data is IDictionary<string, AudioCueData> cues && name.IsEquivalentTo("Data/AudioChanges"))
                n = ExpansionAssets.Stream(cues, ridge.DirectoryPath);
            else if (data is IDictionary<string, LocationData> maps && name.IsEquivalentTo("Data/Locations"))
            {
                if (expanded != null) n = ExpansionVenue.Apply(maps);
                if (expanded?.ContentPack is { } garden)
                    n += ExpansionText.Garden(maps, key => Localized(garden, key));
                if (ridge?.ContentPack is { } locations && locations.Manifest.Version.ToString() == "2.5.18")
                    n += ExpansionText.RidgeNames(maps, key => Localized(locations, key));
            }
            else if (expanded?.ContentPack is { } shop && data is IDictionary<string, FarmAnimalData> animals
                && name.IsEquivalentTo("Data/FarmAnimals"))
                n = ExpansionText.AnimalShop(animals, key => Localized(shop, key));
            else if (expanded?.ContentPack is { } music && data is IDictionary<string, JukeboxTrackData> tracks
                && name.IsEquivalentTo("Data/JukeboxTracks"))
                n = ExpansionText.Jukebox(tracks, key => Localized(music, key));
            else if (data is IDictionary<string, string> rows && !rows.IsReadOnly)
            {
                if (expanded != null && (name.IsEquivalentTo("Characters/schedules/Susan") || name.IsEquivalentTo("Characters/schedules/ScarlettFake")))
                    n = ExpansionSchedules.Apply(rows, name.IsEquivalentTo("Characters/schedules/Susan"));
                else if (ridge != null && name.IsEquivalentTo("Data/Festivals/fall20"))
                    n = ExpansionAssets.Festival(rows);
                else if (expanded?.ContentPack is { } room && name.IsEquivalentTo("Strings/StringsFromCSFiles"))
                    n = ExpansionText.Roommate(rows, key => Localized(room, key));
                else if (ridge?.ContentPack is { } pack
                    && pack.Manifest.Version.ToString() == "2.5.18")
                {
                    if (name.IsEquivalentTo("Data/Events/Custom_Ridgeside_RidgeFalls"))
                        n = ExpansionDialogue.Apply(rows, key => Localized(pack, key));
                    else if (name.IsEquivalentTo("Characters/Dialogue/MarriageDialogueJio"))
                        n = ExpansionText.Jio(rows, key => Localized(pack, key));
                    else if (name.IsEquivalentTo("Characters/Dialogue/MarriageDialogueZayne"))
                        n = ExpansionText.Zayne(rows, key => Localized(pack, key));
                }
            }
            if (n > 0) monitor.Log($"StarDuo expansions: adjusted {n} entries in {name}.", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            monitor.LogOnce($"StarDuo expansion compatibility skipped for {name}: {ex.Message}", LogLevel.Warn);
        }
    }
}
