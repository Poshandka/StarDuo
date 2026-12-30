using System;
using System.Collections;
using System.Collections.Generic;

namespace StardewModdingAPI.Framework.ModLoading;

internal static class HostedKitchenOrder
{
    internal static bool Supported(string? style) => style is "sunflower" or "industrial" or "yellog" or "furniture";

    internal static string? Style(string id, string version) => (id, version) switch
    {
        ("Gintyannsunflower.kitchen", "1.0.0") => "sunflower",
        ("DustBeauty.IndustrialKitchen", "1.7.0") => "industrial",
        ("Yri.YK", "1.0.1") => "yellog",
        ("wally32.YellogFurniture", "1.0.5") => "furniture",
        _ => null
    };

    // Worktop and fridge can be a single strip or two independent edits.
    internal static int Slot(int x, int y, int width, int height) => (x,y,width,height) switch
    {
        (16,192,80,48) => 3,
        (16,192,64,48) => 1,
        (80,192,16,48) => 2,
        (176,192,16,128) => 4,
        (0,304,16,16) or (0,303,16,17) => 8,
        (64,304,48,48) => 16,
        _ => 0
    };

    // The caller supplies CP's freshly grouped active edits, never its persistent
    // patch index. Finish all reflection and allocation before changing the list.
    internal static object? Select(IList groups, string style, Func<object,(string style, int slot)> describe)
    {
        if (groups.Count < 2 || !Supported(style) || groups.IsFixedSize || groups.IsReadOnly) return null;
        try
        {
            int selected = 0, competing = 0;
            var picks = new List<(int group, int index, int slots)>();
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i] is not IList group) return null;
                for (int j = 0; j < group.Count; j++)
                {
                    var edit = describe(group[j]!);
                    if (edit.slot == 0 || !Supported(edit.style)) continue;
                    if (edit.style != style) { competing |= edit.slot; continue; }
                    selected |= edit.slot;
                    picks.Add((i,j,edit.slot));
                }
            }
            if ((selected & competing) == 0) return null;
            var result = NewList(groups);
            var chosen = NewList((IList)groups[picks[0].group]!);
            int next = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = (IList)groups[i]!;
                if (next == picks.Count || picks[next].group != i) { result.Add(group); continue; }
                var retained = NewList(group);
                for (int j = 0; j < group.Count; j++)
                {
                    bool pick = next < picks.Count && picks[next].group == i && picks[next].index == j;
                    if (pick && (picks[next].slots & competing) != 0) chosen.Add(group[j]);
                    else retained.Add(group[j]);
                    if (pick) next++;
                }
                if (retained.Count != 0) result.Add(retained);
            }
            result.Add(chosen);
            // CP 2.9.1 uses List<List<IPatch>>. Grow first to keep the old
            // sequence intact should increasing capacity fail.
            if (result.Count > groups.Count) groups.Add(chosen);
            for (int i = 0; i < result.Count; i++) groups[i] = result[i];
            while (groups.Count > result.Count) groups.RemoveAt(groups.Count - 1);
            return chosen;
        }
        catch (Exception ex) when (ex is ArgumentException or MissingMemberException or MemberAccessException
            or System.Reflection.TargetInvocationException or InvalidCastException or NotSupportedException)
        {
            return null;
        }

        static IList NewList(IList like) => (IList)Activator.CreateInstance(like.GetType())!;
    }
}
