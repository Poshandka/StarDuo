using UIKit;
using Foundation;
using CoreGraphics;
using CoreAnimation;
using System.Text.Json;
using System.Runtime.InteropServices;
using SteamLab;
using SteamLab.Farm;
using System.Text.Json.Serialization;

[JsonSerializable(typeof(Verifier.Receipt))]
internal partial class ReceiptJson : JsonSerializerContext {}

public sealed partial class MobileHome {
    enum Choice { None, Back, Check, Probe, Consent, StartSteam, OpenSteam, Stop, Password, Discard, LocalFile, Repair, Actions, Rebuild, Sources }
    enum Panel { Menu, Information, Progress, Scan, Login, Nodes }
    readonly UIImageView titleArt=Art.Picture("StarDuo.png");
    readonly UIImageView meadow=new() {ContentMode=UIViewContentMode.ScaleAspectFill,ClipsToBounds=true};
    readonly UIView home=new(),sheet=new(),shade=new();
    readonly HangingSign sign=new();
    readonly WoodButton play=new("从 Steam 下载",SurfaceKind.Honey,Sprite.Cloud,true);
    readonly ResumeButton resume = new();
    readonly WoodButton mainMenu = new("进入主菜单",SurfaceKind.Pine,Sprite.Door,true);
    readonly WoodButton open=new("本地校验",SurfaceKind.Pine,Sprite.Chest,true);
    readonly WoodButton internet=new("检测网络",SurfaceKind.Pine,Sprite.Planet,true);
    readonly WoodButton files=new("游戏文件",SurfaceKind.Pine,Sprite.Folder,true);
    readonly WoodButton cloud=new("云存档",SurfaceKind.Small,Sprite.Cloud);
    readonly WoodButton help=new("",SurfaceKind.Small,Sprite.Help);
    readonly WoodButton github=new("GitHub",SurfaceKind.Small,Sprite.GitHub);
    readonly WoodButton redBook=new("小红书",SurfaceKind.Small,Sprite.RedBook);
    readonly WoodButton history=new("已校验",SurfaceKind.Small,Sprite.Tick);
    readonly Surface board=new(SurfaceKind.Paper),tab=new(SurfaceKind.Banner);
    readonly UILabel heading=Art.Caption(""),status=Art.Caption("",2),body=Art.Caption("",0,Art.Muted);
    readonly WoodButton primary=new("",SurfaceKind.Honey),other=new("");
    readonly WoodButton loginBack=new("返回",SurfaceKind.Small),clearDownload=new("清除下载",SurfaceKind.Small);
    readonly UIImageView badge=Art.Glyph(Sprite.Star);
    readonly UIView white=new(){BackgroundColor=UIColor.White};
    readonly ProgressStrip progress=new();
    readonly UIImageView[] sparks=[Art.Glyph(Sprite.Spark),Art.Glyph(Sprite.Spark),Art.Glyph(Sprite.Spark),Art.Glyph(Sprite.Spark)];
    Panel screen;
    Choice mainAction,otherAction;
    bool? tallImage;
    NSTimer? pulse;
    int pulseStep;
    Verifier.Receipt? previous;
    string? lastStep;

    public override bool PrefersStatusBarHidden()=>true;
    public override bool PrefersHomeIndicatorAutoHidden=>true;

