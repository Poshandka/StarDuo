using CoreGraphics;
using Foundation;
using System.Runtime.InteropServices;
using System.Text.Json;
using UIKit;
using SteamLab.Farm;

public sealed partial class MobileHome {
    [DllImport("__Internal",EntryPoint="sd_lab_nodes")]
    static extern int ReadNodes([Out] byte[]? buffer,int capacity);
    readonly WoodButton testNodes=new("检测网络",SurfaceKind.Small,Sprite.Planet);
    readonly UIScrollView nodeList=new() {
        AccessibilityIdentifier="StarDuo.Network.Nodes",
        ContentInsetAdjustmentBehavior=UIScrollViewContentInsetAdjustmentBehavior.Never,
        ShowsHorizontalScrollIndicator=false,AlwaysBounceHorizontal=false
    };
    readonly List<(UIView view,double height)> nodeViews=new();

    void ClearNodes(){
        foreach(var (view,_) in nodeViews)view.RemoveFromSuperview();
        nodeViews.Clear();
    }
    void AddNodeView(UIView item,double height){
        nodeList.AddSubview(item);
        nodeViews.Add((item,height));
    }

    void ShowNodes(bool connected,int error){
        const int green=0x215d3e, red=0x952d21;
        ClearNodes();
        Show(Panel.Nodes,Sprite.Planet,"Steam 节点","","","重新检测",Choice.Probe,"返回首页",Choice.Back);
        nodeList.ContentOffset=CGPoint.Empty;
        int size=ReadNodes(null,0);
        var data=new byte[size is >0 and <=131072?size:0];
        if(data.Length==0 || ReadNodes(data,data.Length)!=size){
            AddNodeView(Art.Caption("未取得检测结果，请重试。",2),90);
            return;
        }
        using var doc=JsonDocument.Parse(data);
        var report=doc.RootElement;
        var rows=report.GetProperty("rows").EnumerateArray().ToArray();
        int code=report.GetProperty("directoryError").GetInt32();
        bool received=report.GetProperty("receivedDirectory").GetBoolean();
        bool knownOnly=report.GetProperty("knownOnly").GetBoolean();
        int ready=rows.Count(x=>x.GetProperty("state").GetString()=="ok");
        var title=!received ? code==-1001?"获取下载列表超时":"未取得下载列表"
            :knownOnly?"没有符合条件的节点":$"{ready} / {rows.Length} 个节点可连通";
        var headline=Art.Caption(title,1,!knownOnly && ready>0?green:red);
        headline.AccessibilityTraits=UIAccessibilityTrait.Header;
        AddNodeView(headline,42);
        string link=connected?"Steam 握手成功":error==0?"Steam 握手未完成":$"Steam 连接失败（{error}）";
        var detail=!received?$"目录请求失败（{code}）。以下节点仅供检测，下载需要重新获取列表。"
            :knownOnly?"本次列表没有符合条件的下载节点。以下节点仅供检测。"
            :ready==0?"所有节点都没有连通，请稍后或换个网络重测。":"下载时优先使用大陆节点。延迟越低，响应越快。";
        if(received && report.GetProperty("failedQueries").GetInt32()>0)
            link+=$"  ·  部分目录请求失败（{code}）";
        var caption=Art.Caption(link+"\n"+detail,0,Art.Muted);
        AddNodeView(caption,64);
        foreach(bool backup in new[]{false,true}){
            var group=rows.Where(x=>x.GetProperty("backup").GetBoolean()==backup).ToArray();
            if(group.Length==0)continue;
            int passed=group.Count(x=>x.GetProperty("state").GetString()=="ok");
            var region=knownOnly?"已知大陆节点":backup?"备用节点":"大陆节点";
            var heading=Art.Caption($"   {region}    {passed} / {group.Length} 可连通");
            heading.TextAlignment=UITextAlignment.Left;
            heading.BackgroundColor=Art.Color(0xeab86d);
            heading.AccessibilityTraits=UIAccessibilityTrait.Header;
            AddNodeView(heading,38);
            foreach(var row in group){
                string host=row.GetProperty("host").GetString()!;
                string text=row.GetProperty("state").GetString() switch {
                    "ok"=>$"{row.GetProperty("ms").GetInt32()} ms","tls"=>"安全连接失败",
                    "timeout"=>"超时",_=>"未连通"
                };
                bool ok=row.GetProperty("state").GetString()=="ok";
                AddNodeView(new NodeRow(host,text,ok,ok?green:red),45);
            }
        }
        if(!knownOnly)AddNodeView(Art.Caption("仅检测 HTTPS 连通性，登录后会重新选择节点。",2,Art.Muted),54);
        View!.SetNeedsLayout();
    }

    void LayoutNodes(double inset,double tabHeight,double width,double buttons,double unit){
        double available=width-inset*2,top=tabHeight+7*unit;
        nodeList.Frame=Frame(inset,top,available,buttons-top-10*unit);
        double y=0;
        foreach(var (item,h) in nodeViews){
            double height=Math.Max(h*unit,h*.84);
            if(item is UILabel label){
                label.Font=label.AccessibilityTraits.HasFlag(UIAccessibilityTrait.Header)
                    ?Art.Face((nfloat)Math.Max(18,Math.Round(h/12*unit)*6))
                    :UIFont.SystemFontOfSize((nfloat)Clamp(16*unit,13,18),UIFontWeight.Medium)!;
                if(label.Lines!=1)height=Math.Max(height,label.SizeThatFits(new CGSize(available,500)).Height+8);
            }
            item.Frame=Frame(0,y,available,height);
            y+=height;
        }
        nodeList.ContentSize=new CGSize(nodeList.Bounds.Width,Math.Ceiling(y));
    }

    sealed class NodeRow:UIView {
        readonly UILabel name,outcome;
        readonly UIImageView icon;
        readonly UIView line=new(){BackgroundColor=Art.Color(0xe6b777)};
        public NodeRow(string host,string text,bool ok,int color){
            icon=Art.Glyph(ok?Sprite.Tick:Sprite.Warning);
            name=Art.Caption(host,1,Art.Dark);
            name.TextAlignment=UITextAlignment.Left;
            outcome=Art.Caption(text,1,color);
            outcome.TextAlignment=UITextAlignment.Right;
            IsAccessibilityElement=true;
            AccessibilityLabel=host+"，"+(ok?"可连通，":"")+text;
            AddSubviews(icon,name,outcome,line);
        }
        public override void LayoutSubviews(){
            base.LayoutSubviews();
            double w=Bounds.Width,h=Bounds.Height;
            double iconSize=Math.Min(h*.48,w*.065),right=Clamp(w*.23,63,102);
            double left=iconSize+12;
            icon.Frame=Frame(5,(h-iconSize)/2,iconSize,iconSize);
            name.Frame=Frame(left,0,w-left-right-8,h);
            name.Font=UIFont.SystemFontOfSize((nfloat)Clamp(h*.37,13,18),UIFontWeight.Medium)!;
            name.MinimumScaleFactor=.64f;
            outcome.Frame=Frame(w-right-5,0,right,h);
            outcome.Font=UIFont.SystemFontOfSize((nfloat)Clamp(h*.37,13,18),UIFontWeight.Semibold)!;
            line.Frame=Frame(0,h-1,w,1);
        }
    }
}
