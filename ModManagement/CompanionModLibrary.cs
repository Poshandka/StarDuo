#if !MACOS_PC_CORE
using UIKit;
using UniformTypeIdentifiers;
#endif
using Library = StarDuo.ModLibrary.ModLibrary;
using StarDuo.ModLibrary;

namespace StarDuo.ModManagement;

/// <summary>Publishes an in-game, next-launch library without blocking game updates.</summary>
public sealed class CompanionModLibrary
{
    private sealed record Row(long Token, ModState State);
    private readonly Lazy<Library> source;
    private Library library=>source.Value;
    private readonly bool loadingEnabled;
#if !MACOS_PC_CORE
    private readonly Func<UIViewController?> presenter;
#endif
    private readonly ModDiagnostics diagnostics;
    private readonly Dictionary<string, long> tokens = new(StringComparer.OrdinalIgnoreCase);
    private Row[] rows = [];
    private long nextToken;
    private bool busy, error;
    private bool showInformation;
    public ModPreview? GetPreview(string key)
    {
        var row=rows.FirstOrDefault(candidate=>candidate.State.Package.Key==key);
        return row is null?null:library.GetPresentation(row.State.Package).Preview;
    }
    private string message = "修改将在下次启动游戏时生效";
#if !MACOS_PC_CORE
    private UIDocumentPickerViewController? picker;
#endif
    public Func<string,bool>? SettingsAvailable { get; set; }
    public Action<string>? OpenSettings { get; set; }

#if MACOS_PC_CORE
    public CompanionModLibrary(Library library, ModDiagnostics diagnostics)
#else
    public CompanionModLibrary(Func<Library> open, Func<UIViewController?> presenter, ModDiagnostics diagnostics,bool loadingEnabled)
#endif
    {
#if MACOS_PC_CORE
        source=new Lazy<Library>(()=>library);loadingEnabled=true;
#else
        source=new Lazy<Library>(open);
        this.loadingEnabled=loadingEnabled;
        this.presenter = presenter;
#endif
        this.diagnostics = diagnostics;
        if(loadingEnabled)Refresh(this.library.GetStates());
        else message="本次为原版。可在 App 设置中启用 Mod。";
    }

    private void Refresh(IReadOnlyList<ModState> states)
    {
        rows = states.OrderBy(state => DisplayName(state.Package), StringComparer.CurrentCultureIgnoreCase)
            .Select(state =>
            {
                if (!tokens.TryGetValue(state.Package.UniqueID, out long token))
                    tokens[state.Package.UniqueID] = token = ++nextToken;
                return new Row(token, state);
            }).ToArray();
    }

