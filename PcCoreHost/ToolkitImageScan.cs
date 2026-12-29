using System;
using System.IO;
using System.IO.Enumeration;

internal static class ToolkitImageScan
{
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    internal static bool HasSidecars(DirectoryInfo directory)
    {
        // DirectoryInfo.GetFiles materializes metadata for every sibling on
        // Unix. Check only names, on each invocation. No retained negative
        // result, even when a pack changes during the same frame.
        var candidates = new FileSystemEnumerable<bool>(directory.FullName, static (ref FileSystemEntry _) => true, Options)
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                entry.FileName.EndsWith(".pytk", StringComparison.CurrentCulture) ||
                entry.FileName.EndsWith(".pytk.json", StringComparison.CurrentCulture)
        };
        using var files = candidates.GetEnumerator();
        return files.MoveNext();
    }
}
