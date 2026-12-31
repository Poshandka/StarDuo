using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StarDuo.ModLibrary;
using Runtime = StarDuo.ModManagement.BundledRuntimeInstaller;

internal static class StartupMemoryChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string folder = Path.Combine(root, "LaunchBuffers");
        var run = new ModDiagnostics(folder);
        string pending = Path.Combine(folder, "pending.json");
        string last = Path.Combine(folder, "last.json");
        bool CheckpointMatches() => run.PersistenceError == null &&
            File.ReadAllBytes(last).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(run.Current)) &&
            File.ReadAllBytes(last).SequenceEqual(File.ReadAllBytes(pending));

        run.Begin(["Test.Pack"], false);
        run.Notify("Test.Pack", "initializing", "", new string('长', 16000));
        check(CheckpointMatches() && new FileInfo(last).Length > 65536, "large UTF-8 checkpoint stays complete");
        run.Notify("Test.Pack", "loaded", "", "正常");
        check(CheckpointMatches(), "shorter checkpoint has no stale bytes");
        var before = File.ReadAllBytes(last);
        Directory.CreateDirectory(last + ".writing");
        run.Notify("Test.Pack", "loaded", "", "retry");
        check(run.PersistenceError != null && File.ReadAllBytes(last).SequenceEqual(before), "write failure preserves prior checkpoint");
        Directory.Delete(last + ".writing");
        run.Notify("", "ready", "", "");
        check(CheckpointMatches(), "retry publishes the current snapshot to both destinations");
        run.MarkHealthy();
        check(!File.Exists(pending) && new ModDiagnostics(folder).Previous is { Healthy: true }, "healthy marker survives relaunch");

        string source = Path.Combine(folder, "Source"), game = Path.Combine(folder, "Game");
        string manifest = Path.Combine(folder, "Index.json"), receipt = Path.Combine(folder, "Receipt.json");
        Directory.CreateDirectory(Path.Combine(source, "Content"));
        File.WriteAllText(Path.Combine(source, "Content", "春天.txt"), "春");
        File.WriteAllText(Path.Combine(source, "Content", "hello.txt"), "hello");
        var index = Runtime.CreateIndex(source);
        static string OriginalId(Runtime.Entry[] files)
        {
            var text = string.Concat(files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f =>
                FormattableString.Invariant($"{f.Path}\0{f.Bytes}\0{f.Sha256}\n")));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }

        check(index.Id == OriginalId(index.Files), "UTF-8 index identity matches existing packages");
        Runtime.WriteIndex(manifest, index with { Files = index.Files.Reverse().ToArray() });
        Runtime.Result Install() => Runtime.Install(source, manifest, game, receipt);
        check(Install().CopiedFiles == 2 && Install() is { ReusedFiles: 2, HashedExistingFiles: 0 },
            "unordered index and complete receipt are reusable");
        File.WriteAllText(Path.Combine(game, "Content", "hello.txt"), "shorter!");
        check(Install() is { CopiedFiles: 1, ReusedFiles: 1 } && Install().HashedExistingFiles == 0,
            "republished receipt preserves unchanged entries");

        // The installer validates the index before the first cancellable copy.
        // Never touch a synthetic path, even if validation regresses.
        void Validate(string path)
        {
            Runtime.Entry[] files = [index.Files[0] with { Path = path }];
            Runtime.WriteIndex(manifest, index with { Files = files, Id = OriginalId(files) });
            Runtime.Install(source, manifest, game, receipt, cancellation: new CancellationToken(true));
        }
        try { Validate(new string('长', 400)); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { check(true, "long UTF-8 index record keeps its original digest"); }
        foreach (var path in new[] { "/file", "a/", "a//b", "a/./b", "a/../b", "mOds/file", "Saves/file",
            "Checkpoints/file", "ModLibrary/file", "a\\b", "a:b" })
        {
            try { Validate(path); throw new Exception("Accepted an invalid index path"); }
            catch (InvalidDataException error) when (error.Message.Contains("资源路径无效")) { }
        }
        check(true, "empty segments, traversal and player directories still rejected");
    }
}