    public void Publish(Action<string, object?> put)
    {
        put("modlib.count", rows.Length);
        put("modlib.startDisabled",loadingEnabled?0:1);
        put("modlib.busy", busy ? 1 : 0);
        put("modlib.error", error ? 1 : 0);
        put("modlib.message", message);
        put("modlib.pending", rows.Count(row => row.State.RequiresRestart));
        var launch = diagnostics.Current;
        var actual = rows.Select(row => ModDiagnosticView.Describe(row.State.Package, launch)).ToArray();
        put("modlib.loaded", rows.Where((row, index) => row.State.Package.ContentPackFor is null
            && actual[index].Code is "loaded" or "runtime-error" or "api-failed").Count());
        put("modlib.packs", rows.Where((row, index) => row.State.Package.ContentPackFor is not null
            && actual[index].Code is "content-pack" or "runtime-error").Count());
        put("modlib.failures", actual.Count(view => view.IsError));
        put("modlib.ready", launch?.ModsReady == true ? 1 : 0);
        put("modlib.healthy", launch?.Healthy == true ? 1 : 0);
        put("modlib.safeMode", launch?.SafeMode == true ? 1 : 0);
        put("modlib.recoveryPending", diagnostics.RecoveryRequested ? 1 : 0);
        put("modlib.previousFailure", diagnostics.FailureSummary());
        var catalog = rows.Select(row => row.State).ToArray();
        for (int index = 0; index < rows.Length; index++)
        {
            var row = rows[index]; var state = row.State; var package = state.Package;
            string key = "modlib." + index;
            put(key + ".token", row.Token);
            put(key + ".id", package.UniqueID);
            put(key + ".name", DisplayName(package));
            if(showInformation){
                var info=library.GetPresentation(package);
                put(key+".description",info.Description);
                if(info.Preview is {} art){put(key+".preview","mod-preview/"+package.Key);put(key+".caption",art.Caption);}
            }
            put(key + ".original", package.Name);
            put(key + ".version", package.Version);
            put(key + ".settings", SettingsAvailable?.Invoke(package.UniqueID) == true ? 1 : 0);
            put(key + ".enabled", package.Enabled && !package.PendingDelete ? 1 : 0);
            put(key + ".deleted", package.PendingDelete ? 1 : 0);
            put(key + ".pending", state.RequiresRestart ? 1 : 0);
            put(key + ".runtime", actual[index].Code);
            put(key + ".runtimeLabel", actual[index].Label);
            put(key + ".reason", actual[index].Reason);
            put(key + ".details", actual[index].Details);
            put(key + ".error", actual[index].IsError ? 1 : 0);
            put(key + ".dependencyReport", ModDiagnosticView.Dependencies(package, catalog, launch));
            put(key + ".status", !loadingEnabled ? (package.Enabled?"已勾选 · 本次未加载":"已停用") : package.PendingDelete ? "待删除 · 重启后移除"
                : state.RequiresRestart ? package.Enabled ? "待启用 · 重启后生效" : "待停用 · 重启后生效"
                : state.Activated ? "本次启动已选用" : "已停用");
            var dependencies = package.Dependencies.Where(value => value.IsRequired).Select(value => value.UniqueID).ToList();
            if (package.ContentPackFor is { } parent && !dependencies.Contains(parent, StringComparer.OrdinalIgnoreCase))
                dependencies.Add(parent);
            put(key + ".dependencies", string.Join("、", dependencies.Select(id =>
                rows.FirstOrDefault(value => value.State.Package.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase))
                    is { } dependency ? DisplayName(dependency.State.Package) : id)));
        }
    }

    public bool Handle(string action, long token)
    {
        if(action=="mod.open"){
            if(!source.IsValueCreated&&!busy)_=Work(()=>"本次为原版。可在 App 设置中启用 Mod。");
            return true;
        }
        if(action=="mod.info"){showInformation=true;return true;}
        if (action is not ("mod.safe-next" or "mod.safe-cancel" or "mod.import" or "mod.settings"
            or "mod.enable" or "mod.disable" or "mod.remove" or "mod.undo")) return false;
        if (busy) return true;
        if (action == "mod.safe-next")
        {
            _ = Work(() => { diagnostics.RequestRecovery(); return "已安排下次无 Mod 启动，请关闭并重新打开 App"; });
            return true;
        }
        if (action == "mod.safe-cancel")
        {
            _ = Work(() => { diagnostics.CancelRecoveryRequest(); return "已取消恢复启动，原勾选保留"; });
            return true;
        }
        if (action == "mod.import") { PickArchives(); return true; }
        var row = rows.FirstOrDefault(value => value.Token == token);
        if (row is null) return true; // A stale touch must never target another package.
        string id = row.State.Package.UniqueID;
        if (action == "mod.settings") { OpenSettings?.Invoke(id); return true; }
        if (action is "mod.enable" or "mod.disable")
            _ = Work(() =>
            {
                library.SetEnabled(id, action == "mod.enable");
                return "选择已保存，所需依赖会一起调整";
            });
        else if (action == "mod.remove")
            _ = Work(() => { library.Remove(id); return "已安排删除，重启前可撤销"; });
        else if (action == "mod.undo")
            _ = Work(() => { library.UndoRemove(id); return "已撤销删除，可重新勾选启用"; });
        return true;
    }

    private async Task Work(Func<string> change)
    {
        if (busy) return;
        busy = true; error = false; message = "正在处理…";
        try
        {
            // All library I/O is serialized here. Publish only reads the last
            // complete snapshot, even while a large archive is being extracted.
            var result = await Task.Run(() =>
            {
                string summary; bool failed = false;
                try { summary = change(); }
                catch (Exception failure) { summary = failure.Message; failed = true; }
                // A multi-ZIP selection may contain a valid archive followed
                // by an invalid one. Always publish the committed catalog.
                return (Message: summary, Error: failed, States: library.GetStates());
            });
            Refresh(result.States);
            message = result.Message; error = result.Error;
        }
        catch (Exception failure)
        {
            error = true; message = failure.Message;
        }
        finally { busy = false; }
    }

    private void PickArchives()
    {
#if MACOS_PC_CORE
        var path=MacCompanionPlatform.ChooseArchive();
        if(path is null)return;
        _=Work(()=>{using var stream=File.OpenRead(path);return $"已导入 {library.ImportZip(stream).Count} 个 Mod，重启后生效";});
#else
        if (presenter() is not { } owner || owner.PresentedViewController is not null) return;
        busy = true; error = false; message = "请选择作者发布的 Mod ZIP";
        picker = new UIDocumentPickerViewController([UTTypes.Zip], asCopy: true) { AllowsMultipleSelection = true };
        picker.WasCancelled += (_, _) =>
        {
            picker = null; busy = false; message = "已取消导入";
        };
        picker.DidPickDocumentAtUrls += async (_, args) =>
        {
            picker = null; busy = false;
            // Keep security-scoped access for the entire asynchronous import.
            var urls = args.Urls;
            var access = urls.Select(url => url.StartAccessingSecurityScopedResource()).ToArray();
            try
            {
                await Work(() =>
                {
                    int count = 0;
                    foreach (var url in urls)
                    {
                        using var file = File.OpenRead(url.Path ?? throw new IOException("The selected file has no local path."));
                        count += library.ImportZip(file).Count;
                    }
                    return $"已导入 {count} 个 Mod，重启后生效";
                });
            }
            finally
            {
                for (int index = 0; index < urls.Length; index++)
                    if (access[index]) urls[index].StopAccessingSecurityScopedResource();
            }
        };
        owner.PresentViewController(picker, true, null);
#endif
    }

    private static string DisplayName(ModPackage package) => package.UniqueID switch
    {
        "Pathoschild.ChestsAnywhere" => "随处开箱",
        "Pathoschild.ContentPatcher" => "Content Patcher",
        "Annosz.UiInfoSuite2" => "UI Info Suite 2",
        "Poltergeister.SeasonalCuteCharacters" => "季节服装",
        _ => package.Name
    };
}
