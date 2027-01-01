using UIKit;
using Foundation;
using System.Runtime.InteropServices;
using System.Text.Json;
using SteamLab.Farm;

public sealed partial class MobileHome {
    [DllImport("__Internal",EntryPoint="sd_lab_background")] static extern int InBackground();
    [DllImport("__Internal",EntryPoint="sd_lab_bg")] static extern int BackgroundStatus();
    [DllImport("__Internal",EntryPoint="sd_lab_finish")] static extern void FinishTransfer(int success);
    [DllImport("__Internal",EntryPoint="sd_lab_progress")] static extern void ReportProgress(int units);
    [DllImport("__Internal",EntryPoint="sd_lab_meter")] static extern long Meter(int index);
    static string Partial => Path.Combine(Root,"partial-413150-16826371");
    static bool Resuming => Directory.Exists(Path.Combine(Partial,"common","Stardew Valley"));
    bool transfer;
    long nextSample;
    int lastLease;
    UIView? privacyCover;
    public void Inactive(){
        Qr.Hidden=true;
        if((!network && !showingCloud) || (PresentedViewController?.View?.Window ?? View?.Window) is not { } window || privacyCover!=null)return;
        privacyCover=new UIView(window.Bounds){
            AutoresizingMask=UIViewAutoresizing.FlexibleWidth|UIViewAutoresizing.FlexibleHeight,
            BackgroundColor=Art.Color(0x23533e),UserInteractionEnabled=false};
        window.AddSubview(privacyCover);
    }
    public void Activate(){
        if(screen==Panel.Menu && !busy && deferredStart==null) RefreshHomeActions();
        ContinueLocal();
        privacyCover?.RemoveFromSuperview();privacyCover?.Dispose();privacyCover=null;
        Qr.Hidden=screen!=Panel.Scan;
        if(network||transfer)HasReturned();
        if(transfer && BackgroundStatus()<0)Cancel();
    }
    public void Background(){
        if(network && Away()==1)return;
        if(transfer && InBackground()>0)return;
        Cancel();
    }
    void SampleTransfer(int state, bool force=false){
        if(!transfer || !force && Environment.TickCount64<nextSample)return;
        nextSample=Environment.TickCount64+4000;
        int lease=BackgroundStatus();
        if(lease>0)lastLease=Math.Max(lease,lastLease);
        // Only aggregate counters, never raw Steam responses, IDs, paths, URLs, or auth data.
        var snapshot=new{step=state,at=DateTimeOffset.UtcNow.ToUnixTimeSeconds(),bytes=Meter(0),total=Meter(1),
            reused=Meter(2),retry=Meter(4),backgroundBytes=Meter(5),backgroundSamples=Meter(6),
            backgroundSeconds=Meter(7),rate=Meter(8),candidates=Meter(10),chunks=Meter(11),
            failures=Meter(12),timeouts=Meter(13),offered=Meter(17),unavailableTLS=Meter(18),other=Meter(19),unknown=Meter(20),probed=Meter(21),tlsFailures=Meter(22),bestMs=Meter(23),used=Meter(24),recoveries=Meter(25),changes=Meter(26),lastError=Meter(27),redirects=Meter(28),gapMs=Meter(29),activeMs=Meter(30),wireBytes=Meter(31),lease,peakLease=lastLease};
        try{
            var output=Path.Combine(Root,"transfer.json");
            File.WriteAllText(output+".tmp",JsonSerializer.Serialize(snapshot));
            File.Move(output+".tmp",output,true);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static string Size(long bytes)=>bytes>=1048576?$"{bytes/1048576d:F1} MB":$"{bytes/1024d:F0} KB";
    string TransferDetails(){
        long done=Meter(0),total=Meter(1),rate=Meter(8),reused=Meter(2);
        var mode=BackgroundStatus()==2?"已允许后台下载":"建议保持前台";
        if(Meter(3)==1)return $"已匹配 {Size(reused)}，仅补下载缺少或损坏的分块。\n{mode}";
        var retry=Meter(4)>0?"正在重试  ·  ":"";
        if(total==0)return $"{retry}正在获取游戏文件清单…\n{mode}";
        string left=rate>0&&total>done?TimeSpan.FromSeconds(Math.Min(359999,(total-done)/(double)rate)).ToString(@"hh\:mm\:ss"):"估算中";
        string line=reused>0?$"已复用 {Size(reused)}  ·  ":retry;
        return $"{Size(done)} / {Size(total)}    {Size(rate)}/秒\n{line}预计 {left}\n{mode}  ·  中断可续传";
    }
    void ConfirmDiscard()=>Show(Panel.Information,Sprite.Warning,"清除下载","清除未完成的下载？",
        "清除后需要重新下载。已校验的副本、原游戏、存档和 Mod 都会保留。","确认清除",Choice.Discard,"保留",Choice.Consent);
    void Discard(){
        if(busy)return;
        try{
            if(Directory.Exists(Partial))Directory.Delete(Partial,true);
            Consent();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            Problem("清除下载","无法清除临时文件，请稍后再试。",true);
        }
    }
}
