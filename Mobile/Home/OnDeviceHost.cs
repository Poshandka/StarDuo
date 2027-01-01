using System.Globalization;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Foundation;
using StartSlices = Microsoft.Xna.Framework.Graphics.HostedTextureSlices;
using Microsoft.Xna.Framework;
using UIKit;
using StarDuo.ModManagement;
using StarDuo.ModLibrary;
using ModLibrary = StarDuo.ModLibrary.ModLibrary;
public sealed partial class CoreSceneDelegate
{
    private Assembly? verifiedGame;
    private MobileHome? downloadPage;
    private LocalGame? localGame;
    private void OpenDownloadHome(UIScene scene, UIWindowScene windowScene)
    {
        var page = downloadPage = new MobileHome { CheckpointDocuments = documentRoot };
        Window = new UIWindow(windowScene){ RootViewController = page };
        page.PresentSettings = latest =>
        {
            if (Window?.RootViewController != page || page.PresentedViewController != null)
                throw new InvalidDataException();
            // Until Play, use the existing save tree without migrating it,
            // copying resources, resolving game types or scanning the Mods folder.
            string config = testProfile == null ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : Path.Combine(documentRoot, "Data");
            string saves = SharedSaveFolder.ForSettings(documentRoot, Path.Combine(config, "StardewValley", "Saves"));
            NativeLauncher.ConfigurePaths(documentRoot, saves);
            sharedMods ??= new SharedModFolder(documentRoot);
            ModWebLinks.Configure(() => Window, documentRoot, testProfile != null);
            if (!NativeLauncher.Show(page, page.StartConfigured, LauncherModManager,
                (latest?.SavedUtc, latest?.Location, latest?.Farm), false,
                testProfile == null && saves == Path.Combine(documentRoot, "Saves")))
                throw new InvalidDataException();
        };
        page.StageHost = async (source,token) =>
        {
            var graphics = Path.Combine(NSBundle.MainBundle.BundlePath,"ios-framework.bin");
            long prepareStarted = Stopwatch.GetTimestamp();
            var installed = await Task.Run(()=>source.Prepare(documentRoot,graphics,token),token);
            token.ThrowIfCancellationRequested();
            if (!page.CanEnterLocal()) throw new OperationCanceledException();
            report["localInstallation"]=installed;
            report["localPreparationMs"]=Stopwatch.GetElapsedTime(prepareStarted).TotalMilliseconds;
            long loadStarted = Stopwatch.GetTimestamp();
            var gameRoot = Path.Combine(documentRoot,"Game");
            var tile = await Task.Run(() => source.MapReader(gameRoot, Path.Combine(documentRoot, "RuntimeCache")), token);
            token.ThrowIfCancellationRequested();
            if (!page.CanEnterLocal()) throw new OperationCanceledException();
            report["localDeferredMapTransforms"] = tile != Path.Combine(gameRoot,"xTile.dll");
            source.ResolveFrom(gameRoot, tile);
            foreach (var entry in Directory.EnumerateFiles(gameRoot,"*.dll",SearchOption.TopDirectoryOnly))
            {
                if(source.IsGameDependency(Path.GetFileName(entry)))
                    AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFileName(entry) == "xTile.dll" ? tile : entry);
            }
            var original = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameRoot,SteamLab.Verifier.Main));
            _ = original.GetType("StardewValley.Game1",true);
            report["localAssemblyLoadMs"]=Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds;
            verifiedGame=original;
            ActivateRuntime();
            report["localVersion"]=original.GetName().Version?.ToString();
        };
        page.OpenHost = (destination, source) =>
        {
            var old = Window;
            localGame = source;
            localDestination = destination;
            page.OpenHost = null;
            page.PresentSettings = null;
            page.StageHost = null;
            downloadPage = null;
            EnterGameHost(scene);
            old.Hidden = true;
            old.RootViewController = null;
            old.Dispose();
        };
        Window.MakeKeyAndVisible();
    }

    // Keep UIKit's pre-download callbacks completely independent of game types.
    // Mono resolves method operands while preparing the method, even behind a false branch.

    private Assembly VerifiedAssembly(string gameDll)
    {
            // iOS returns /private/var/... for the same file addressed via /var/... .
            // Reuse the exact verified assembly instead of loading a second identity.
            var gameAssembly = verifiedGame ?? throw new InvalidDataException("本机游戏程序集尚未加载。");
            static string ContainerPath(string path)
            {
                var full = Path.GetFullPath(path);
                return full.StartsWith("/private/var/",StringComparison.Ordinal) ? full[8..] : full;
            }
            if (!Path.IsPathFullyQualified(gameAssembly.Location) ||
                !string.Equals(ContainerPath(gameAssembly.Location),ContainerPath(gameDll),StringComparison.Ordinal) ||
                SteamLab.Verifier.Hash(gameAssembly.Location) != report["precompiledGameSHA256"] as string)
                throw new InvalidDataException("游戏核心与本地校验副本不一致。");
            return gameAssembly;

    }
    private void ShowDownloadFailure(UIWindowScene scene)
    {
        var home = new MobileHome();
        home.FailedLaunchSettings = () =>
        {
            if (Window?.RootViewController != home || home.PresentedViewController != null) return;
            try { ShowLauncher(scene); }
            catch (InvalidDataException)
            {
                // If the settings bundle itself is damaged, the existing
                // feedback page can still be opened by the user.
                home.PresentViewController(StartupReportController.Feedback(diagnostics!,
                    () => home.DismissViewController(true, null)), true, null);
            }
        };
        Window = new UIWindow(scene) { RootViewController = home };
    }
}
