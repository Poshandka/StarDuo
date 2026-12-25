using System;
using System.Collections.Generic;
using System.IO;
using StardewValley.GameData;

namespace StardewModdingAPI.Framework.ContentManagers;

// Run only around RSV's EditData. A source snapshot can declare optional music
// that isn't on disk. Preserve any previous editor's cue, never remap music.
internal sealed class RidgesideAudioCompatibility
{
    private readonly string directory;
    private readonly Dictionary<string, AudioCueData> before;

    private RidgesideAudioCompatibility(string root, IDictionary<string, AudioCueData> cues)
    {
        directory = Path.Combine(root, "Assets", "Music");
        before = new Dictionary<string, AudioCueData>(cues, StringComparer.Ordinal);
    }

    internal static RidgesideAudioCompatibility? Capture(string id, string version, string root, object data)
    {
        return id == "Rafseazz.RSVCP" && version is "2.5.17" or "2.5.18"
            && Path.IsPathFullyQualified(root) && data is IDictionary<string, AudioCueData> cues
            ? new(root, cues) : null;
    }

    internal int RestoreMissing(object data)
    {
        if (data is not IDictionary<string, AudioCueData> cues) return 0;
        List<string>? unavailable = null;
        foreach (var (id, cue) in cues)
        {
            if (cue is not { Category: "Music", FilePaths: [string path] } || cue.Id != id
                || (before.TryGetValue(id, out var previous) && ReferenceEquals(previous, cue))
                || !path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(path), directory, StringComparison.Ordinal)
                || File.Exists(path)) continue;
            (unavailable ??= new()).Add(id);
        }
        if (unavailable is null) return 0;
        foreach (var id in unavailable)
        {
            if (before.TryGetValue(id, out var original)) cues[id] = original;
            else cues.Remove(id);
        }
        return unavailable.Count;
    }
}
