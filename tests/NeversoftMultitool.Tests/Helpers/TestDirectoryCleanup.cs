namespace NeversoftMultitool.Tests.Helpers;

internal static class TestDirectoryCleanup
{
    internal static void Delete(string path, string expectedParent, string expectedNamePrefix)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedParent));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(full), parent, comparison)
            || !Path.GetFileName(full).StartsWith(expectedNamePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unexpected test cleanup directory: {full}");
        }

        // Check each directory before descending so validation cannot follow a
        // junction outside the test tree. No contents are removed until it passes.
        var pending = new Stack<string>();
        pending.Push(full);
        while (pending.TryPop(out var directory))
        {
            RejectReparsePoint(directory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = RejectReparsePoint(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
            }
        }

        Directory.Delete(full, true);
    }

    private static FileAttributes RejectReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException($"Test cleanup directory contains a reparse point: {path}");
        }

        return attributes;
    }
}