    internal Action? FailedLaunchSettings;
    void BuildMenu(){
        View!.BackgroundColor=Art.Color(0x36b8fc);
        View.AddSubviews(meadow,titleArt,home,shade,sheet);
        shade.BackgroundColor=UIColor.FromRGBA(23,34,52,76);
        home.AddSubviews(sign,play,resume,mainMenu,open,internet,files,history,github,redBook,cloud,help);
        play.AccessibilityIdentifier="StarDuo.Home.Start";
        mainMenu.AccessibilityIdentifier="StarDuo.Home.Title";
        mainMenu.AccessibilityHint="从主菜单新建游戏或选择存档";
        open.AccessibilityIdentifier="StarDuo.Home.Settings";
        resume.TouchUpInside+=(_,_)=>StartLocal(LocalDestination.Latest);
        mainMenu.TouchUpInside+=(_,_)=>StartLocal();
        cloud.AccessibilityIdentifier="StarDuo.Home.SteamCloud";
        cloud.AccessibilityLabel="Steam 云存档";
        cloud.AccessibilityHint="登录 Steam 比较和同步过夜存档";
        cloud.TouchUpInside+=(_,_)=>OpenCloud();
        files.TouchUpInside+=(_,_)=>FilesMenu();
        github.AccessibilityIdentifier="StarDuo.Home.GitHub";
        redBook.AccessibilityIdentifier="StarDuo.Home.RedBook";
        github.AccessibilityHint="打开 StarDuo 项目主页";
        redBook.AccessibilityHint="打开作者的小红书主页";
        github.TouchUpInside+=async(_,_)=>await OpenWebsite("GitHub","https://github.com/Poshandka/StarDuo");
        redBook.TouchUpInside+=async(_,_)=>await OpenWebsite("小红书","https://xhslink.com/o/3VwQf1aEJ3h");
        foreach(var star in sparks)home.AddSubview(star);
        help.AccessibilityLabel="使用说明";
        history.AccessibilityLabel="查看上次的校验记录";
        play.AccessibilityHint="先查看 Steam 登录和下载说明";
        titleArt.IsAccessibilityElement=true;
        titleArt.AccessibilityLabel="StarDuo 星露谷物语";
        Qr.Layer.MagnificationFilter=CALayer.FilterNearest;
        Qr.Layer.MinificationFilter=CALayer.FilterNearest;
        Qr.IsAccessibilityElement=true;
        Qr.AccessibilityLabel="Steam 登录二维码。请用官方 Steam 应用扫描。";
        sheet.AddSubviews(board,tab,heading,badge,status,body,white,Qr,progress,primary,other,loginBack,clearDownload);
        sheet.AddSubviews(testNodes,nodeList);
        internet.AccessibilityIdentifier="StarDuo.Home.Network";
        files.AccessibilityIdentifier="StarDuo.Home.Files";
        testNodes.AccessibilityIdentifier="StarDuo.Files.Network";
        testNodes.TouchUpInside+=async(_,_)=>await Run("network");
        loginBack.TouchUpInside+=(_,_)=>{if(!busy)Menu();};
        clearDownload.TouchUpInside+=(_,_)=>{if(!busy)ConfirmDiscard();};
        heading.AccessibilityTraits=UIAccessibilityTrait.Header;
        play.TouchUpInside+=(_,_)=>{if(previous!=null)StartLocal();else Consent();};
        open.TouchUpInside+=(_,_)=>{
            if(FailedLaunchSettings!=null){FailedLaunchSettings();return;}
            if(previous!=null)StartLocal(LocalDestination.Settings);else LocalInfo();
        };
        internet.TouchUpInside+=async(_,_)=>{if(previous!=null)FilesMenu();else await Run("network");};
        help.TouchUpInside+=(_,_)=>Guide();
        history.TouchUpInside+=(_,_)=>{if(previous!=null)ShowReceipt(previous);};
        primary.TouchUpInside+=async(_,_)=>await SelectAction(mainAction);
        other.TouchUpInside+=async(_,_)=>await SelectAction(otherAction);
        previous=ReadReceipt();
        Menu();
    }

