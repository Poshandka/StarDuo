namespace StarDuo.ModRuntime;

public static class ProfilePaths
{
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
