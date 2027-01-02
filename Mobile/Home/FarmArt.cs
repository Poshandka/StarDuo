using UIKit;
using CoreGraphics;
using Foundation;
using System.Runtime.InteropServices;

namespace SteamLab.Farm;

// Whole square pixels, no vector strokes. These assets are available before the first download.
enum Sprite { Cloud, Chest, Folder, Planet, Star, Sprout, Arrow, Tick, Help, Drop, Warning, Book, Spark, GitHub, RedBook, Door, Steam, Gear, Sun, Wheat, Leaves, Frond }
static class Art
{
    public const int Ink=0x562612, Dark=0x411c12, Paper=0xffdf9a, Muted=0x824420;
    public static UIColor Color(int c)=>UIColor.FromRGB((byte)(c>>16),(byte)(c>>8),(byte)c);
    public static UIFont Face(nfloat size)=>UIFont.FromName("Fusion-Pixel-12px-Prop-zh-Hans-Regular",size)
        ?? UIFont.SystemFontOfSize(size,UIFontWeight.Semibold)!;
    // Use native semibold glyphs at fractional safe-area sizes. Keep the pixel
    // typeface in the hanging subtitle and the existing modal sheets.
    public static UIFont HomeFace(double size) =>
        UIFont.SystemFontOfSize((nfloat)Math.Round(size), UIFontWeight.Semibold)!;
    public static UILabel Caption(string text,int lines=1,int color=Ink)=>new(){
        Text=text,TextAlignment=UITextAlignment.Center,TextColor=Color(color),Lines=lines,Font=Face(24),
        AdjustsFontSizeToFitWidth=true,MinimumScaleFactor=.72f,UserInteractionEnabled=false
    };
    public static UIImageView Picture(string file) {
        var img=UIImage.FromFile(Path.Combine(NSBundle.MainBundle.BundlePath,file))
            ?? throw new InvalidOperationException(file);
        var v=new UIImageView(img){ContentMode=UIViewContentMode.ScaleAspectFit,IsAccessibilityElement=false};
        v.Layer.MagnificationFilter=CoreAnimation.CALayer.FilterNearest;
        v.Layer.MinificationFilter=CoreAnimation.CALayer.FilterLinear;
        return v;
    }

