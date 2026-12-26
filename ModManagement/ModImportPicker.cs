using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using Library = StarDuo.ModLibrary.ModLibrary;

namespace StarDuo.ModManagement;

internal sealed class ModImportPicker
{
    internal const string Title = "导入Mod";
    internal const string NoSelection = "文件窗口已关闭，Stardew 没有收到所选模组。可先下载到本机再选，或将 ZIP 或模组文件夹粘贴到「Stardew → Mods」。";
    private ModInput[] pending = [];
    private bool retryUpdates;
    private string? history;
    internal int PendingCount => pending.Length;

#if STARDUO_NATIVE_UI
    [System.Runtime.InteropServices.DllImport("__Internal", EntryPoint = "starduo_watch_import_picker")]
    private static extern void WatchPicker(IntPtr picker);
#endif

    private static async Task<ModInput[]?> Select(UIViewController owner)
    {
        var result = new TaskCompletionSource<NSUrl[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picker = new UIDocumentPickerViewController([UTTypes.Data, UTTypes.Folder], asCopy: false)
            { AllowsMultipleSelection = true, ShouldShowFileExtensions = true };
        picker.WasCancelled += (_, _) => result.TrySetResult(null);
        picker.DidPickDocumentAtUrls += (_, args) => result.TrySetResult(args.Urls);
#if STARDUO_NATIVE_UI
        WatchPicker(picker.Handle);
#endif
        owner.PresentViewController(picker, true, null);
        var urls = await result.Task;
        await ModGroupPicker.DismissFiles(picker);
        return urls?.Select(url => new ModInput(url)).ToArray();
    }

    // Only hold retry sources for this controller's active batch. A new choice
    // replaces them only once confirmed, never on cancellation of the picker.
    internal async Task<string?> Run(UIViewController owner, bool allowUpdates, bool retry,
        Func<ModImportBatch, Task> apply)
    {
        ModInput[] remaining = [];
        ModInput[] inputs;
        if (retry)
        {
            inputs = pending;
            allowUpdates = retryUpdates;
            if (inputs.Length > 1)
            {
                var chosen = await ModGroupPicker.Choose(owner, "失败和未处理的项目", inputs, retry: true);
                if (chosen is null) return "已取消重试。";
                remaining = Enumerable.Range(0, inputs.Length).Except(chosen).Select(i => inputs[i]).ToArray();
                inputs = chosen.Select(i => inputs[i]).ToArray();
            }
        }
        else
        {
            var selected = await Select(owner);
            if (selected is null) return "文件窗口已取消，本次没有导入模组。";
            inputs = selected;
        }
        if (inputs.Length == 0 || owner.ViewIfLoaded?.Window is not { } window) return NoSelection;

        using var stop = new CancellationTokenSource();
        var batch = new ModImportBatch(inputs, allowUpdates, stop.Token);
        if (inputs.Length == 1 && inputs[0].Relative is null)
        {
            ModInput[]? children;
            using (new ModImportProgress(window, batch, stop))
                children = await Task.Run(batch.InspectSingle);
            if (children is not null)
            {
                // A folder grant lets the user explicitly choose a mix of ZIPs and folders.
                int[]? chosen = children.Length == 1 ? [0] : await ModGroupPicker.Choose(owner, inputs[0].Name, children);
                if (chosen is null) return "已取消导入模组。";
                inputs = chosen.Select(i => children[i]).ToArray();
                batch = new ModImportBatch(inputs, allowUpdates, stop.Token);
            }
        }
        if (batch.Result == null)
        {
            using var progress = new ModImportProgress(window, batch, stop);
            await apply(batch);
        }
        pending = [.. remaining, .. batch.Pending];
        retryUpdates = allowUpdates;
        if (batch.Result == null) return null; // The caller reports any library open error.
        var previous = retry ? history : null;
        var diagnostic = await Task.Run(() => batch.Diagnostic(previous));
        history = pending.Length == 0 ? null : diagnostic;
        bool saved = await Task.Run(() => ModImportBatch.SaveReport(diagnostic));
        var hint = pending.Length > 0 ? "\n可重试失败和未处理的项目。若授权过期，请在「文件」里重新选择。" : "";
        return batch.Result + hint + (saved ? $"\n诊断记录在「文件 → Stardew → {ModImportBatch.ReportName}」。" : "\n未能写入导入诊断。");
    }

    // The paste inbox has its own archive/restore policy and diagnostic log.
    internal static string Import(Library library, NSUrl[] urls)
    {
        var batch = new ModImportBatch(urls.Select(url => new ModInput(url)).ToArray(), false, CancellationToken.None);
        batch.Import(library);
        if (batch.HasFailures) throw new InvalidDataException(batch.Result);
        return batch.Result!;
    }
}
