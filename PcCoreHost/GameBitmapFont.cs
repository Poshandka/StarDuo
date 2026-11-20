#if PRECOMPILED_PC_CORE
using System.Xml.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

/// <summary>Original CJK bitmap font, independent of the game's chosen language.</summary>
internal sealed class GameBitmapFont
{
    private readonly record struct Glyph(Rectangle Source,int X,int Y,int Advance,int Page);
    private readonly Dictionary<int,Glyph> glyphs=new();
    private readonly Dictionary<int,Texture2D> pages=new();
    private readonly int lineHeight;
    public GameBitmapFont()
    {
        using var file=TitleContainer.OpenStream("Content/Fonts/Chinese.fnt");
        var root=XDocument.Load(file).Root!;
        lineHeight=Value(root.Element("common")!,"lineHeight");
        foreach(var page in root.Element("pages")!.Elements("page"))
            pages[Value(page,"id")]=Game1.content.Load<Texture2D>("Fonts/"+page.Attribute("file")!.Value);
        foreach(var item in root.Element("chars")!.Elements("char"))
            glyphs[Value(item,"id")]=new(new Rectangle(Value(item,"x"),Value(item,"y"),Value(item,"width"),Value(item,"height")),Value(item,"xoffset"),Value(item,"yoffset"),Value(item,"xadvance"),Value(item,"page"));
    }
    private static int Value(XElement element,string name)=>int.Parse(element.Attribute(name)!.Value,System.Globalization.CultureInfo.InvariantCulture);
    private IEnumerable<(Glyph Glyph,int X,int Y)> Layout(string text,int wrap)
    {
        int x=0,y=0;
        foreach(char character in text)
        {
            if(character is '\n' or '^'){x=0;y+=lineHeight;continue;}
            if(!glyphs.TryGetValue(character,out var glyph)&&!glyphs.TryGetValue('?',out glyph))continue;
            if(wrap>0&&x>0&&x+glyph.Advance>wrap){x=0;y+=lineHeight;}
            yield return(glyph,x+glyph.X,y+glyph.Y);x+=glyph.Advance;
        }
    }
    public Vector2 Measure(string text,int wrap)
    {
        int width=1,height=lineHeight;
        foreach(var part in Layout(text,wrap)){width=Math.Max(width,part.X+Math.Max(part.Glyph.Source.Width,part.Glyph.Advance));height=Math.Max(height,part.Y+part.Glyph.Source.Height);}
        return new Vector2(width,height);
    }
    public void Draw(SpriteBatch batch,string text,int wrap,Color color)
    {foreach(var part in Layout(text,wrap))batch.Draw(pages[part.Glyph.Page],new Vector2(part.X,part.Y),part.Glyph.Source,color);}
}
#endif