    // Each row is painted in runs of identical pixels. No SF Symbols, emoji or game textures.
    static readonly Dictionary<char,int> Pigment=new() {
        ['#']=0x411e1a,['b']=0x863b21,['B']=0xad5327,['o']=0xe78023,['y']=0xffbc36,['a']=0xffe664,
        ['w']=0xfff9d2,['W']=0xffffff,['r']=0xca3433,['R']=0xee5f36,['d']=0x163855,['c']=0x285d99,
        ['C']=0x4288d7,['u']=0x61beff,['l']=0xadf4ff,['s']=0x104c3d,['g']=0x338441,['G']=0x75bf2e,
        ['L']=0xb6ef3b,['p']=0x55305a,['i']=0x333570,['v']=0x78419b
    };
    static string[] Pattern(Sprite icon)=>icon switch {
        Sprite.Steam=>[
            "......dddddd......","....dddddddddd....","...dddddddddddd...",
            "..ddddddddWWWddd..",".ddddddddWWdWWddd.",".dddddddWWdddWWdd.",
            "ddddddddWWdddWWddd","dddddddddWWdWWdddd","ddddddddWWWWWddddd",
            "WddddddWWWWddddddd","WWWdddWWWWdddddddd","ddWWWdWWWddddddddd",
            ".dddWWWWddddddddd.",".dddWWdWddddddddd.","..ddWWWWdddddddd..",
            "...dddddddddddd...","....dddddddddd....","......dddddd......"],
        Sprite.Gear=>[
            ".......####.......","...##..#ay#..##...","..#ay###yo###ay#..",
            ".#yoyyyyyyyyyyyo#.",".#oooyooooooyoBo#.","..#oyoo####ooyo#..",
            "..#yoo#ayya#ooy#..","##ayoo#y##y#ooya##","#yooo#y#..#y#oooy#",
            "#oooo#y#..#y#oooo#","##BooB#y##y#BooB##","..#ooB#oyyo#Boo#..",
            "..#oBoB####BoBo#..",".#ooBoooooooBBBo#.",".#oBooBBBBBBooBB#.",
            "..#BB###oB###BB#..","...##..#oB#..##...",".......####......."],
        Sprite.Sun=>[
            ".......o.......","..o....o....o..","...o.......o...",".....bbbbb.....",
            "....byyyyob....","...byaaayyob...","...byaayyyob...","oo.byyyyyyob.oo",
            "...byyyyyyob...","...byyyyyoob...","....boooyob....",".....bbbbb.....",
            "...o.......o...","..o....o....o..",".......o......."],
        Sprite.Leaves=>[
            "..............######","............##LLLLg#","...........#LLLwLGg#",
            ".....####.#LLwLGGg#.","...##LLL##LLLGGGgg#.","..#LLwLG#LLGGgggg#..",
            ".#LLLGGg#GGgggg##...","#LLGGgg#gg#####.....","#GGggg##s#..........",
            "#ggg##.##...........","####................"],
        Sprite.Frond=>[
            "..........oo....","...oy.....oyo...","....oyo....oyo..",
            "o....oo.....o...","..ooo....o.....o",".....oooo.ooooo."],
        Sprite.Wheat=>[
            "aa.............","yyo............",".yyo...a.......","..yo...yo......",
            "....o..yo......",".ay..o..o......","..yyo.o.o..y...",
            "...ooo.o...y...","........o..o...","....ayy..o.o...","......ooo.o....",
            "...........o...","............o..",".............o.","..............o"],
        Sprite.Cloud=>[
            ".......dddd.......",
            "......dWWWWd......",
            ".....dWWWWWld.....",
            "....dWWWWWWlldd...",
            "..dddWWWWWWWllld..",
            ".dWWWWWWddWWlllld.",
            "dWWWWWldCCdlWllld.",
            "dWWWlllduudlllllld",
            "dWlllllduudlllluud",
            "dllldddduudddduuud",
            ".duuduuluuuuudCcd.",
            "..ddcduuuuuudcdd..",
            "......duuuud......",
            ".......duud.......",
            "........dd........"],
        Sprite.Folder=>[
            ".######...........", "#ayyyyo#..........", "#yoooooo########..",
            "#oo############o#.", "#oo#wwwwwwwwww#o#.", "#oo#wwllllllll#o#.",
            "#o###############.", "##waaaaaaaaaaaaay#", "##ayyyyyyyyyyyyyy#",
            "##yyyyyyyyyyyyyyo#", "#byyyyyyyyyyyyyyo#", "#byyyyyyyyyyyyyyo#",
            "#BooooooooooooooB#", ".################."],
        Sprite.Chest=>[
            "...############...",
            "..#yaoyyyyyyooy#..",
            ".#ayoyoooooooyoy#.",
            "#ayoyBBBoBBBooyoy#",
            "#yoyBoBoBBoBoBoyy#",
            "#yoybbbbbbbbbboyo#",
            "#aaayyyyaaayyyyaa#",
            "#yyyooo#awa#oooyy#",
            "#bbbbbb#y#y#bbbbb#",
            "#ayaBBb#y#y#bBaya#",
            "#oyBoBo#oyo#oBByo#",
            "#oyBBBBB###BBBByo#",
            "#oybbbbbbbbbbbbyo#",
            "#yyoooooyyoooooyy#",
            ".################."],
        Sprite.Planet=>[
            "......dddddd......",
            "....ddllGGGGdd....",
            "...dlWWLGGGGGud...",
            "..dlWWLGGGGuuCud..",
            ".dulLGGGGguuCCuud.",
            ".dLuGGGGguuCCCgud.",
            "dLGuuGgguuCCCGGGud",
            "duGguuuuuCCCGGGGgd",
            "duGGGuuuCCCCCGGggd",
            "dCuLGGGGCCCCCGggcd",
            "dCuGGGGGgCCCcGgCcd",
            ".dCuGGGggCCcccCcd.",
            ".dCCGGggCCCcccccd.",
            "..dCgggCCccccccd..",
            "...dCggCccccccd...",
            "....ddcccccddd....",
            "......ddddd......."],
        Sprite.Star=>[
            ".....##.....","....#aa#....","....#aw#....","...#yway#...",
            "###aaayyy###","#wayyyyyyyo#",".#ayyoyyyo#.","..#yyoyyo#..",
            "..#yyayyo#..",".#yyo##yyo#.",".#yo#..#yo#.",".###....###."],
        Sprite.Sprout=>[
            "..........ssssss","........ssLLLLGs",".......sLLGGGGgs",
            "ssssss.sLGGGgggs","sLLLLGsLGggggss.","sGGGGLsgggsss...",
            ".sGGGgsgss......","..ssgggs........","....ssgs........",
            ".....sgs........","...###g###......","..#oyobBBb#.....",".#obbBBbbb#.....",".##########....."],
        Sprite.Arrow=>["##.....","#a#....","#ya#...","#yya#..","#yyya#.","#yyyyo#","#yyyob#","#yyob#.","#yob#..","#ob#...","#b#....","##....."],
        Sprite.Tick=>[
            ".............ss.","............sLGs","...........sLLGs","..........sLLGgs",
            ".........sLLGgs.","........sLLGgs..",".ss....sLLGgs...","sLGs..sLLGgs....",
            "sLLGssLLGgs.....",".sLLGLGGgs......","..sLGGGgs.......","...sGGgs........","....sgs.........",".....s.........."],
        Sprite.Help=>[
            "..#####..",".#wwwaa#.","#wa##yaa#","#ay##oya#","###.#oyy#","...#oyy#.","..#oyy#..",
            "..#yy#...","..####...",".........","..###....","..#ay#...","..#yo#...","..###...."],
        Sprite.Drop=>["...s...","..sLs..",".sLLGs.","sLLGggs","sGGgggs",".sgggs.","..sss.."],
        Sprite.Warning=>[
            "......##......",".....#ay#.....","....#ayyR#....","....#a##R#....","...#ay##oR#...",
            "...#ay##oR#...","..#ayy##ooR#..","..#ayyoRooR#..",".#ayyy##oooR#.",".#ayyy##oooR#.",
            "#yyyyooooooRR#","#ooRRRRRRRRRb#",".############."],
        Sprite.Door=>[
            ".....########.....","...##yyaaaayy##...","..#yooBBBBBBBoy#..",".#yoBB######BBoB#.",
            ".#oB##luuulu##Bo#.",".#oB#lCu#uCCu#Bo#.",".#yB#uuC#CCCu#By#.",".#oB##########Bo#.",
            ".#oB#oyoyyoBo#Bo#.",".#yB#yoBooBoo#By#.",".#oB#yoBooBoo#Bo#.",".#oB#yoBooB###Bo#.",
            ".#yB#yoBoo#wa#By#.",".#oB#yoBooB#y#Bo#.",".#oB#yoBooBoB#Bo#.",".#oB#ooBBoBBB#Bo#.",
            ".#oB##########Bo#.","#baaaaaayyyyyyyyb#","#BBBBBBBBBBBBBBBB#",".################."],
        Sprite.Book=>[
            "................","..####....####..",".#wwww####wwww#.","#ywwwww##wwwwwy#",
            "#ywwwyy##yywwwy#","#yboooo##ooooby#","#ywwwww##wwwwwy#","#yyooyo##oyooyy#",
            "#ywwwww##wwwwwy#","#oayyay##yayyao#","#o####y##y####o#","###bbb#yy#bbb###",
            "...###boob###...","......####......"],
        _=>["....w....","....w....","...waw...","..wawaw..","wwawwwaww","..wawaw..","...waw...","....w....","....w...."]
    };
    public static UIImage Icon(Sprite sprite) {
        if(Icons.TryGetValue(sprite,out var saved))return saved;
        if(sprite is Sprite.GitHub or Sprite.RedBook){
            var file=sprite==Sprite.GitHub?"github.png":"redbook.png";
            return Icons[sprite]=UIImage.FromFile(Path.Combine(NSBundle.MainBundle.BundlePath,"Author",file))
                ?? throw new InvalidOperationException(file);
        }
        var pixels=Pattern(sprite);
        using var format=new UIGraphicsImageRendererFormat{Scale=1,Opaque=false};
        using var renderer=new UIGraphicsImageRenderer(new CGSize(pixels.Max(r=>r.Length),pixels.Length),format);
        return Icons[sprite]=renderer.CreateImage(ctx=>{
            var c=ctx.CGContext;c.SetShouldAntialias(false);
            for(int y=0;y<pixels.Length;y++){
                var line=pixels[y];int x=0;
                while(x<line.Length){
                    char symbol=line[x];int start=x++;
                    while(x<line.Length&&line[x]==symbol)x++;
                    if(Pigment.TryGetValue(symbol,out int rgb))Block(c,start,y,x-start,1,rgb);
                }
            }
        });
    }
    static readonly Dictionary<Sprite,UIImage> Icons=new();
    public static UIImageView Glyph(Sprite sprite) {
        var v=new UIImageView(Icon(sprite)){ContentMode=UIViewContentMode.ScaleAspectFit,UserInteractionEnabled=false};
        v.Layer.MinificationFilter=v.Layer.MagnificationFilter=CoreAnimation.CALayer.FilterNearest;
        return v;
    }
    // Non-interactive corner art can sit just outside the paper edge.
    public static CGRect LeafFrame(double w, double h) {
        double size = Math.Min(w * .094, h * .31);
        return new CGRect(w - size * 1.53, -size * .21, size, size * .55);
    }
    public static void Block(CGContext c,int x,int y,int width,int height,int color){
        if(width<=0 || height<=0)return;
        c.SetFillColor(((color>>16)&255)/255f,((color>>8)&255)/255f,(color&255)/255f,1);
        c.FillRect(new CGRect(x,y,width,height));
    }
    public static void Box(CGContext c,int x,int y,int w,int h,int edge,int color){
        int k=Math.Min(edge,Math.Min(w,h)/2);
        Block(c,x,y+k,w,h-2*k,color);
        for(int a=0;a<k;a++){
            Block(c,x+k-a,y+a,w-2*k+2*a,1,color);
            Block(c,x+k-a,y+h-1-a,w-2*k+2*a,1,color);
        }
    }
    public static void Nail(CGContext c,int x,int y){
        Box(c,x-1,y-1,4,4,1,0xffce6c);
        Box(c,x-1,y-2,4,4,1,0x672e1e);
        Block(c,x,y-1,2,2,0xb67640);
        Block(c,x,y-1,1,1,0xffeca1);
        Block(c,x+1,y,1,1,0x894123);
    }
}

