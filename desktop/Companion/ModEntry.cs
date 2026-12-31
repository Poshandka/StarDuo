using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using StarDuo.ModLibrary;
using StarDuo.ModManagement;
using System.Runtime.InteropServices;

namespace StarDuo.Remote;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        string profile = Environment.GetEnvironmentVariable("STARDUO_MAC_PROFILE")
            ?? throw new InvalidOperationException("Launch the Stardew desktop application.");
#if !WINDOWS_DESKTOP
        MacCompanionPlatform.Initialize(Path.Combine(helper.DirectoryPath, "libStarDuoRemote.dylib"));
#endif
        HostedGamePad.Install(new Harmony(ModManifest.UniqueID + ".Input"));
        helper.Events.GameLoop.UpdateTicking += (_, _) =>
        {
#if WINDOWS_DESKTOP
            WindowsBridge.Poll();
#endif
            HostedGamePad.Advance();
        };
        helper.Events.GameLoop.GameLaunched += (_, _) =>
        {
            var library = new StarDuo.ModLibrary.ModLibrary(Path.Combine(profile, "ModLibrary"), Path.Combine(profile, "Mods"));
            if (Environment.GetEnvironmentVariable("STARDUO_DESKTOP_RUNTIME") is { } runtime)
                library.InstallBundledFrameworks(runtime);
            var diagnostics = new ModDiagnostics(Path.Combine(profile, "ModDiagnostics"));
            var companion = new PcCompanion(GameRunner.instance, new CompanionModLibrary(library, diagnostics));
            GameRunner.instance.Components.Add(companion);
            GameRunner.instance.Components.Add(new MapCompatibility(GameRunner.instance,
                () => !PcCompanion.IsRestoringCheckpoint && Context.IsWorldReady));
#if WINDOWS_DESKTOP
            WindowsBridge.Start(profile, Monitor);
            helper.Events.Display.Rendered += (_, e) => WindowsBridge.DrawPairing(e.SpriteBatch);
#else
            InstallMenu();
#endif
            Monitor.Log("Stardew desktop companion ready.", LogLevel.Info);
        };
        helper.Events.Input.ButtonPressed += (_, e) =>
        {
            if (e.Button != SButton.F8) return;
            helper.Input.Suppress(e.Button);
#if WINDOWS_DESKTOP
            WindowsBridge.ShowPairing();
#else
            ShowPairing();
#endif
        };
    }
#if !WINDOWS_DESKTOP
    [DllImport("__Internal", EntryPoint="dm_companion_remote_mac_menu")] private static extern void InstallMenu();
    [DllImport("__Internal", EntryPoint="starduo_show_pairing")] private static extern void ShowPairing();
#endif
}
