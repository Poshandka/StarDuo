using System.Buffers;
using System.Runtime.ExceptionServices;
using Foundation;

namespace StarDuo.ModManagement;

// Keep the original security-scoped URL, even for a retry of one child of a folder.
// Neither a stale child URL nor a path string is a substitute for the parent grant.
internal sealed record ModInput(NSUrl Root, string? Relative = null, bool Directory = false)
{
    internal string Name => Path.GetFileName(Relative ?? Root.LastPathComponent ?? "所选项目");
}

internal static class ModFileAccess
{
    internal const int IdleSeconds = 30;
    // Most providers honor Cancel. Bound the number of workers even if a provider
    // never returns from a kernel read. These workers can never touch the catalog.
    private static readonly SemaphoreSlim Readers = new(4, 4);

    internal static T Read<T>(ModInput input, CancellationToken cancellation,
        Func<string, CancellationTokenSource, T> read, bool upload = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Readers.Wait(0)) throw new IOException("文件提供方仍有未结束的读取，请稍后重试。");
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(IdleSeconds));
        var worker = Task.Run(() =>
        {
            try
            {
                using var pool = new NSAutoreleasePool();
                stop.Token.ThrowIfCancellationRequested();
                var root = input.Root;
                bool granted = root.StartAccessingSecurityScopedResource();
                try
                {
                    using var child = input.Relative == null ? null :
                        root.Append(input.Relative, input.Directory) ?? throw new IOException("无法打开所选项目。");
                    return Coordinate(child ?? root, stop, read, upload);
                }
                finally { if (granted) root.StopAccessingSecurityScopedResource(); }
            }
            finally { Readers.Release(); }
        });
        try
        {
            // Bound the wait as well as asking the coordinator to cancel. A provider
            // may finish later. Only the waiting caller can accept a completed snapshot.
            var result = worker.WaitAsync(stop.Token).GetAwaiter().GetResult();
            stop.Dispose();
            return result;
        }
        catch
        {
            bool expired = stop.IsCancellationRequested;
            _ = worker.ContinueWith(done =>
            {
                if (done.IsCompletedSuccessfully && done.Result is IDisposable late) late.Dispose();
                _ = done.Exception;
                stop.Dispose();
            }, TaskScheduler.Default);
            cancellation.ThrowIfCancellationRequested();
            if (expired) throw new TimeoutException($"连续 {IdleSeconds} 秒没有读取进度，文件可能被占用或尚未下载。");
            throw;
        }
    }

    private static T Coordinate<T>(NSUrl url, CancellationTokenSource stop,
        Func<string, CancellationTokenSource, T> read, bool upload)
    {
        using var coordinator = new NSFileCoordinator();
        using var registration = stop.Token.Register(coordinator.Cancel);
        stop.Token.ThrowIfCancellationRequested();
        T result = default!;
        bool completed = false;
        ExceptionDispatchInfo? failure = null;
        var options = upload ? NSFileCoordinatorReadingOptions.ForUploading : NSFileCoordinatorReadingOptions.WithoutChanges;
        coordinator.CoordinateRead(url, options, out var error, readable =>
        {
            try
            {
                Progress(stop);
                result = read(readable.Path ?? throw new IOException("无法读取所选项目。"), stop);
                completed = true;
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        failure?.Throw();
        if (error is not null)
        {
            if (result is IDisposable disposable) disposable.Dispose();
            throw new IOException($"文件提供方读取失败（{error.Domain} {error.Code}）。");
        }
        return completed ? result : throw new IOException("文件提供方未返回所选项目。");
    }

    internal static void Progress(CancellationTokenSource stop)
    {
        stop.Token.ThrowIfCancellationRequested();
        stop.CancelAfter(TimeSpan.FromSeconds(IdleSeconds));
    }

    // ForUploading returns a transient ZIP. Snapshot it before leaving the
    // coordination callback. No provider access during extraction or commit.
    internal static FileStream Snapshot(ModInput input, bool folder, CancellationToken token) =>
        Read(input, token, (path, stop) =>
        {
            using var source = File.OpenRead(path);
            var file = new FileStream(Path.Combine(Path.GetTempPath(), "sd-mod-" + Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            try
            {
                var buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    int bytes;
                    while ((bytes = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        Progress(stop);
                        file.Write(buffer, 0, bytes);
                    }
                    file.Position = 0;
                    return file;
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            catch { file.Dispose(); throw; }
        }, upload: folder);
}
