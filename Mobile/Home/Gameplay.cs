using Foundation;
using SteamLab;
using SteamLab.Farm;
using StarDuo.ModManagement;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using UIKit;

internal enum LocalDestination { Settings, Title, Latest, Configured }

public sealed partial class MobileHome
{
    internal Action<LocalDestination, LocalGame>? OpenHost;
    internal Func<LocalGame,CancellationToken,Task>? StageHost;
    internal Action<HomeCheckpoint?>? PresentSettings;
    private HomeCheckpoint? settingsCheckpoint;
    private bool settingsShown;
    bool opening;

    private void OpenSettings()
    {
        if (busy || opening || settingsShown || PresentedViewController != null || PresentSettings == null) return;
        settingsCheckpoint = HomeCheckpoint.Read(CheckpointDocuments);
        settingsShown = true;
        try { PresentSettings(settingsCheckpoint); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            settingsShown = false;
            Show(Panel.Information, Sprite.Warning, "设置与模组", "无法打开设置",
                "请检查本机存档目录和应用安装是否完整。", "返回首页", Choice.Back);
        }
    }

    // The launcher has applied preferences and already handled any cloud
    // conflict. Preserve its selection, including an explicit history ID.
    internal void StartConfigured()
    {
        CloudFarmId = ActiveCloudFarm();
        StartLocal(LocalDestination.Configured);
    }
    LocalDestination? deferredStart;
    // Offline device checks can stage local files before input is active.
    // No BLE, LAN discovery, login or transfer is started by this op.
    internal bool CanEnterLocal()
    {
        var state = View?.Window?.WindowScene?.ActivationState;
        return state == UISceneActivationState.ForegroundActive ||
            (state == UISceneActivationState.ForegroundInactive &&
             Environment.GetEnvironmentVariable("STARDUO_REMOTE_TEST_ROLE")=="offline" &&
             Environment.GetEnvironmentVariable("LAB_OPEN") is "play" or "settings");
    }
    async void StartLocal(LocalDestination destination = LocalDestination.Title)
    {
        if (opening || busy || OpenHost == null || StageHost == null) return;
        if (!CanEnterLocal())
        {
            deferredStart = destination;
            return;
        }
        deferredStart = null;
        bool configured = destination == LocalDestination.Configured;
        bool latest = destination == LocalDestination.Latest || (configured && NativeLauncher.ResumeSelection() == 1);
        var selected = configured ? settingsCheckpoint : displayed;
        if (latest && selected?.IsCurrent(CheckpointDocuments) != true)
        {
            CancelCloudLaunch();
            Menu();
            return;
        }
        using var token = new CancellationTokenSource();
        opening=true;
        cancel=token;
        Running(true);
        Working("正在打开游戏","第一次需要准备本机资源，之后会复用。",null,Sprite.Sprout,"本地游戏");
        try
        {
            var receipt = ReadReceipt() ?? throw new InvalidDataException("本地没有完整的校验记录。");
            var old=LocalRepair.RequiresUpdate(receipt,Framework);
            string slot=File.ReadAllText(Path.Combine(Area,"current"));
            if(!Guid.TryParseExact(slot,"N",out _))throw new InvalidDataException();
            var raw=Path.Combine(Area,slot,"Originals");
            if(old)
            {
                Working("正在更新游戏核心","优先使用已校验的本机原件。",null,Sprite.Sprout,"本地游戏");
                var repaired=await Repair(LocalRepair.Mode.Rebuild,token.Token);
                if(repaired.Updated==null && !LocalRepair.CanDeferUpgrade(receipt,Framework,repaired))
                {
                    opening=false;
                    Sources($"旧版仍保留。缺少 {repaired.MissingOriginals} 个原件、{repaired.MissingContent} 个资源。");
                    return;
                }
                receipt=repaired.Updated ?? receipt;
            }
            else if(!Directory.Exists(raw) || Directory.Exists(Path.Combine(Docs,"Stardew Valley")) &&
                     !File.Exists(Path.Combine(raw,Verifier.Main)))
            {
                // A 320 receipt can launch even if the four missing originals
                // cannot be backfilled yet. Never require login on this path.
                try{ await Repair(LocalRepair.Mode.Launch,token.Token); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){}
            }
            token.Token.ThrowIfCancellationRequested();
            if (!CanEnterLocal())throw new OperationCanceledException();
            var id = File.ReadAllText(Path.Combine(Area,"current"));
            if (!Guid.TryParseExact(id,"N",out _)) throw new InvalidDataException();
            var source = new LocalGame(Path.Combine(Area,id),receipt);
            if (!source.Present) throw new InvalidDataException();
            await StageHost(source,token.Token);
            // Never resume a different farm if the pointer changed during preparation.
            if (latest && selected?.IsCurrent(CheckpointDocuments) != true)
            {
                CancelCloudLaunch();
                destination = LocalDestination.Settings;
            }
            cancel=null;
            Running(false);
            OpenHost(destination, source);
        }
        catch(OperationCanceledException){
            opening=false;
            if (!token.IsCancellationRequested && !CanEnterLocal()) deferredStart = destination;
            Menu();
        }
        catch(Exception e)
        {
            opening=false;
            Report("local-start-failed",new {error=e.GetType().Name, reason=e.Message});
            if(e is TypeLoadException or FileLoadException or MissingMethodException){
                Show(Panel.Information,Sprite.Warning,"启动失败","游戏接口未加载",
                    "本地资源仍然保留。请检查运行核心版本，无需重新登录 Steam。","返回首页",Choice.Back);
                return;
            }
            if (e is IOException io && io is not FileNotFoundException && io is not DirectoryNotFoundException) {
                Show(Panel.Information,Sprite.Warning,"无法写入","请检查剩余空间",
                    "请预留 1 GB 可用空间后重试。不用重新下载。","返回首页",Choice.Back);
                return;
            }
            Show(Panel.Information,Sprite.Warning,"资源不完整","检查本机文件",
                "先从本机副本恢复游戏文件，存档和模组保持不变。","校验并修复",Choice.Repair,"返回",Choice.Back);
        }
        finally
        {
            if (!opening) CancelCloudLaunch();
            if (cancel==token) {cancel=null;Running(false);}
        }
    }
    void ContinueLocal()
    {
        if (deferredStart is not { } destination) return;
        deferredStart = null;
        BeginInvokeOnMainThread(()=>StartLocal(destination));
    }
}

