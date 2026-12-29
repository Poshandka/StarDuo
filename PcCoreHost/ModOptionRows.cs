#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using System.Collections;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

internal static partial class ModConfigNavigation
{
    private const string LabelType = "SpaceShared.UI.Label";
    private const string ChoiceType = "SpaceShared.UI.Dropdown";

    // GMCM can reuse elements when an iPad rotates. Measure the unwrapped
    // text again, but never overwrite a new label supplied by its owner.
    private sealed class LabelSource(string text)
    {
        internal readonly string Text = text;
        internal string Applied = text;
    }
    private static readonly ConditionalWeakTable<object,LabelSource> sources = new();

    private static int Pixels(object control) => Property(control,"Width") is int w ? w : 0;
    private static void Move(object control,int x)
    {
        if (Property(control,"LocalPosition") is Vector2 point) Position(control,x,(int)point.Y);
    }

    private static void FitLabel(object label,int space,bool wrap)
    {
        if (label.GetType().FullName != LabelType || Property(label,"String") is not string text ||
            Property(label,"Scale") is not float scale || space<1) return;
        if (sources.TryGetValue(label,out var source))
        {
            if (source.Applied == text) Set(label,"String",text=source.Text);
            else { sources.Remove(label); source=null; }
        }
        if (wrap) {
            string display=ModOptionLayout.Display(text);
            if (display!=text) Set(label,"String",text=display);
        }
        int width=Pixels(label);
        if (width<=space) return;
        if (!wrap || Property(label,"Bold") is true)
        {
            Set(label,"Scale", scale*space/width);
            return;
        }
        var font=Property(label,"Font") as SpriteFont ?? Game1.dialogueFont;
        if (source==null) sources.Add(label,source=new LabelSource(text));
        source.Applied=ModOptionLayout.Wrap(text,space,s=>font.MeasureString(s).X*scale);
        Set(label,"String",source.Applied);
    }

    private static readonly ConditionalWeakTable<object,string[]> choiceSources=new();
    private static float ChoiceWidth(string name) => Game1.smallFont.MeasureString(name).X;

    private static void FitChoices(object control,string[] names,int width)
    {
        // Labels can alias Choices. Never mutate their array or replace IDs.
        int space=width-52;
        var shown=Array.ConvertAll(names,n=>ModOptionLayout.FitChoice(n,space,ChoiceWidth));
        if (shown.Distinct().Count()<names.Distinct().Count())
            for (int i=0;i<shown.Length;i++)
                shown[i]=ModOptionLayout.FitChoice((i+1)+". "+names[i],space,ChoiceWidth);
        Set(control,"Labels",shown);
    }

    // Run on open/resize only. Keep the original controls, callbacks and
    // choice IDs. GMCM positions each row using its tallest element + 16.
    private static void LayoutOptions(object table,int width)
    {
        if (LaunchSettings.Read<IList>(table,"Rows",false) is not { } rows ||
            table.GetType().GetField("ContentHeight",Flags) is not { FieldType:var type } content ||
            type!=typeof(int) || table.GetType().GetField("FixedRowHeight",Flags)?.GetValue(table) is not false) return;
        int height=0;
        foreach (object[] row in rows)
        {
            if (row.Length>0 && row[0].GetType().FullName==LabelType)
                LayoutOption(row,width);
            int tallest=0;
            foreach(var item in row)
                if (Property(item,"Height") is int h) tallest=Math.Max(tallest,h);
            height+=tallest+16;
        }
        content.SetValue(table,height);
    }

    private static void LayoutOption(object[] row, int width)
    {
        const int padding=ModOptionLayout.Inset;
        if (row.Length==1)
        {
            Move(row[0],padding);
            FitLabel(row[0],width-2*padding,true);
            return;
        }

        object control=row[1];
        bool slider=control.GetType().BaseType?.FullName=="SpaceShared.UI.Slider";
        bool dropdown=control.GetType().FullName==ChoiceType;
        if (row.Length>2 && !(slider && row.Length==3)) return;
        int desired=slider ? 300 : Pixels(control);
        string[]? names=null;
        if (dropdown && Property(control,"Labels") is string[] current && current.All(n=>n!=null))
        {
            names=choiceSources.GetValue(control,_=>Array.ConvertAll(current,n=>ModOptionLayout.Display(n,true)));
            desired=300;
            foreach (var name in names)
                if (!string.IsNullOrEmpty(name))
                    desired=Math.Max(desired,(int)Math.Ceiling(ChoiceWidth(name))+52);
        }

        var columns=ModOptionLayout.Split(width,desired);
        Move(row[0],padding);
        FitLabel(row[0],columns.Left,true);
        Move(control,columns.Value);
        if (dropdown)
        {
            Set(control,"RequestWidth",columns.Width);
            if (names!=null) FitChoices(control,names,Pixels(control));
        }
        else if (slider)
        {
            int track=columns.Width;
            if (row.Length==3)
            {
                track=ModOptionLayout.SliderWidth(track,Pixels(row[2]));
                int value=track+ModOptionLayout.Thumb;
                Move(row[2],columns.Value+value);
                FitLabel(row[2],columns.Width-value,false);
            }
            Set(control,"RequestWidth",track);
        }
        else FitLabel(control,columns.Width,true);
    }
}
#endif
