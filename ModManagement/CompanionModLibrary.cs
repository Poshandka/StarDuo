#if !MACOS_PC_CORE
using UIKit;
using UniformTypeIdentifiers;
#endif
using Library = StarDuo.ModLibrary.ModLibrary;
using StarDuo.ModLibrary;
using System.Collections.Concurrent;

namespace StarDuo.ModManagement;

/// <summary>Publishes an in-game, next-launch library without blocking game updates.</summary>
public sealed class CompanionModLibrary
{
    private sealed record Row(long Token, ModCatalogEntry Entry)
    {
        public string Title { get; } = Entry.Title;
    }
    private readonly Lazy<Library> source;
    private Library library=>source.Value;
    private readonly bool loadingEnabled;
#if !MACOS_PC_CORE
    private readonly Func<UIViewController?> presenter;
#endif
    private readonly ModDiagnostics diagnostics;
    private readonly object catalogGate = new();
    private readonly Dictionary<string, long> tokens = new(StringComparer.OrdinalIgnoreCase);
    private volatile Row[] rows = [];
    private ModLaunchRecord? catalogLaunch;
    private long nextToken;
    private volatile bool busy, error;
    private int openSurfaces;
    private bool legacyOpen;
    private volatile bool wantsAllDetails;
    private bool catalogLoaded;
    private readonly HashSet<string> requestedDetails = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ModPresentation> details = new(StringComparer.Ordinal);
    public ModPreview? GetPreview(string key) => details.TryGetValue(key, out var info) ? info.Preview : null;
    private volatile string message = "修改将在下次启动游戏时生效";
#if !MACOS_PC_CORE
    private UIDocumentPickerViewController? picker;
#endif
    public Func<string,bool>? SettingsAvailable { get; set; }
    public Action<string>? OpenSettings { get; set; }
    public Func<bool>? OpenRadianceTuner { get; set; }
    public bool IsOpen => openSurfaces != 0 || legacyOpen;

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
        if (!loadingEnabled) message = "本次为原版。可在 App 设置中启用 Mod。";
    }

    private void Refresh(IReadOnlyList<ModState> states)
    {
        lock (catalogGate) SetCatalog(states, diagnostics.Current);
        if (wantsAllDetails) RequestDetails(states.Select(state => state.Package));
    }

    private void RequestDetails(IEnumerable<ModPackage> packages)
    {
        ModPackage[] pending;
        lock (requestedDetails) pending = packages.Where(package => requestedDetails.Add(package.Key)).ToArray();
        if (pending.Length > 0)
            _ = Task.Run(() =>
            {
                foreach (var package in pending)
                    details[package.Key] = library.GetPresentation(package);
            });
    }

    private void SetCatalog(IReadOnlyList<ModState> states, ModLaunchRecord? launch)
    {
        rows = ModCatalogEntry.Build(states, launch).Select(entry =>
        {
            if (!tokens.TryGetValue(entry.Package.UniqueID, out long token))
                tokens[entry.Package.UniqueID] = token = ++nextToken;
            return new Row(token, entry);
        }).ToArray();
        catalogLaunch = launch;
    }

    private (Row[] Rows, ModLaunchRecord? Launch) ReadCatalog()
    {
        lock (catalogGate)
        {
            var launch = diagnostics.Current;
            if (!ReferenceEquals(catalogLaunch, launch))
                SetCatalog(rows.Select(row => row.Entry.State).ToArray(), launch);
            return (rows, launch);
        }
    }

    public void Publish(Action<string, object?> put)
    {
        put("modlib.batch", 1);
        if (!IsOpen) return;
        // Loading diagnostics are immutable snapshots. Reuse the sorted rows and
        // dependency lookups across game frames until a selection or result changes.
        var (rows, launch) = ReadCatalog();
        put("modlib.count", rows.Length);
        put("modlib.detailOnDemand", 1);
        put("modlib.startDisabled",loadingEnabled?0:1);
        put("modlib.busy", busy ? 1 : 0);
        put("modlib.error", error ? 1 : 0);
        put("modlib.message", message);
        put("modlib.selected", rows.Count(row => row.Entry.Selected));
        put("modlib.selectable", rows.Count(row => !row.Entry.Package.PendingDelete));
        put("modlib.pending", rows.Count(row => row.Entry.State.RequiresRestart));
        put("modlib.loaded", rows.Count(row => row.Entry.Package.ContentPackFor is null
            && row.Entry.Runtime.Code is "loaded" or "runtime-error" or "api-failed"));
        put("modlib.packs", rows.Count(row => row.Entry.Package.ContentPackFor is not null
            && row.Entry.Runtime.Code is "content-pack" or "runtime-error"));
        put("modlib.failures", rows.Count(row => row.Entry.Runtime.IsError));
        put("modlib.ready", launch?.ModsReady == true ? 1 : 0);
        put("modlib.healthy", launch?.Healthy == true ? 1 : 0);
        put("modlib.safeMode", launch?.SafeMode == true ? 1 : 0);
        put("modlib.recoveryPending", diagnostics.RecoveryRequested ? 1 : 0);
        put("modlib.previousFailure", diagnostics.FailureSummary());
        for (int index = 0; index < rows.Length; index++)
        {
            var row = rows[index]; var entry = row.Entry; var state = entry.State; var package = entry.Package;
            string key = "modlib." + index;
            put(key + ".token", row.Token);
            put(key + ".id", package.UniqueID);
            put(key + ".name", row.Title);
            if (details.TryGetValue(package.Key, out var info))
            {
                put(key + ".description", info.Description);
                if (info.Preview is { } art) { put(key + ".preview", "mod-preview/" + package.Key); put(key + ".caption", art.Caption); }
            }
            put(key + ".original", package.Name);
            put(key + ".version", package.Version);
            if (state.Perspective is { } perspective)
            {
                bool? value = perspective.Enabled.HasValue ? ShaderPerspectiveControl.LiveValue ?? perspective.Enabled : null;
                put(key + ".perspective", value is true ? "on" : value is false ? "off" : "unavailable");
                put(key + ".perspectiveHint", perspective.Error ?? ShaderPerspective.Hint);
            }
            put(key + ".settings", SettingsAvailable?.Invoke(package.UniqueID) == true ? 1 : 0);
            put(key + ".enabled", entry.Selected ? 1 : 0);
            put(key + ".deleted", package.PendingDelete ? 1 : 0);
            put(key + ".pending", state.RequiresRestart ? 1 : 0);
            put(key + ".runtime", entry.Runtime.Code);
            put(key + ".runtimeLabel", entry.Runtime.Label);
            put(key + ".reason", entry.Runtime.Reason);
            put(key + ".details", entry.Runtime.Details);
            put(key + ".error", entry.Runtime.IsError ? 1 : 0);
            put(key + ".attention", entry.NeedsAttention ? 1 : 0);
            if (entry.Selected && entry.DependencyWarning.Length > 0) put(key + ".warning", entry.DependencyWarning);
            put(key + ".dependencyReport", entry.DependencyReport);
            put(key + ".status", !loadingEnabled ? (package.Enabled?"已勾选 · 本次未加载":"已停用") : package.PendingDelete ? "待删除 · 重启后移除"
                : state.RequiresRestart ? package.Enabled ? "待启用 · 重启后生效" : "待停用 · 重启后生效"
                : state.Activated ? "本次启动已选用" : "已停用");
            put(key + ".dependencies", entry.DependencyNames);
        }
    }

    public void KeepPresentedSurfaces(bool local, bool remote)
    {
        if (!local) openSurfaces &= ~1;
        if (!remote) openSurfaces &= ~2;
        if (!local && !remote) legacyOpen = false;
    }

    public bool Handle(string action, long token)
    {
        if (action == "mod.open")
        {
            if (token is 1 or 2) openSurfaces |= (int)token;
            else legacyOpen = true;
            ShaderPerspectiveControl.BindLoadedMod();
            if (!busy && (!catalogLoaded || rows.Any(row => row.Entry.State.Perspective is not null)))
                _ = Work(() => loadingEnabled ? "修改将在下次启动游戏时生效" : "本次为原版。可在 App 设置中启用 Mod。");
            return true;
        }
        if (action == "mod.close")
        {
            if (token is 1 or 2) openSurfaces &= ~(int)token;
            return true;
        }
        if (action == "mod.info") // Older paired clients expect descriptions for the whole catalog.
        {
            wantsAllDetails = true;
            RequestDetails(rows.Select(row => row.Entry.Package));
            return true;
        }
        if (action == "mod.detail")
        {
            if (rows.FirstOrDefault(row => row.Token == token) is { } item) RequestDetails([item.Entry.Package]);
            return true;
        }
        if (action is "mod.bulk.enable.all" or "mod.bulk.disable.all"
            || action.StartsWith("mod.bulk.enable/", StringComparison.Ordinal)
            || action.StartsWith("mod.bulk.disable/", StringComparison.Ordinal))
        {
            if (!busy) ApplyBatch(action);
            return true;
        }
        if (action is not ("mod.safe-next" or "mod.safe-cancel" or "mod.import" or "mod.settings" or "mod.radiance"
            or "mod.enable" or "mod.disable" or "mod.remove" or "mod.undo" or "mod.perspective.on" or "mod.perspective.off")) return false;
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
        string id = row.Entry.Package.UniqueID;
        if (action == "mod.radiance")
        {
            if (!row.Entry.Package.PendingDelete && string.Equals(id, Library.RadianceId, StringComparison.OrdinalIgnoreCase))
            {
                bool opened = OpenRadianceTuner?.Invoke() == true;
                error = !opened;
                message = opened ? "调色盘已在游戏主屏打开" : "请加载 SDV-Radiance，回到可自由走动的农场后再打开调色盘";
            }
            return true;
        }
        if (action == "mod.settings") { OpenSettings?.Invoke(id); return true; }
        if (action is "mod.perspective.on" or "mod.perspective.off")
        {
            if (row.Entry.State.Perspective?.Enabled is null || row.Entry.Package.PendingDelete) return true;
            try
            {
                bool enabled = action == "mod.perspective.on";
                bool live = ShaderPerspectiveControl.Set(library, row.Entry.Package, enabled);
                string status = enabled ? "已开启三维透视" : "已关闭三维透视";
                _ = Work(() => status + (live ? "，本次游戏已生效" : "，下次加载此 Mod 时生效"));
            }
            catch (Exception failure) { error = true; message = "无法保存三维透视设置。" + failure.GetBaseException().Message; }
            return true;
        }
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

    private void ApplyBatch(string action)
    {
        bool enable = action.StartsWith("mod.bulk.enable", StringComparison.Ordinal);
        int separator = action.IndexOf('/');
        string[]? scope = null;
        if (separator >= 0)
        {
            var byToken = rows.ToDictionary(row => row.Token, row => row.Entry.Package);
            var ids = new List<string>();
            foreach (string part in action[(separator + 1)..].Split(','))
            {
                if (!long.TryParse(part, out long token) || !byToken.TryGetValue(token, out var package) || package.PendingDelete)
                {
                    error = true;
                    message = "Mod 列表已变化，请重新选取批量操作";
                    return;
                }
                ids.Add(package.UniqueID);
            }
            scope = ids.ToArray();
        }
        _ = Work(() =>
        {
            int changed = library.SetSelection(enable, scope);
            return changed == 0 ? "当前勾选无需调整" : $"已调整 {changed} 项，重启后生效";
        });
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
                return (Message: summary, Error: failed, States: library.GetManagementStates());
            });
            Refresh(result.States);
            catalogLoaded = true;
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

}