enum SurfaceKind { Honey, Pine, Small, Banner, Paper, Moss, Dock }

sealed class Surface : UIView {
    readonly SurfaceKind kind;
    public int Sections { get; set; } = 3;
    public bool Down {get; private set;}
    public void Press(bool down){if(Down==down)return;Down=down;SetNeedsDisplay();}
    public Surface(SurfaceKind style) {
        kind=style;Opaque=false;UserInteractionEnabled=false;
        BackgroundColor=UIColor.Clear;ContentMode=UIViewContentMode.Redraw;
    }
    public override void Draw(CGRect bounds){
        var c=UIGraphics.GetCurrentContext()!;
        c.SetShouldAntialias(false);
        bool panel=kind==SurfaceKind.Paper, small=kind is SurfaceKind.Small or SurfaceKind.Banner, gold=kind==SurfaceKind.Honey;
        int h=panel?Math.Max(80,(int)Math.Round(Bounds.Height/2.6)):small?26:34;
        int w=Math.Max(20,(int)Math.Round(Bounds.Width*h/Bounds.Height));
        c.ScaleCTM(Bounds.Width/w,Bounds.Height/h);
        void strip(int x,int y,int width,int ht,int rgb)=>Art.Block(c,x,y,width,ht,rgb);
        void layer(int a,int b,int d,int e,int edge,int rgb)=>Art.Box(c,a,b,w-a-d,h-b-e,edge,rgb);
        // Recessed edges around parchment; raised, stepped end grain on buttons.
        layer(0,1,0,0,4,0x502019);
        if(Down)c.TranslateCTM(0,1);
        layer(0,0,0,Down?1:2,4,Art.Dark);
        layer(1,1,1,2,3,0x9a4220);
        layer(2,1,2,4,2,0xffba49);
        layer(2,2,2,4,2,0xe78128);
        layer(3,2,3,5,1,0xffd06a);
        layer(3,3,3,5,1,0x96401b);
        layer(4,4,4,6,1,0xdda14e);
        if(kind==SurfaceKind.Moss){
            layer(0,0,0,Down?1:2,4,0x2a240b);
            layer(1,1,1,3,3,0x6e5515);
            layer(2,1,2,4,3,0xb7d73a);
            layer(3,2,3,5,2,0x305412);
            layer(4,3,4,7,1,Down?0x407007:0x568a0a);
            strip(5,3,w-10,1,0xc2e751);strip(6,4,w-12,1,0x91c72b);
            strip(5,6,w-11,2,0x679912);strip(4,h-12,w-8,3,0x457806);
            strip(5,h-9,w-10,2,0x326107);strip(4,h-6,w-8,1,0x4f360f);
            strip(7,11,8,1,0x679912);strip(w-22,19,15,1,0x477903);
        } else if(panel){
            layer(5,5,5,7,1,0xf1b761);
            layer(6,6,6,8,1,0xffdda0);
            layer(6,7,6,8,1,0xffe4a7);
            for(int y=6;y<h-8;y+=7){
                strip(2,y,1,3,0xf89432);strip(w-3,y+1,1,3,0xb05a25);
            }
        } else {
            int baseColor=Down?0xf5ae50:gold?0xffcb63:0xffda88;
            layer(4,4,4,7,1,baseColor);
            strip(5,4,w-10,1,Down?0xd17a34:0xfff1a5);
            strip(4,5,1,h-13,Down?0xef9c44:0xffeb98);
            strip(5,h-8,w-10,1,0xf6aa48);
            if(w>55 && !Down){
                int grain=gold?0xf7b64f:0xf8c470;
                // Shallow, irregular grain disappears toward the centre of the label.
                strip(5,8,12,1,grain);strip(15,7,6,1,grain);
                strip(w-22,6,11,1,0xffe39a);strip(w-14,7,9,1,grain);
                strip(5,h-11,10,1,grain);strip(13,h-12,9,1,grain);
                strip(w-19,h-11,14,1,grain);strip(w-25,h-10,8,1,grain);
                strip(w/2-12,h-9,17,1,grain);strip(w/2+11,6,8,1,grain);
            }
        }
        if(kind==SurfaceKind.Dock){
            for(int i=1;i<Sections;i++){
                int x=w*i/Sections;
                strip(x-1,2,1,h-6,0x823412);strip(x,3,1,h-8,0xffed9c);
                Art.Nail(c,x-1,3);Art.Nail(c,x-1,h-6);
            }
        }
        if(kind==SurfaceKind.Banner) {
            Art.Nail(c,8,h/2-1);Art.Nail(c,w-10,h/2-1);
        } else if(panel || w>44){
            foreach(var x in new[]{2,w-4}){
                Art.Nail(c,x+((x==2)?1:-1),3);
                Art.Nail(c,x+((x==2)?1:-1),h-6);
            }
        }
    }
}

