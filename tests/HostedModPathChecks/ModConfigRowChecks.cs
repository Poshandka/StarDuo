using SpaceShared.UI;

internal static class ModConfigRowChecks
{
    private sealed class Snapshot(object[] a,object[] b)
    {
        public readonly List<object> NativeModRowElements = new() {a,b};
        public readonly List<object> NativeModLabels = new() {a[0],b[0]};
        public HashSet<object>? MainMenuOnlyLabelSet;
    }

    private static void CheckSaving(Action<bool,string> check)
    {
        var save = new ModConfigSave();
        var button = new Label("Save", null);
        var denied = new UnauthorizedAccessException();
        var closed = new InvalidOperationException();
        int calls = 0, exits = 0;
        var failures = new List<Exception>();
        Action<Label> click = element =>
        {
            if (element != button) throw new ArgumentException();
            calls++;
            if (calls == 1) throw denied;
            if (calls == 2) throw closed;
            save.Invoke((Action<Label>)(_ => calls++), element, failures.Add);
            exits++;
        };
        save.Invoke(click, button, failures.Add);
        check(exits == 0 && save.Error == ModConfigSave.Failure.Write && failures.Single() == denied, "write error stops close and reports original exception");
        save.Invoke(click, button, failures.Add);
        check(exits == 0 && save.Error == ModConfigSave.Failure.Callback && failures.Count == 2, "close error returns to menu");
        save.Invoke(click, button, failures.Add);
        check(exits == 1 && save.Error == ModConfigSave.Failure.None && calls == 3 && failures.Count == 2, "retry once without re-entry or stale error");
    }