// All game bytes come from the verifier's private version, never from the .app.
// The mutable Game folder is a separate launch copy. Saves, Mods and the
// signed SMAPI support files are never part of this index or its retirement set.
internal sealed class LocalGame(string root, Verifier.Receipt receipt)
{
    public string Core => Path.Combine(root,"CompiledCore.json");
    string Index => Path.Combine(root,"GameRuntimeManifest.json");
    string Runtime => Path.Combine(root,"GameRuntime");
    public bool Present => File.Exists(Core) && File.Exists(Index) && File.Exists(Path.Combine(Runtime,Verifier.Main))
        && GameResourceInstaller.IsInstalled(Runtime);
    public string Origin => receipt.Origin;
    public bool IsGameDependency(string file) => file!=Verifier.Main && receipt.Fingerprints.ContainsKey(file);

    public BundledRuntimeInstaller.Result Prepare(string documents, string graphics, CancellationToken token)
    {
        if (!Present || receipt.Origin is not ("offline-copy" or "steam-on-device") ||
            receipt.FrameworkSha256 != Verifier.Hash(graphics) || receipt.Version!="1.6.15.24356" ||
            receipt.Fingerprints is null || receipt.Fingerprints.Count != 11)
            throw new InvalidDataException("本机校验记录和游戏运行核心不匹配。");
        using var index = JsonDocument.Parse(File.ReadAllBytes(Index));
        using var signature = JsonDocument.Parse(File.ReadAllBytes(Core));
        var manifest = index.RootElement;
        if (manifest.GetProperty("id").GetString()!=receipt.IndexId ||
            manifest.GetProperty("files").GetArrayLength()!=3572 ||
            signature.RootElement.GetProperty("preparedSHA256").GetString()!=receipt.Fingerprints[Verifier.Main])
            throw new InvalidDataException("本机游戏索引与校验结果不一致。");
        using var tree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int assets=0;
        foreach(var file in manifest.GetProperty("files").EnumerateArray())
        {
            string name=file.GetProperty("path").GetString()!;
            string digest=file.GetProperty("sha256").GetString()!;
            if(name.StartsWith("Content/",StringComparison.Ordinal))
            {
                tree.AppendData(Encoding.UTF8.GetBytes(name+"\0"+digest+"\n"));
                assets++;
            }
            else if (!receipt.Fingerprints.TryGetValue(name,out var expected) || expected!=digest)
                throw new InvalidDataException("本地游戏程序集清单不匹配。");
        }
        if (assets!=3561 || Convert.ToHexStringLower(tree.GetHashAndReset())!=receipt.ContentSha256)
            throw new InvalidDataException("本地 Content 清单不匹配。");
        var dest = Path.Combine(documents,"Game");
        var result=BundledRuntimeInstaller.Install(Runtime,Index,dest,
            Path.Combine(documents,"RuntimeCache","LocalSteam","installed.json"), cancellation:token);
        // The game may bind an assembly while entering Start(), before the late SMAPI resolver.
        foreach(var item in receipt.Fingerprints)
            if (item.Key.EndsWith(".dll",StringComparison.Ordinal) && Verifier.Hash(Path.Combine(dest,item.Key))!=item.Value)
                throw new InvalidDataException("启动副本校验失败，请重新打开应用。");
        return result;
    }

    public string MapReader(string game, string cache)
        => Verifier.MapReader(game, cache, receipt.Fingerprints["xTile.dll"]);

    public void ResolveFrom(string game, string tile)
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var file=name.Name+".dll";
            if(!receipt.Fingerprints.ContainsKey(file)) return null;
            return context.LoadFromAssemblyPath(file == "xTile.dll" ? tile : Path.Combine(game,file));
        };
    }
}