sealed class WoodButton : UIButton {
    readonly Surface board;
    readonly UILabel words;
    readonly UIImageView? icon,arrow;
    readonly bool small;
    bool docked, vertical;
    public bool HomeStyle { get; init; }
    public void DockMode(bool active,bool stacked){
        if(docked==active && vertical==stacked)return;
        docked=active;vertical=stacked;
        board.Hidden=docked;
        if(arrow!=null)arrow.Hidden=docked;
        if(icon!=null)icon.Alpha=words.Alpha=1;
        SetNeedsLayout();
    }
    // Compact controls retain their accessible label in narrow iPad windows.
    public bool IconOnly {
        set { if(words.Hidden!=value){words.Hidden=value;SetNeedsLayout();} }
    }
    public void SetGlyph(Sprite value) { if(icon!=null)icon.Image=Art.Icon(value); }
    public string Caption { set { words.Text=value;AccessibilityLabel=value;SetNeedsLayout(); } }
    public WoodButton(string label,SurfaceKind style=SurfaceKind.Pine,Sprite? glyph=null,bool next=false) {
        small=style==SurfaceKind.Small;
        board=new Surface(style);AddSubview(board);
        if(glyph!=null){icon=Art.Glyph(glyph.Value);AddSubview(icon);}
        if(next){arrow=Art.Glyph(Sprite.Arrow);AddSubview(arrow);}
        words=Art.Caption(label);words.ShadowColor=Art.Color(0xffeeac);
        if(style==SurfaceKind.Moss){
            words.TextColor=Art.Color(0xfffbd6);
            words.ShadowColor=Art.Color(0x243c10);
        }
        AddSubview(words);
        IsAccessibilityElement=true;AccessibilityTraits=UIAccessibilityTrait.Button;
        AccessibilityLabel=label;
    }
    public override bool Highlighted {
        get=>base.Highlighted;
        set{base.Highlighted=value;if(board!=null){board.Press(value);SetNeedsLayout();}}
    }
    public override void LayoutSubviews(){
        base.LayoutSubviews();
        var w=Bounds.Width;var h=Bounds.Height;board.Frame=Bounds;
        var y=h*(Highlighted?.498:.465);
        if(docked && icon!=null){
            double edge=Math.Clamp(Math.Round(h*(vertical?.402:.494)),18,34);
            words.Font=Art.HomeFace(Math.Clamp(vertical?h*.225:h*.34,14,23));
            if(vertical){
                icon.Frame=new CGRect((w-edge)/2,y-h*.332,edge,edge);
                words.Frame=new CGRect(4,y+h*.055,Math.Max(0,w-8),h*.301);
            }else{
                double text=Math.Min(words.IntrinsicContentSize.Width,Math.Max(0,w-edge-19));
                double x=(w-text-edge-6)/2;
                icon.Frame=new CGRect(x,y-edge/2,edge,edge);
                words.Frame=new CGRect(x+edge+6,y-h*.31,text,h*.62);
            }
            icon.Alpha=words.Alpha=Highlighted?.63f:1;
            return;
        }
        var thumb=icon!=null;
        var iconOnly=words.Hidden||string.IsNullOrEmpty(words.Text);
        var x1=thumb?(small?h*.88:h*1.10):h*.28;
        var x2=arrow!=null?h*.80:h*.28;
        if(thumb){
            var size=h*(small?.55:.56);
            var center=iconOnly?w/2:h*.64;
            icon!.Frame=new CGRect(center-size/2,y-size/2,size,size);
        }
        if(arrow!=null)arrow.Frame=new CGRect(w-h*.57,y-h*.146,h*.17,h*.292);
        var pt=Math.Clamp((int)Math.Round(h*(small?.068:.066))*6,18,42);
        words.Font=HomeStyle?Art.HomeFace(Math.Clamp(h*(small?.365:.382),16,38)):Art.Face(pt);
        words.ShadowOffset=new CGSize(0,Math.Max(1,pt/16));
        words.Frame=new CGRect(x1,y-h*.35,Math.Max(0,w-x1-x2),h*.70);
    }
}

