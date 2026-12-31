internal static class RestartSnapshot
{
    // A real restart leaves no background writer from the previous process.
    // After a synchronous checkpoint, reopen only its published files. The old
    // ModDiagnostics instance may still drain queued writes in its own folder.
    internal static string Capture(string folder)
    {
        string copy = Directory.CreateDirectory(folder + "-restart").FullName;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        return copy;
    }
}
