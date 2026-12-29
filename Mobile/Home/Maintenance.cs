using SteamLab;
using SteamLab.Farm;
using Foundation;

public sealed partial class MobileHome
{
    static string Framework => Path.Combine(NSBundle.MainBundle.BundlePath,"ios-framework.bin");

    async Task<LocalRepair.Result> Repair(LocalRepair.Mode mode,CancellationToken token)
    {
        var result=await Task.Run(()=>LocalRepair.Run(Area,Docs,Framework,mode,step=>
            BeginInvokeOnMainThread(()=>{
                if(busy && cancel?.Token==token && !token.IsCancellationRequested)
                    Working("游戏文件",step,null,Sprite.Chest,"本地校验");
            }),token),token);
        if(result.Updated!=null)previous=result.Updated;
        // Only anonymous counts. A diagnostic write cannot invalidate a successful install.
        try
        {
            string file=Path.Combine(Root,"maintenance.json");
            File.WriteAllText(file+".tmp",System.Text.Json.JsonSerializer.Serialize(new {
                mode=mode.ToString(),result.Retained,result.MissingOriginals,result.Restored,result.MissingContent,
                result.Installed,result.Seeded,result.SeedBytes,rebuilt=result.Updated!=null,
                at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            }));
            File.Move(file+".tmp",file,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return result;
    }

    void Sources(string message)=>Show(Panel.Information,Sprite.Chest,"补齐游戏文件","保留本地进度",
        message+"\n只从你已拥有的游戏获取原件，存档和模组不变。",
        "从 Steam 补齐",Choice.Consent,"本地文件",Choice.LocalFile);

    async Task Maintain(bool rebuild)
    {
        if(busy || previous==null)return;
        Running(true);
        using var source=new CancellationTokenSource();
        cancel=source;
        Working("正在核对本机文件","请保持应用在前台。");
        try
        {
            var result=await Repair(rebuild?LocalRepair.Mode.Rebuild:LocalRepair.Mode.Check,source.Token);
            if(result.MissingContent>0 || result.MissingOriginals>0)
            {
                Sources(result.MissingContent==0 && !rebuild
                    ? $"可用的原件已保留，尚缺 {result.MissingOriginals} 个适配原件。兼容的旧版仍可离线游玩。"
                    : $"缺少 {result.MissingOriginals} 个原件、{result.MissingContent} 个资源。请补齐后重试。");
                return;
            }
            Success("游戏文件",result.Updated!=null?"已在本机重新适配":"校验通过",
                $"3,561 个资源和 11 个原件已核对。\n补齐原件 {result.Retained} 个，修复资源 {result.Restored} 个，修复运行文件 {result.Installed} 个。\n\n可以离线开始游戏。");
        }
        catch(OperationCanceledException){ Cancelled(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            Show(Panel.Information,Sprite.Warning,"本地校验","无法完成文件操作",
                 "请检查可用空间和文件权限。上一版仍保留。","返回首页",Choice.Back);
        }
        catch(Exception){Sources("本地校验未通过。上一版仍保留。");}
        finally{cancel=null;Running(false);}
    }
}
