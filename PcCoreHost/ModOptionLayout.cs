using System.Globalization;

// All dimensions are GMCM's UI units. Leave room for the slider thumb
// and the value at its widest common setting, even if it currently says 0.
internal static class ModOptionLayout
{
    private static bool Ascii(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';
    internal const int Inset = 6;
    internal const int Gap = 20;
    internal const int Thumb = 22;
    internal readonly record struct Columns(int Left, int Value, int Width);
    internal static Columns Split(int width, int desiredWidth)
    {
        int value = Math.Min(width/2, width-Inset-Math.Min(desiredWidth, width*2/3));
        return new(value-Gap-Inset, value, width-value-Inset);
    }

    internal static int SliderWidth(int width, int labelWidth)
        => Math.Max(106, width-Thumb-Math.Max(96,labelWidth));

    // Some packs ship an older translation file. Shorten SMAPI's diagnostic
    // only in the presentation layer. Preserve normal translated strings.
    internal static string Display(string raw, bool choice=false)
    {
        const string prefix="(no translation:ModConfigMenu.";
        if (!raw.StartsWith(prefix,StringComparison.Ordinal) || !raw.EndsWith(')')) return raw;
        var parts=raw[prefix.Length..^1].Split('.',StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length==0) return raw;
        int end=parts.Length;
        if (end>1 && parts[end-1]=="Name") end--;
        int first=(choice || parts[0]=="SubHeader") ? end-1 : 0;
        string key=string.Join(" ",parts,first,end-first);
        var result=new System.Text.StringBuilder();
        for (int i=0;i<key.Length;i++)
        {
            if (i>0 && char.IsUpper(key[i]) && char.IsLower(key[i-1])) result.Append(' ');
            result.Append(key[i]);
        }
        return result.ToString();
    }

    internal static string FitChoice(string text,int width,Func<string,float> measure)
    {
        if (measure(text)<=width) return text;
        // Keep a distinguishing suffix when several options share the same prefix.
        int[] chars=StringInfo.ParseCombiningCharacters(text);
        int lo=0, hi=chars.Length;
        string best="…";
        while (lo+1<hi)
        {
            int mid=(lo+hi)/2, tail=(mid+2)/3;
            string attempt=text[..chars[mid-tail]]+"…"+text[chars[^tail]..];
            if (measure(attempt)<=width) { lo=mid; best=attempt; }
            else hi=mid;
        }
        return best;
    }

    // Only break at text element boundaries. Prefer a word boundary for
    // Latin text, but allow Chinese or a long identifier to fill a line.
    internal static string Wrap(string text, int width, Func<string,float> measure)
    {
        if (width < 1 || measure(text) <= width) return text;
        var lines = new List<string>();
        foreach (string line in text.Replace("\r\n","\n").Split('\n'))
        {
            if (measure(line) <= width) { lines.Add(line); continue; }
            int[] split = StringInfo.ParseCombiningCharacters(line);
            int start = 0;
            while (start < split.Length)
            {
                int lo = start+1, hi = split.Length+1;
                while (lo+1 < hi)
                {
                    int mid = (lo+hi)/2;
                    int end = mid == split.Length ? line.Length : split[mid];
                    if (measure(line[split[start]..end]) <= width) lo = mid;
                    else hi = mid;
                }
                if (lo == split.Length) { lines.Add(line[split[start]..]); break; }
                int cut = lo;
                if (Ascii(line[split[lo]]))
                {
                    while (cut > start && Ascii(line[split[cut-1]])) cut--;
                    if (cut == start) cut = lo;
                }
                lines.Add(line[split[start]..split[cut]].TrimEnd());
                start = cut;
                while (start < split.Length && char.IsWhiteSpace(line[split[start]])) start++;
            }
        }
        return string.Join("\n", lines);
    }
}