sealed class HangingSign : UIView {
    readonly Surface plaque=new(SurfaceKind.Banner);
    readonly UIImageView left=Art.Glyph(Sprite.Star),right=Art.Glyph(Sprite.Star);
    readonly UILabel label=Art.Caption("星露谷物语");
    public HangingSign(){
        BackgroundColor=UIColor.Clear;UserInteractionEnabled=false;Opaque=false;
        ContentMode=UIViewContentMode.Redraw;
        AddSubviews(plaque,left,right,label);
        label.ShadowColor=Art.Color(0xfff4b1);label.ShadowOffset=new CGSize(0,1.5);
    }
    public override void Draw(CGRect rect){
        var c=UIGraphics.GetCurrentContext()!;c.SetShouldAntialias(false);
        var unit=Bounds.Height/35;c.ScaleCTM(unit,unit);
        int w=(int)(Bounds.Width/unit);
        foreach(int x in new[]{15,w-18}){
            Art.Block(c,x,0,4,13,0x502318);Art.Block(c,x+1,1,2,10,0xe69c3b);
            for(int i=1;i<11;i+=3)Art.Block(c,x+1,i,2,1,0x8b4020);
        }
    }
    public override void LayoutSubviews(){
        base.LayoutSubviews();
        var h=Bounds.Height;var w=Bounds.Width;
        plaque.Frame=new CGRect(0,h*.27,w,h*.73);
        left.Frame=new CGRect(h*.44,h*.466,h*.3,h*.3);
        right.Frame=new CGRect(w-h*.74,h*.466,h*.3,h*.3);
        label.Font=Art.Face(Math.Clamp((int)Math.Round(h*.063)*6,16,36));
        label.Frame=new CGRect(h*.8,h*.3,w-1.6*h,h*.61);
    }
}