    public static void Run(Action<bool,string> check)
    {
        CheckSaving(check);
        int moves = 0;
        var batch = new ConfigBatch(5, () => ++moves <= 5);
        check(batch.Advance(() => true) && batch.Completed == 1, "stop only between whole edits");
        check(batch.Advance(() => moves == 4) && batch.Completed == 4, "short edits share a draw");
        check(!batch.Advance(() => true) && moves == 6 && batch.Completed == batch.Total,
            "perform final route rebuild and report before completion");
        check(!batch.Advance(() => false) && moves == 6, "never replay a completed edit");
        const long mb = 1L << 20;
        var heavy = new ConfigBatch(8, () => false);
        check(!batch.Preflight(2000*mb,0,false) && !heavy.Preflight(1200*mb,0,false)
            && heavy.Preflight(1664*mb,0,false) && heavy.Preflight(1200*mb,768*mb,false)
            && !heavy.Preflight(2000*mb,2560*mb,false) && !heavy.Preflight(2000*mb,768*mb,true),
            "reserve for a confirmed large refresh and never duplicate a recent collection");
        check(!batch.Collect(0,1600*mb,0,7) && !batch.Collect(900,1700*mb,0,7) &&
            !batch.Collect(1100,1800*mb,2200*mb,7) && !batch.Collect(1200,1700*mb,0,7) &&
            batch.Collect(1300,1792*mb,0,7),
            "require elapsed time and measured heap growth without excess headroom");
        check(!batch.Collect(1500,1860*mb,340*mb,7) && !batch.Collect(4000,1810*mb,340*mb,8)
            && batch.Collect(5200,1880*mb,340*mb,8), "respect cooldown and restart after an external major GC");
        int clicks = 0;
        object[] Item(string name) => new object[] { new Label(name, () => clicks++) };
        var menu = new object();
        var focus = new ModSearchFocus();
        var search = new object();
        focus.Finish(menu,search);
        check(!focus.Suppress(menu,null,false) && focus.Suppress(menu,search,false)
            && focus.Suppress(menu,search,false),"done survives unfocused tick and repeated synthetic hover");
        focus.Tap(menu);
        check(!focus.Suppress(menu,search,false),"tap can immediately edit again");
        focus.Finish(menu,search);
        check(!focus.Suppress(menu,search,true) && !focus.Suppress(menu,search,false),"hardware resumes hover");
        focus.Finish(menu,search);
        check(!focus.Suppress(menu,new object(),false) && !focus.Suppress(menu,search,false),"other inputs unaffected");
        focus.Finish(menu,search);
        check(!focus.Suppress(null,null,false) && !focus.Suppress(menu,search,false),"close clears suppression");
        var table = new Table();
        var a = Item("CJB Cheats");
        var b = Item("CJB Items");
        var c = Item("Cozy");
        var snapshot = new Snapshot(a,b);
        check(ModConfigRows.ReadSnapshot(snapshot)?.Count==2,"null title-only set means both are editable");
        snapshot.MainMenuOnlyLabelSet = new() { b[0] };
        check(ModConfigRows.ReadSnapshot(snapshot)?.Single().Item1 == a,"title-only rows are not searchable");
        snapshot.NativeModLabels[0] = c[0];
        check(ModConfigRows.ReadSnapshot(snapshot)==null,"reject mismatched row snapshots");
        var group = Item("StarDuo");
        var info = Item("UI 信息套件 2 (UI2) | UI Info Suite 2");
        var collapsed = new List<object[]> {group};
        var flat = ModConfigRows.FromRows(table,collapsed,
            ModConfigRows.ReadSnapshot(new Snapshot(c,info))!)!;
        check(flat.Filter("") == 2 && collapsed.SequenceEqual(new[]{info,c}) && table.Count == 2,
            "show collapsed children without a folder or title");
        check(flat.Filter("uiinfosuite") == 1 && collapsed.Single()==info && table.Count==1,
            "find localized UI Info Suite with compact spelling");
        check(flat.Filter("StarDuo") == 0 && table.Count==0,"no folder search result");
        check(flat.Filter(" ") == 2 && flat.Owns(collapsed) && table.Count == 2,"clear keeps flat list");
        flat.Restore();
        check(table.Count==0 && collapsed.Single()==group,"restore third-party table after closing");
        var disabled = new object[] { new Label("CJB title",null) };
        var rows = new List<object[]> { a, disabled, b };
        ModConfigRows Read() => ModConfigRows.Read(menu,table,rows)!;
        var view = Read();
        check(view.Filter("") == 2 && rows.SequenceEqual(new[]{a,b}),"exclude title-only options");
        check(view.Filter("  cJb ") == 2 && table.Count == 2,"detached labels get a parent");
        ((Label)rows[1][0]).Callback!();
        check(clicks == 1 && view.Filter("missing") == 0 && table.Count == 0,"callbacks and release on zero matches");
        check(view.Filter("") == 2 && view.Owns(rows),"clear query");
        rows[0] = c;
        check(!view.Owns(rows),"same-size external replacement");
        view.Restore();
        check(ReferenceEquals(rows[0],c) && table.Count==1,"do not remove a label taken over by a new table");
        table.RemoveChild((Label)b[0]);
        view = Read();
        check(view.Filter("cozy") == 1 && ReferenceEquals(rows[0],c),"reindex live rows");
        check(!view.Owns(rows.ToList()),"new rows container");
        view.Restore();
        check(table.Count == 0 && rows.SequenceEqual(new[]{c,b}),"release borrowed rows on close");
        foreach (int width in new[]{560,680,800})
        {
            foreach (int size in new[]{1,300,370})
            {
                var cols = ModOptionLayout.Split(width,size);
                check(cols.Width >= size && cols.Left + ModOptionLayout.Gap < cols.Value &&
                      cols.Value + cols.Width < width,"control and caption fit table");
            }
            var right = ModOptionLayout.Split(width,300).Width;
            foreach (int digits in new[]{8,96,140})
                check(ModOptionLayout.SliderWidth(right,digits) + ModOptionLayout.Thumb + digits <= right,
                      "slider thumb clears current and future value");
        }
        static float Measure(string s) => s.Split('\n').Max(x=>System.Globalization.StringInfo.ParseCombiningCharacters(x).Length);
        check(ModOptionLayout.Display("(no translation:ModConfigMenu.SubHeader.OtherInventories)")=="Other Inventories" &&
              ModOptionLayout.Display("普通选项")=="普通选项","display fallback only for missing GMCM strings");
        check(ModOptionLayout.FitChoice("蓝色房顶版本七",5,Measure)=="蓝色…本七","choice retains suffix");
        string wrapped = ModOptionLayout.Wrap("光影效果与阴影\nTest UI\n✨e\u0301🪴效果",4,Measure);
        check(wrapped=="光影效果\n与阴影\nTest\nUI\n✨e\u0301🪴效\n果","localized multiline caption and text elements");
        check(ModOptionLayout.Wrap("1234567",3,Measure)=="123\n456\n7","long continuous identifier");
        check(ModConfigRows.Read(menu,table,new List<object[]> { new object[]{a,b} })==null,"unknown layout untouched");
    }
}

namespace SpaceShared.UI
{
    internal sealed class Label(string name,Action? click)
    {
        public string String => name;
        public Action? Callback => click;
        public Table? Parent { get; set; }
    }
    internal sealed class Table
    {
        public int Count { get; private set; }
        public void AddChild(Label label) { label.Parent=this; Count++; }
        public void RemoveChild(Label label) { label.Parent=null; Count--; }
    }
}
