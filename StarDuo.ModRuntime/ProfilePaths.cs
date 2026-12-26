namespace StarDuo.ModRuntime;

public static class ProfilePaths
{
    // A mobile launcher selection supersedes the previous PC startup preference.
    // In-game language changes and hosts without a launcher remain game-owned.
    public static bool LauncherSelectedLanguage { private get; set; }
    public static bool ApplySavedLanguage() => !LauncherSelectedLanguage;

    // Only the game's Program.GetAppDataFolder uses this adapter. No global
    // Environment detour and no change to the normal iOS, Mac or Windows path.
    public static string GetFolderPath(Environment.SpecialFolder folder)
    {
        if (folder == Environment.SpecialFolder.ApplicationData
            && AppContext.GetData("StarDuo.IsolatedAppData") is string root
            && Path.IsPathFullyQualified(root))
            return root;
        return Environment.GetFolderPath(folder);
    }
}