sealed class ProgressStrip : UIView {
    double? part;
    int offset;
    public void Update(double? fraction,int step){
        if(fraction==part && (part!=null || offset==step))return;
        part=fraction;offset=step;SetNeedsDisplay();
    }
    public ProgressStrip(){
        BackgroundColor=UIColor.Clear;UserInteractionEnabled=false;Opaque=false;ContentMode=UIViewContentMode.Redraw;
    }
    public override void Draw(CGRect rect){
        var c=UIGraphics.GetCurrentContext()!; c.SetShouldAntialias(false);
        const int w=160,h=12;
        c.ScaleCTM(Bounds.Width/w,Bounds.Height/h);
        Art.Box(c,0,0,w,h,2,0x72321b);Art.Box(c,1,1,w-2,h-2,2,0xb06329);
        Art.Box(c,2,2,w-4,h-4,1,0x743919);
        int x=3,n=(int)((w-6)*Math.Clamp(part??.22,0,1));
        if(part==null)x+=Math.Abs((offset*4)%(2*(w-6-n))-(w-6-n));
        Art.Block(c,x,3,n,6,0x3c8b32);Art.Block(c,x,3,n,4,0x91c633);
        Art.Block(c,x,3,n,1,0xcbec67);
        for(int i=10;i<w-6;i+=8)if(i>=x&&i<x+n)Art.Block(c,i,3,1,6,0x5b9f36);
    }
}

