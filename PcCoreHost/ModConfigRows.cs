using System.Collections;
using System.Reflection;

// GMCM owns the labels and their callbacks. Layered Groups can replace all
// rows on a later update without replacing the menu, even at the same count.
internal sealed class ModConfigRows
{
    private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic;
    private readonly object table;
    private readonly IList rows;
    private readonly List<object> attached = new();
    private readonly object[] original;
    private readonly object[] browsing;
    private readonly (object Row,string Name)[] choices;
    private object[] displayed;

    private ModConfigRows(object table,IList rows,object[] browsing,(object,string)[] choices)
    {
        this.table = table;
        this.rows = rows;
        original = displayed = rows.Cast<object>().ToArray();
        this.browsing = browsing;
        this.choices = choices;
    }

    internal bool Owns(IList? current)
    {
        if (!ReferenceEquals(current,rows) || rows.Count != displayed.Length) return false;
        for (int i=0; i<displayed.Length; i++)
            if (!ReferenceEquals(rows[i],displayed[i])) return false;
        return true;
    }

    private void Show(object[] next)
    {
        if (!ReferenceEquals(next,displayed))
        {
            rows.Clear();
            foreach (object row in next) rows.Add(row);
            displayed = next;
        }
    }

    // A collapsed group's rows no longer have a Table parent. Without
    // one, GMCM computes their bounds relative to the screen origin.
    // Borrow only detached labels and return them on clear or close.
    private void Attach(object row)
    {
        object label = ((object[])row)[0];
        if (label.GetType().GetProperty("Parent",Fields|BindingFlags.Instance) is not { } parent ||
            parent.GetValue(label) != null) return;
        var type = table.GetType();
        if (type.GetMethod("AddChild",Fields|BindingFlags.Instance) is not { } add ||
            type.GetMethod("RemoveChild",Fields|BindingFlags.Instance) == null) return;
        add.Invoke(table,new[]{ label });
        attached.Add(label);
    }

    internal void Detach(bool rebuilt)
    {
        foreach (object label in attached)
        {
            if (rebuilt && rows.Cast<object>().Any(r=>r is object[] {Length:1} a && ReferenceEquals(a[0],label)))
                continue;
            if (ReferenceEquals(label.GetType().GetProperty("Parent",Fields|BindingFlags.Instance)?.GetValue(label),table))
                table.GetType().GetMethod("RemoveChild",Fields|BindingFlags.Instance)?.Invoke(table,new[]{label});
        }
        attached.Clear();
    }

    internal int Filter(string text)
    {
        Detach(false);
        string key = text.Trim();
        if (key.Length == 0)
        {
            Show(browsing);
            return choices.Length;
        }
        Show(choices.Where(x => x.Name.Contains(key,StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Row).ToArray());
        foreach (object row in displayed) Attach(row);
        return displayed.Length;
    }

    // Do not undo a group toggle or another mod's rebuild during close.
    internal void Restore()
    {
        bool owned = Owns(rows);
        Detach(!owned);
        if (owned) Show(original);
    }

    internal static ModConfigRows? Read(object menu, object table, IList? rows)
    {
        if (rows is not { IsReadOnly:false, IsFixedSize:false, Count:>0 }) return null;
        var visible = new List<(object Row,string Name)>();
        if (!Collect(rows,visible,null)) return null;
        // Group headings are clickable too. Keep them for browsing, but
        // search the original GMCM callbacks including collapsed children.
        var all = ReadGroups(menu);
        if (all == null && visible.Count == 0) return null;
        return new ModConfigRows(table,rows,visible.Select(x=>x.Row).ToArray(),(all ?? visible).ToArray());
    }

    private static bool Collect(IList source,List<(object,string)> result,HashSet<object>? titleOnly)
    {
        foreach (object row in source)
        {
            if (row is not object[] { Length:1 } parts || parts[0]?.GetType().FullName != "SpaceShared.UI.Label")
                return false;
            var label = parts[0];
            if (titleOnly?.Contains(label) == true ||
                label.GetType().GetProperty("Callback",Fields|BindingFlags.Instance)?.GetValue(label) is not Delegate) continue;
            if (label.GetType().GetProperty("String",Fields|BindingFlags.Instance)?.GetValue(label) is not string name) return false;
            result.Add((row,name));
        }
        return true;
    }

    private static List<(object,string)>? ReadGroups(object menu)
    {
        // Optional, read-only adapter for Layered Groups 1.1.2. Never load a
        // dependency or keep its menu snapshot alive across menu lifetimes.
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "GMCMLayeredGroups");
        var type = asm?.GetType("Meoom.GMCMLayeredGroups.GMCMPatches");
        if (type?.GetField("_rawSnapshotByMenu",Fields|BindingFlags.Static)?.GetValue(null) is not IDictionary map ||
            map[menu] is not { } snapshot) return null;
        return ReadSnapshot(snapshot);
    }

    internal static List<(object,string)>? ReadSnapshot(object snapshot)
    {
        object? Get(string name) => snapshot.GetType().GetField(name,Fields|BindingFlags.Instance)?.GetValue(snapshot);
        // Layered Groups writes null when there are no title-only rows.
        var titles = snapshot.GetType().GetField("MainMenuOnlyLabelSet",Fields|BindingFlags.Instance);
        if (titles?.FieldType != typeof(HashSet<object>) || Get("NativeModRowElements") is not IList items ||
            Get("NativeModLabels") is not IList labels || labels.Count != items.Count) return null;
        var titleOnly = (HashSet<object>?)titles.GetValue(snapshot);
        for (int i=0; i<items.Count; i++)
            if (items[i] is not object[] {Length:1} row || !ReferenceEquals(row[0],labels[i])) return null;
        var all = new List<(object,string)>();
        return Collect(items,all,titleOnly) && all.Count>0 ? all : null;
    }
}
