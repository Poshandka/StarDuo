using System;
using System.Collections.Generic;
using StardewValley.GameData;
using StardewValley.GameData.Locations;

namespace StardewModdingAPI.Framework.ContentManagers;

// Per invocation, including nested loads. Keep the CP owner only until all
// editors have run, so newer patches and translated packs take precedence.
internal struct ExpansionEditors
{
    private IModMetadata? ridge;
    private bool expanded;

    internal void Edited(IModMetadata owner)
    {
        switch (owner.Manifest.UniqueID)
        {
            case "Rafseazz.RSVCP" when owner.Manifest.Version.ToString() is "2.5.17" or "2.5.18":
                ridge = owner;
                break;
            case "FlashShifter.StardewValleyExpandedCP" when owner.Manifest.Version.ToString() == "1.15.11":
                expanded = true;
                break;
        }
    }

    internal void Finish(IAssetName name, object data, IMonitor monitor)
    {
        if (ridge == null && !expanded) return;
        try
        {
            int n = 0;
            if (ridge != null && data is IDictionary<string, AudioCueData> cues && name.IsEquivalentTo("Data/AudioChanges"))
                n = ExpansionAssets.Stream(cues, ridge.DirectoryPath);
            else if (expanded && data is IDictionary<string, LocationData> maps && name.IsEquivalentTo("Data/Locations"))
                n = ExpansionVenue.Apply(maps);
            else if (data is IDictionary<string, string> rows && !rows.IsReadOnly)
            {
                if (expanded && (name.IsEquivalentTo("Characters/schedules/Susan") || name.IsEquivalentTo("Characters/schedules/ScarlettFake")))
                    n = ExpansionSchedules.Apply(rows, name.IsEquivalentTo("Characters/schedules/Susan"));
                else if (ridge != null && name.IsEquivalentTo("Data/Festivals/fall20"))
                    n = ExpansionAssets.Festival(rows);
                else if (ridge?.ContentPack is { } pack && name.IsEquivalentTo("Data/Events/Custom_Ridgeside_RidgeFalls")
                    && pack.Manifest.Version.ToString() == "2.5.18")
                    n = ExpansionDialogue.Apply(rows, key =>
                    {
                        var value = pack.Translation.Get(key);
                        return value.HasValue() ? value.ToString() : null;
                    });
            }
            if (n > 0) monitor.Log($"StarDuo expansions: adjusted {n} entries in {name}.", LogLevel.Trace);
        }
        catch (Exception ex)
        {
            monitor.LogOnce($"StarDuo expansion compatibility skipped for {name}: {ex.Message}", LogLevel.Warn);
        }
    }
}