// These boards are purely decorative. Each link is an independent button.
sealed class AuthorPost : UIView
{
    bool hanging;
    public AuthorPost() {
        Opaque=false; BackgroundColor=UIColor.Clear; UserInteractionEnabled=false;
        ContentMode=UIViewContentMode.Redraw;
    }
    public void Hang(bool value) {
        if(hanging==value)return;
        hanging=value;SetNeedsDisplay();
    }
    public override void Draw(CGRect rect) {
        var c=UIGraphics.GetCurrentContext()!;
        c.SetShouldAntialias(false);
        int w=(int)Bounds.Width,h=(int)Bounds.Height;
        if(hanging){
            foreach(int x in new[]{(w-8)/4,w-(w-8)/4}){
                Art.Block(c,x-4,0,8,h,0x572612);
                Art.Block(c,x-2,0,4,h,0xffb546);
                for(int y=3;y<h;y+=8)Art.Block(c,x-3,y,6,2,0x9f461b);
            }
            return;
        }
        int post=w*2/5;
        Art.Block(c,post-3,0,21,h,Art.Dark);
        Art.Block(c,post,2,15,h-4,0x804123);
        Art.Block(c,post+2,2,4,h-4,0xc3783f);
        Art.Block(c,post+10,3,2,h-6,0x4d271c);
        Art.Box(c,0,9,w,33,7,Art.Dark);
        Art.Box(c,2,11,w-4,28,5,0xc58646);
        Art.Box(c,3,13,w-6,25,4,0x764023);
        Art.Block(c,8,14,w-16,2,0x955630);
        Art.Nail(c,7,24);Art.Nail(c,w-9,24);
        Art.Box(c,post-11,h-6,17,7,3,0x594931);
        Art.Box(c,post-10,h-6,13,5,2,0xa08b6a);
    }
}