    bool openingWebsite;
    async Task OpenWebsite(string name,string address){
        if(openingWebsite || busy || screen!=Panel.Menu || View?.Window==null)return;
        openingWebsite=true;
        try{
            // Never append session, device or download data to outbound links.
            using var url=new NSUrl(address);
            if(await UIApplication.SharedApplication.OpenUrlAsync(url,new UIApplicationOpenUrlOptions()))return;
            if(screen!=Panel.Menu || busy || View?.Window==null || PresentedViewController!=null)return;
            var prompt=UIAlertController.Create("无法打开"+name,"可以复制链接，稍后在浏览器中打开。",UIAlertControllerStyle.Alert);
            prompt.AddAction(UIAlertAction.Create("复制链接",UIAlertActionStyle.Default,_=>UIPasteboard.General.String=address));
            prompt.AddAction(UIAlertAction.Create("取消",UIAlertActionStyle.Cancel,null));
            PresentViewController(prompt,true,null);
        }finally{openingWebsite=false;}
    }

    static Verifier.Receipt? ReadReceipt(){
        try{
            string current=Path.Combine(Area,"current");
            if(!File.Exists(current))return null;
            string id=File.ReadAllText(current);
            if(!Guid.TryParseExact(id,"N",out _))return null;
            var file=new FileInfo(Path.Combine(Area,id,"verified.json"));
            if(!file.Exists || file.Length>65536)return null;
            var r=JsonSerializer.Deserialize(File.ReadAllText(file.FullName),ReceiptJson.Default.Receipt);
            return r is {AppId:413150,SteamBuild:16826371,Files:3561,Assemblies:11} ? r : null;
        }catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){return null;}
    }
    async Task SelectAction(Choice action){
        if(busy && action is not (Choice.Stop or Choice.OpenSteam))return;
        switch(action){
            case Choice.Back:Menu();break;
            case Choice.LocalFile:LocalInfo();break;
            case Choice.Check:await Run("local");break;
            case Choice.Repair:await Maintain(false);break;
            case Choice.Rebuild:await Maintain(true);break;
            case Choice.Sources:Sources("重新核对本地原件，或登录后补齐缺失分块。");break;
            case Choice.Actions:
                Show(Panel.Information,Sprite.Chest,"游戏文件","重新适配或补齐原件",
                    "重新适配会先核对本机原件，在新目录完成后才切换。缺少原件时，可从 Steam 补齐或导入本地文件。",
                    "重新适配",Choice.Rebuild,"补齐文件",Choice.Sources);
                loginBack.Hidden=false;break;
            case Choice.Probe:await Run("network");break;
            case Choice.Consent:Consent();break;
            case Choice.Discard:Discard();break;
            case Choice.Password:await Run("password");break;
            case Choice.StartSteam:await Run("steam");break;
            case Choice.OpenSteam:if(network && CanOpen()==1)OpenApp();break;
            case Choice.Stop:Cancel();break;
        }
    }

    void Menu(){
        EndPulse();screen=Panel.Menu;
        ClearNodes();
        play.Caption=Resuming?"继续下载":"从 Steam 下载";
        if(previous!=null) {
            play.Caption="开始游戏";play.SetGlyph(Sprite.Sprout);
            open.Caption="设置与模组";
        }
        if(FailedLaunchSettings!=null){
            play.Caption="请重开应用";
            play.Enabled=false;
            open.Caption="设置与模组";
        }
        RefreshHomeActions();
        home.Hidden=false;sheet.Hidden=shade.Hidden=true;
        internet.Hidden=previous!=null;
        files.Hidden=previous==null;
        cloud.Hidden=files.Hidden || FailedLaunchSettings!=null;
        history.Hidden=previous==null;titleArt.Hidden=false;
        View!.SetNeedsLayout();
    }
    void Show(Panel target,Sprite symbol,string title,string headline,string description,
        string label,Choice action,string back="",Choice alternate=Choice.None){
        var changed=screen!=target;
        primary.Enabled=other.Enabled=true;
        screen=target;
        sheet.Hidden=shade.Hidden=false;
        home.Hidden=titleArt.Hidden=true;
        badge.Image=Art.Icon(symbol);
        heading.Text=title;status.Text=headline;body.Text=description;
        primary.Caption=label;other.Caption=back;
        mainAction=action;otherAction=alternate;
        other.Hidden=alternate==Choice.None;
        loginBack.Hidden=target!=Panel.Login && alternate!=Choice.LocalFile && alternate!=Choice.Actions;
        clearDownload.Hidden=target!=Panel.Login || !Resuming;
        white.Hidden=target!=Panel.Scan;
        Qr.Hidden=white.Hidden||UIApplication.SharedApplication.ApplicationState!=UIApplicationState.Active;
        testNodes.Hidden=alternate!=Choice.Actions;
        if(target!=Panel.Nodes)ClearNodes();
        nodeList.Hidden=target!=Panel.Nodes;
        status.Hidden=body.Hidden=target==Panel.Nodes;
        badge.Hidden=target is Panel.Scan or Panel.Nodes;
        progress.Hidden=target!=Panel.Progress;
        if(progress.Hidden)EndPulse();
        View!.SetNeedsLayout();
        if(changed && !UIAccessibility.IsReduceMotionEnabled){
            sheet.Alpha=0;
            UIView.Animate(0.14,()=>sheet.Alpha=1);
        }
    }
    void FilesMenu()=>Show(Panel.Information,Sprite.Chest,"游戏文件","Stardew 独立版 · "+NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString")+" ("+NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion")+")",
        "先检查本机文件，只修复缺失或损坏的部分。\n存档、模组和设置会保留。","校验并修复",Choice.Repair,"更多方式",Choice.Actions);
    void Guide()=>Show(Panel.Information,Sprite.Book,"使用说明","在 iPad 上玩星露谷物语",
        "首次从 Steam 下载或校验本地文件，完成后进入游戏。有即时存档时可直接继续，点「进入主菜单」可新建或换档。\n\n点右下角问号左侧的云朵，比较 Steam 过夜进度。也可到「设置与模组」手动导入。两种安装各自保存数据。","知道了",Choice.Back);
    void Consent(){
        string details=previous!=null?"将先复用本机已验证文件。登录后由 Steam 核对分块并补齐差异。":Resuming?"上次进度已保留。重新验证购买许可后，将校验已有分块并补齐缺失内容。":
            "仅下载你已购买的游戏。建议预留 2 GB 空间。";
        Show(Panel.Login,Sprite.Cloud,Resuming?"继续下载":"从 Steam 下载","选择登录方式",
            details+"\n\n第三方实验版，直接连接 Steam。不会保存密码或验证码。",
            "扫码登录",Choice.StartSteam,"账号登录",Choice.Password);
        if(Simulator) {
            primary.Enabled=other.Enabled=false;
            body.Text="模拟器仅供界面预览，登录和下载请在 iPad 真机进行。";
        }
    }
    void LocalInfo()=>Show(Panel.Information,Sprite.Chest,"本地校验","放入原版游戏文件夹",
        "在「文件」中打开「在我的设备上」\n找到独立版「Stardew」，放入整个\nStardew Valley 文件夹。\n\n中途暂停的任务请返回首页点「继续下载」。",
        "开始校验",Choice.Check,"返回",Choice.Back);
    void Cancelled(){
        if(transfer && Resuming){
            Show(Panel.Information,Sprite.Sprout,"已暂停","下载进度已保留","下次登录后会重新核对文件，只补下载缺少或损坏的分块。","继续下载",Choice.Consent,"返回",Choice.Back);
            return;
        }
        Show(Panel.Information,Sprite.Sprout,"已取消","本次操作已停止","之前校验通过的文件会保留。","返回首页",Choice.Back);
    }
    void Success(string title,string headline,string details)=>Show(Panel.Information,Sprite.Tick,
        title,headline,details,"返回首页",Choice.Back);
    void ShowReceipt(Verifier.Receipt r){
        previous=r;
        string source=r.Origin=="steam-on-device"?"Steam 下载":"本地文件";
        Success("校验完成","游戏文件已准备好",
            $"{source}   ·   {r.Version}\n已核对 {r.Files:N0} 个资源文件。\n\n本机可离线游玩，存档与模组保存在独立版 Stardew 内。");
    }
    void Problem(string step,string error,bool steam){
        string message=error switch {
            "IOException"=>"无法读写文件，请检查存储空间。",
            "UnauthorizedAccessException"=>"请检查本机文件的访问权限。",
            "FileNotFoundException"=>"原文件已移动或缺失，请重新放入完整目录。",
            _=>error
        };
        Show(Panel.Information,Sprite.Warning,"校验未完成",step=="准备"?"检查游戏文件":step,message,
            steam?"下载说明":"重新校验",steam?Choice.Consent:Choice.Check,"返回",Choice.Back);
    }
    static (string,string) DownloadIssue(int code,long ready,long tested,long tlsFailures){
        if(code==621)return ("暂时无法获取下载列表","请稍后重试，或先检测网络。");
        if(code==622 || ready==0 && tested>0 && tlsFailures==tested)
            return ("未能建立安全连接","请检查系统时间，或换用其他网络后重试。");
        if(ready>0)return ("下载地址未通过校验","已停止连接，请稍后重试。");
        if(tested==0)return ("没有可用的下载节点","请稍后重试，或用「本地校验」导入游戏。");
        return ("未能连接下载节点",$"已测试 {tested} 个节点，均未连通。请换用其他网络后重试。");
    }
    void NetworkError(int n,bool steam,int code){
        string advice=n switch{
            -2 or -3=>"请在官方 Steam 应用内确认本人的登录请求后重试。",
            -4=>"请确认当前 Steam 账号已购买《星露谷物语》。",
            -5 or -6=>"目前支持 Windows 正式版 1.6.15.24356。",
            -7 or -8=>"未更改原有文件，请检查网络和存储空间后重试。",
            _=>"请检查无线网络，确认可以访问 Steam 后再试。"
        };
        if(n==-10)advice="请检查本机空间和文件权限。";
        advice=code switch {
            -1009 or -1020=>"iPad 无法联网。请在设置中确认「Stardew」可使用无线局域网。",
            -1003 or -1006=>"无法解析 Steam 服务地址。请检查无线网络，或换用手机热点后重试。",
            -1001 or -1004 or -1005=>"连接超时或中断。请检查当前网络，或换用手机热点后重试。",
            >= -1206 and <= -1200=>"安全连接未建立。请检查系统时间和网络，暂时不要扫码。",
            429=>"Steam 限制了请求频率，请稍后再试。",
            >= 400 and <= 599=>$"Steam 服务返回 HTTP {code}。请稍后重试。",
            601 or 602 or 605=>"Steam 未返回可用的服务器列表。请确认无线网络已完成认证。",
            603=>"本次二维码已过期，请重新申请。",
            610=>"账号名或密码有误。请用 Steam 账号名登录，也可以返回扫码。",
            611=>"此账号目前不可用，请在 Steam 官方应用核对账号状态。",
            612=>"本次登录已过期，请重新验证。",
            604=>"iPad 空间不足，请腾出空间后再试。",
            _=>advice
        };
        if(steam && Resuming)advice+="\n已保留进度，重新登录即可续传。";
        if(code is 620 or 621 or 622){
            var (headline,hint)=DownloadIssue(code,Meter(10),Meter(21),Meter(22));
            Show(Panel.Information,Sprite.Planet,"从 Steam 下载",headline,
                hint+(Resuming?"\n已保留下载进度。":"")+$"\n错误码 {code}","重试",Choice.Consent,"返回",Choice.Back);
            return;
        }
        if(code!=0)advice+=$"\n错误码 {code}";
        Show(Panel.Information,Sprite.Warning,steam?"下载未完成":"连接未完成",Message(n,0),advice,
            "重试",steam?Choice.Consent:Choice.Probe,"返回",Choice.Back);
    }
    void EndPulse(){
        pulse?.Invalidate();pulse?.Dispose();pulse=null;
    }
    void Working(string stage,string details,double? fraction=null,Sprite icon=Sprite.Sprout,string title="准备文件"){
        Show(Panel.Progress,icon,title,stage,details,"取消",Choice.Stop);
        progress.Update(fraction,pulseStep);
        if(fraction.HasValue || UIAccessibility.IsReduceMotionEnabled)EndPulse();
        else pulse??=NSTimer.CreateRepeatingScheduledTimer(.10, _=>{
            if(!UIAccessibility.IsReduceMotionEnabled)progress.Update(null,++pulseStep);
        });
    }
    void ShowNetworkStep(int n,int percent){
        bool same=n==3&&CanOpen()==1;
        var stamp=$"{n}.{percent}.{same}.{(n==6?Environment.TickCount64/800:0)}";
        if(lastStep==stamp&&screen!=Panel.Menu)return;
        lastStep=stamp;
        if(n==3){
            Show(Panel.Scan,Sprite.Cloud,"Steam 登录","请用官方 Steam 扫码","核对登录请求，请勿分享二维码。",
                same?"本机确认":"取消",same?Choice.OpenSteam:Choice.Stop,same?"取消":"",same?Choice.Stop:Choice.None);
            return;
        }
        if(n==6){
            bool checking=Meter(3)==1;
            var line=checking?"检查上次进度":Meter(1)>0?Message(n,percent):Meter(10)>0?"准备下载":"检测下载速度";
            Working(line,TransferDetails(),checking||Meter(1)==0?null:percent/100d,Sprite.Cloud,"从 Steam 下载");
            primary.Caption="暂停下载";
            return;
        }
        var link=n is 1 or 7;
        Working(link && !transfer?"正在检测 Steam 节点":Message(n,percent),
            link && !transfer?"正在检查下载节点和 Steam 连接，请保持应用在前台。":"请保持应用在前台。",null,
            link?Sprite.Planet:Sprite.Cloud,link?"检测网络":"从 Steam 下载");
    }
    void ShowVerificationStep(string s){
        var numbers=s.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(s.StartsWith("核对资源") && numbers.Length==4 && int.TryParse(numbers[1],out var done)
            && int.TryParse(numbers[3],out var total) && total>0){
            if(transfer)ReportProgress(855+done*100/total);
            Working("正在核对资源",$"{done:N0} / {total:N0}",(double)done/total,Sprite.Chest,"校验文件");return;
        }
        Working(s,transfer && BackgroundStatus()==2?"正在后台任务中校验。":"原文件会保留，请保持应用在前台。",null,Sprite.Chest,"本地适配");
    }

    static double Clamp(double value,double low,double high)=>Math.Clamp(value,low,high);
    static CGRect Frame(double x,double y,double w,double h)=>new(Math.Round(x*2)/2,Math.Round(y*2)/2,
        Math.Max(0,Math.Round(w*2)/2),Math.Max(0,Math.Round(h*2)/2));
    void LayoutFooter(double origin,double width,double by,double small,double pad){
        // Reserve the right edge for cloud and help. Compact the labels before
        // moving the project links off centre, without shrinking tap targets.
        double spacing=Math.Clamp(Math.Round(small*.20),8,14);
        double edge=width<440?12:pad;
        double left=origin+edge,right=origin+width-edge;
        double wide=small*2.75,extra=cloud.Hidden?0:small+spacing;
        bool compact=right-left<2*wide+2*small*2.90+extra+3*spacing;
        history.IconOnly=cloud.IconOnly=compact;
        double side=compact?small:wide;
        double helpX=right-small,cloudX=helpX-spacing-side;
        double start=left+side+spacing,end=(cloud.Hidden?helpX:cloudX)-spacing;
        double linkWidth=Math.Min(small*2.90,(end-start-spacing)*.5);
        bool icons=linkWidth<small*2.06;
        github.IconOnly=redBook.IconOnly=icons;
        double mid=Math.Min(origin+width/2,end-linkWidth-spacing/2);
        if(icons){
            linkWidth=small;
            spacing=Math.Max(0,(right-left-(cloud.Hidden?4:5)*small)/(cloud.Hidden?3:4));
            mid=left+2*small+1.5*spacing;
            cloudX=helpX-spacing-small;
        }
        history.Frame=Frame(left,by,side,small);
        github.Frame=Frame(mid-spacing/2-linkWidth,by,linkWidth,small);
        redBook.Frame=Frame(mid+spacing/2,by,linkWidth,small);
        cloud.Frame=Frame(cloudX,by,side,small);
        help.Frame=Frame(helpX,by,small,small);
    }

    public override void ViewDidLayoutSubviews(){
        base.ViewDidLayoutSubviews();
        var v=View!;var bounds=v.Bounds;double w=bounds.Width,h=bounds.Height;
        if(w<1 || h<1)return;
        bool tall=w<h;
        if(tallImage!=tall){
            tallImage=tall;
            using var image=UIImage.FromFile(Path.Combine(NSBundle.MainBundle.BundlePath,tall?"ValleyTall.png":"ValleyWide.png"));
            meadow.Image=image;
        }
        meadow.Frame=shade.Frame=home.Frame=bounds;
        var safe=v.SafeAreaInsets;
        double aw=w-safe.Left-safe.Right,ah=h-safe.Top-safe.Bottom;
        if(aw<=0 || ah<=0)return;
        double cx=safe.Left+aw*.5,cy=safe.Top+ah*.5;
        if(screen==Panel.Menu){
            if(previous!=null && FailedLaunchSettings==null){
                LayoutHomeActions(safe.Left,safe.Top,aw,ah);
                return;
            }
            double scale=Clamp(Math.Min(aw/530,Math.Min(aw,ah)/810),.76,1.33);
            double row=Math.Min(aw-32,338*scale),rh=Math.Min(Math.Max(52,80*scale),Math.Max(44,ah*.13));
            double gap=Math.Clamp(13*scale,6,Math.Max(7,ah*.017));
            double total=3*rh+2*gap;
            double small=Clamp(58*scale,44,72),pad=Math.Max(12,Math.Min(ah*.025,aw*.045));
            double by=h-safe.Bottom-small-pad*.75;
            double y=Math.Min(safe.Top+ah*(tall?.606:.659)-total*.5,by-total-gap);
            double plateH=Math.Min(71*scale,ah*.091);
            double logoW=Math.Min(Math.Min(aw*(tall?.826:.566),ah*.845),962);
            logoW=Math.Max(0,Math.Min(logoW,(y-safe.Top-plateH-32)*3.18));
            double logoY=Math.Max(safe.Top+6,Math.Min(safe.Top+ah*(tall?.135:.056),y-logoW/3-plateH-9));
            titleArt.Frame=Frame(cx-logoW/2,logoY,logoW,logoW/3);
            double sw=plateH*3.62;
            sign.Frame=Frame(cx-sw/2,logoY+logoW*.282,sw,plateH);
            play.Frame=Frame(cx-row/2,y,row,rh);
            open.Frame=Frame(cx-row/2,y+rh+gap,row,rh);
            files.Frame=internet.Frame=Frame(cx-row/2,y+2*(rh+gap),row,rh);
            LayoutFooter(safe.Left,aw,by,small,pad);
            LayoutSparks(cx,logoY,logoW,scale);
            return;
        }
        bool qr=screen==Panel.Scan,process=screen==Panel.Progress,login=screen==Panel.Login || !loginBack.Hidden;
        double unit=Clamp(Math.Min(aw/590,ah/690),.68,1.14);
        bool nodes=screen==Panel.Nodes;
        double width=Math.Min(aw-24,nodes?Math.Max(460,568*unit):548*unit);
        double height=Math.Min(ah-20,(nodes?652:qr?562:login?497:process?425:427)*unit);
        if(width<=0 ||height<=0)return;
        sheet.Frame=Frame(cx-width/2,cy-height/2,width,height);
        double tabH=58*unit,tabW=Math.Min(width-32,252*unit);
        board.Frame=Frame(0,tabH*.47,width,height-tabH*.47);
        tab.Frame=Frame((width-tabW)/2,0,tabW,tabH);
        heading.Frame=Frame((width-tabW)/2+20,0,tabW-40,tabH*.92);
        heading.Font=Art.Face((nfloat)(Math.Round(4*unit)*6));
        var inset=Math.Min(width*.1,35*unit);
        double buttonH=Clamp(66*unit,47,80),buttonY=height-buttonH-30*unit;
        double btnW=Math.Min((width-2*inset-14*unit)/2,187*unit);
        if(login){
            loginBack.Frame=Frame(clearDownload.Hidden && testNodes.Hidden?width*.35:inset,buttonY,width*.30,buttonH*.85);
            testNodes.Frame=Frame(width-inset-width*.40,buttonY,width*.40,buttonH*.85);
            clearDownload.Frame=Frame(width-inset-width*.36,buttonY,width*.36,buttonH*.85);
            buttonY-=buttonH+10*unit;
        }
        primary.Frame=Frame(width*.5+(other.Hidden?-btnW/2:7*unit),buttonY,btnW,buttonH);
        other.Frame=Frame(width*.5-7*unit-btnW,buttonY,btnW,buttonH);
        if(nodes){
            LayoutNodes(inset,tabH,width,buttonY,unit);
            return;
        }
        status.Font=Art.Face((nfloat)(Math.Round(5*unit)*6));
        body.Font=UIFont.SystemFontOfSize((nfloat)Clamp(19*unit,14,23),UIFontWeight.Medium)!;
        if(qr){
            status.Frame=Frame(inset,tabH+8*unit,width-2*inset,42*unit);
            var y=tabH+54*unit;
            var size=Math.Max(28, Math.Min(width-2*inset,buttonY-y-55*unit));
            white.Frame=Frame((width-size)/2,y,size,size);
            Qr.Frame=Frame((width-size)/2+size*.055,y+size*.055,size*.89,size*.89);
            body.Frame=Frame(inset,y+size,width-2*inset,buttonY-y-size);
        }else{
            double iconW=(process?52:62)*unit;
            badge.Frame=Frame((width-iconW)/2,tabH+12*unit,iconW,iconW);
            double y=tabH+iconW+17*unit;
            status.Frame=Frame(inset,y,width-2*inset,45*unit);
            y+=46*unit;
            if(process){
                progress.Frame=Frame(width*.16,y+8*unit,width*.68,25*unit);
                y+=36*unit;
            }
            body.Frame=Frame(inset,y,width-2*inset,buttonY-y-5*unit);
        }
    }

    // Only allow automated preview entry points on the dedicated simulator.
    void PreviewOrientation(){
        Console.WriteLine("Display font: "+Art.Face(24).Name);
        string? direction=Environment.GetEnvironmentVariable("LAB_ORIENTATION");
        if(direction is not ("wide" or "tall"))return;
        var mask=direction=="wide"? UIInterfaceOrientationMask.LandscapeRight:UIInterfaceOrientationMask.Portrait;
        if(direction=="tall" && View!.Bounds.Width<View.Bounds.Height)return;
        using var spec=new UIWindowSceneGeometryPreferencesIOS(mask);
        View?.Window?.WindowScene?.RequestGeometryUpdate(spec,e=>Console.Error.WriteLine(e.LocalizedDescription));
    }
    void PreviewScreen(string? test){
        switch(test){
            case "files":FilesMenu();break;
            case "cloud":OpenCloud();break;
            case "help":help.SendActionForControlEvents(UIControlEvent.TouchUpInside);break;
            case "local-info":open.SendActionForControlEvents(UIControlEvent.TouchUpInside);break;
            case "steam-info":play.SendActionForControlEvents(UIControlEvent.TouchUpInside);break;
            case "receipt":history.SendActionForControlEvents(UIControlEvent.TouchUpInside);break;
        }
    }
}
