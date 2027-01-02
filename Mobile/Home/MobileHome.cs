using Foundation;
using UIKit;
using CoreGraphics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SteamLab;

public sealed partial class MobileHome : UIViewController
{
    [DllImport("__Internal", EntryPoint="sd_lab_begin")]
    static extern void Begin(IntPtr image, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int probe);
    [DllImport("__Internal", EntryPoint="sd_lab_poll")]
    static extern int Poll(out int fraction);
    [DllImport("__Internal", EntryPoint="sd_lab_detail")]
    static extern int DetailCode();
    [DllImport("__Internal", EntryPoint="sd_lab_cancel")]
    static extern void Abort();
    [DllImport("__Internal", EntryPoint="sd_lab_open")] static extern void OpenApp();
    [DllImport("__Internal", EntryPoint="sd_lab_app_ok")] static extern int CanOpen();
    [DllImport("__Internal", EntryPoint="sd_lab_away")] static extern int Away();
    [DllImport("__Internal", EntryPoint="sd_lab_return")] static extern void HasReturned();
    static readonly string Docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    static readonly string Root=Path.Combine(NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.ApplicationSupportDirectory,NSSearchPathDomain.User)[0].Path!,"SteamLab");
    static string Area => Path.Combine(Root,"versions");
    static bool Simulator => ObjCRuntime.Runtime.Arch == ObjCRuntime.Arch.SIMULATOR;
    public readonly UIImageView Qr=new(){ContentMode=UIViewContentMode.ScaleAspectFit};
    bool busy,network,started;
    CancellationTokenSource? cancel;
    string phase="准备";

    public override void ViewDidLoad(){
        base.ViewDidLoad();
        Directory.CreateDirectory(Root);
        new StarDuo.ModManagement.SharedModFolder(Docs).EnsureInbox();
        // Only unfinished attempts from this isolated sandbox can be removed after a force quit.
        foreach (string parent in new[]{Root,Area}){
            if(!Directory.Exists(parent))continue;
            var prefix=parent==Area?".pending-":"steam-";
            foreach(var child in Directory.EnumerateDirectories(parent,prefix+"*"))
                if(Guid.TryParseExact(Path.GetFileName(child)[prefix.Length..],"N",out _))
                    try{Directory.Delete(child,true);}catch(IOException){}
        }
        using(var url=NSUrl.FromFilename(Root))url.SetResource(NSUrl.IsExcludedFromBackupKey,NSNumber.FromBoolean(true));
        BuildMenu();
    }
    public override void ViewDidAppear(bool animated){
        base.ViewDidAppear(animated);
        if(FailedLaunchSettings!=null)return;
        if(showingCloud && PresentedViewController == null) { CloudClosed(); return; }
        if(settingsShown && PresentedViewController == null){
            settingsShown=false;
            RefreshHomeActions();
        }
        if(started)return;
        started=true;
        if(previous!=null && Environment.GetEnvironmentVariable("LAB_OPEN") is "settings" or "play"){
            var button=Environment.GetEnvironmentVariable("LAB_OPEN")=="play"?play:open;
            BeginInvokeOnMainThread(()=>button.SendActionForControlEvents(UIControlEvent.TouchUpInside));
            return;
        }
        if(previous!=null && Environment.GetEnvironmentVariable("LAB_OPEN") is "check" or "adapt")
        {
            _=Maintain(Environment.GetEnvironmentVariable("LAB_OPEN")=="adapt");
            return;
        }
        // A Mac can start the same account-free connection check as the globe button.
        // No launch argument initiates login, accepts a challenge or starts a download.
        if(!Simulator){
            // Show the choices only. The user must tap the sign-in method on device.
            if(Environment.GetEnvironmentVariable("LAB_SHOW_STEAM_OPTIONS")=="1"){
                Consent();
                return;
            }
            if(Environment.GetEnvironmentVariable("LAB_CHECK_NETWORK")=="1")
                _=Run("network");
            else if(Environment.GetEnvironmentVariable("LAB_SHOW_INSTRUCTIONS")=="1")
                play.SendActionForControlEvents(UIControlEvent.TouchUpInside);
            return;
        }
        PreviewOrientation();
        string? test=Environment.GetEnvironmentVariable("LAB_TEST");
        if(test is "network" or "local" or "cancel" or "offline-net") _=Run(test);
        else PreviewScreen(test);
    }
    public void Cancel(){
        if (!busy || cancel?.IsCancellationRequested!=false)return;
        cancel.Cancel();
        if (network) Abort();
        Qr.Image=null;
        Working(transfer?"正在暂停":"正在取消",transfer?"已下载的分块将保留。":"正在结束本次操作。");
    }
    void Running(bool active){
        busy=active;
        UIApplication.SharedApplication.IdleTimerDisabled=active;
        if(!active) EndPulse();
    }
    string Message(int n,int percent)=>n switch{
        1=>"正在查询 Steam 服务器",2=>"请求一次性二维码",3=>"请用 Steam 扫码或在本机确认",7=>"检测 Steam 服务器握手",
        4=>"核对当前账号的游戏许可",5=>"检查公开版本与内容清单",6=>$"直接下载到 iPad   {percent}%",8=>"正在结束会话",9=>"正在验证 Steam 账号",
        -10=>"无法准备下载目录",-13=>"服务器握手未完成",-1=>"无法连接 Steam 目录服务", -2=>"Steam 登录未完成", -3=>"登录或许可查询失败",
        -4=>"当前账号未返回此游戏许可", -5=>"无法读取安装信息", -6=>"Steam 版本与实验清单不匹配",
        -7=>"下载未完成，未替换旧结果", -8=>"未通过下载目录检查", -9=>"已取消",_=>"未完成"};
    void Report(string kind,object data,bool networkCheck=false){
        var tmp=Path.Combine(Docs,"out.tmp");
        File.WriteAllText(tmp,JsonSerializer.Serialize(new {kind,data}));
        // Keep the preparation report even when a check is cancelled or throws.
        bool checking=previous!=null && networkCheck;
        File.Move(tmp,Path.Combine(Docs,checking?"network.json":"result.json"),true);
    }
    async Task Run(string mode, string? selectedFolder = null){
        void Record(string kind,object data)=>Report(kind,data,networkCheck:mode=="network");
        bool steam=mode is "steam" or "password";
        if(busy || (steam && Simulator))return;
        lastStep=null;
        Running(true);
        using var token=new CancellationTokenSource();cancel=token;
        transfer=steam;lastLease=0;nextSample=0;
        bool success=false;
        NSTimer? expiryWatch=null;
        string? staging=null;
        string local=selectedFolder ?? Path.Combine(Docs,"Stardew Valley");
        Working(mode is "local" or "cancel"?"读取本地文件":"连接 Steam","请保持应用在前台。");
        phase="准备";
        try{
            if(steam || mode is "network" or "offline-net"){
                if(steam && previous!=null)
                {
                    phase="核对现有文件";
                    Working(phase,"准备可复用的分块。");
                    await Repair(LocalRepair.Mode.Seed,token.Token);
                    token.Token.ThrowIfCancellationRequested();
                }
                staging=Partial;
                network=true;
                Begin(Qr.Handle,staging,mode=="password"?2:steam?0:1);
                int n;
                do {
                    await Task.Delay(160);
                    n=Poll(out var percent);
                    SampleTransfer(n);
                    if(!token.IsCancellationRequested && n>0 && n<10)
                        ShowNetworkStep(n,percent);
                } while(n>0&&n<10);
                Qr.Image=null;network=false;
                SampleTransfer(n,true);
                if(n==-9)throw new OperationCanceledException();
                token.Token.ThrowIfCancellationRequested();
                if(n==11 && !steam){
                    ShowNodes(true,0);
                    Record("directory",new {ok=true,websocket=true,authenticated=false,offered=Meter(17),eligible=Meter(10),unavailableTLS=Meter(18),other=Meter(19),unknown=Meter(20),probed=Meter(21),tlsFailures=Meter(22),bestMs=Meter(23),used=Meter(24),recoveries=Meter(25),changes=Meter(26),lastError=Meter(27),redirects=Meter(28),gapMs=Meter(29),activeMs=Meter(30),wireBytes=Meter(31)});return;
                }
                if(n!=10 ||!steam) {
                    int code=DetailCode();
                    if(steam)NetworkError(n,true,code);
                    else ShowNodes(false,code);
                    Record("network-failed",new {stage=n,code,offered=Meter(17),eligible=Meter(10),unavailableTLS=Meter(18),other=Meter(19),unknown=Meter(20),probed=Meter(21),tlsFailures=Meter(22),bestMs=Meter(23),used=Meter(24),recoveries=Meter(25),changes=Meter(26),lastError=Meter(27),redirects=Meter(28),gapMs=Meter(29),activeMs=Meter(30),wireBytes=Meter(31)});
                    return;
                }
                local=Path.Combine(staging,"common","Stardew Valley");
                expiryWatch=NSTimer.CreateRepeatingScheduledTimer(.5, _=>{
                    if(BackgroundStatus()<0 && cancel==token)token.Cancel();
                });
                if(BackgroundStatus()<0)throw new OperationCanceledException();
                ReportProgress(855);
            }
            var framework=Path.Combine(NSBundle.MainBundle.BundlePath,"ios-framework.bin");
            var r=await Task.Run(()=>Verifier.Prepare(local,Area,framework,steam,s=>{
                phase=s;
                BeginInvokeOnMainThread(()=>{if(busy && !token.IsCancellationRequested && cancel==token) ShowVerificationStep(s);});
                if (mode=="cancel" && s.StartsWith("核对资源")) token.Cancel();
            },token.Token));
            success=true;ShowReceipt(r);
            Record("prepared",r);
        }catch(OperationCanceledException){
            Cancelled();Record("cancelled",new {phase});
        }catch(Exception ex){
            var reason=ex is InvalidDataException ? ex.Message : ex.GetType().Name;
            Problem(phase,reason,steam);
            Record("failed",new{phase,error=ex.GetType().Name,reason});
            if (Simulator) Console.Error.WriteLine(ex);
        }finally{
            expiryWatch?.Invalidate();expiryWatch?.Dispose();
            if(transfer){
                SampleTransfer(success?20:token.IsCancellationRequested?-9:Poll(out _),true);
                FinishTransfer(success?1:0);
            }
            transfer=false;
            if(success && steam && staging!=null && Directory.Exists(staging)) {
                try {Directory.Delete(staging,true);} catch(Exception e) when(e is IOException or UnauthorizedAccessException){body.Text+="\n可以在下载页清除暂存文件。";}
            }
            Qr.Image=null;network=false;cancel=null;Running(false);
        }
        if(success) StartLocal();
    }
}