sealed class AuthorButton : UIButton
{
    readonly UIImageView glyph;
    readonly UILabel words;
    bool hanging;
    public AuthorButton(string name,Sprite sprite) {
        Opaque=false;BackgroundColor=UIColor.Clear;ContentMode=UIViewContentMode.Redraw;
        glyph=Art.Glyph(sprite);words=Art.Caption(name);
        AddSubviews(glyph,words);
        AccessibilityLabel=name; IsAccessibilityElement=true;
        AccessibilityTraits=UIAccessibilityTrait.Button;
    }
    public void Hang(bool value){
        if(hanging==value)return;
        hanging=words.Hidden=value;SetNeedsDisplay();SetNeedsLayout();
    }
    public override bool Highlighted {
        get=>base.Highlighted;
        set{base.Highlighted=value;SetNeedsLayout();SetNeedsDisplay();}
    }
    public override void Draw(CGRect rect) {
        var c=UIGraphics.GetCurrentContext()!;
        c.SetShouldAntialias(false);
        int w=(int)Bounds.Width,h=(int)Bounds.Height;
        if(Highlighted)c.TranslateCTM(0,2);
        if(hanging){
            Art.Box(c,0,0,w,h-2,7,Art.Dark);
            Art.Box(c,2,2,w-4,h-7,5,0xfb9f32);
            Art.Box(c,4,4,w-8,h-10,4,0xffdf77);
            Art.Box(c,6,6,w-12,h-14,3,Art.Dark);
            Art.Nail(c,3,3);Art.Nail(c,w-5,3);
            return;
        }
        for(int y=0;y<h-2;y++){
            int edge=Math.Abs(2*y-(h-3))/3;
            int border=Math.Min(y,h-3-y);
            int left=Math.Max(0,6-border);
            Art.Block(c,left,y,w-left-edge,1,Art.Dark);
            if(border<2)continue;
            int tint=border==2?0xb7551b:border==3?0xfff4a7:y>h-9?0xde7824:y<h/3?0xffdb74:0xffc14d;
            Art.Block(c,left+2,y,w-left-edge-5,1,tint);
        }
        Art.Nail(c,6,h/2-1);
    }
    public override void LayoutSubviews(){
        base.LayoutSubviews();
        double h=Bounds.Height,w=Bounds.Width,size=Math.Round(h*(hanging?.715:.63));
        glyph.Frame=new CGRect(hanging?(w-size)/2:11,(h-size)/2+(Highlighted?1:-1),size,size);
        words.Font=UIFont.SystemFontOfSize((nfloat)Math.Min(h*.44,23),UIFontWeight.Bold)!;
        words.Frame=new CGRect(size+14,Highlighted?1:-1,Math.Max(0,w-size-14-h*.38),h);
    }
}
