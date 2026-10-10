namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Observes only new Shared snapshot paths during synchronous input reads without altering temporary files.</summary>
internal sealed class ScriptSnapshotTemporaryFileTracker
{
    private readonly HashSet<string> _existing = Paths().ToHashSet(StringComparer.Ordinal);
    private readonly HashSet<string> _observed = new(StringComparer.Ordinal);

    /// <summary>Records new snapshot paths while this fixture's original input is actively being copied.</summary>
    internal void Observe()
    {
        foreach (var path in Paths())
        {
            if (!_existing.Contains(path))
            {
                _observed.Add(path);
            }
        }
    }

    /// <summary>Requires observed staging and verifies that its temporary file no longer exists after parser retirement.</summary>
    internal void AssertRetired()
    {
        Assert.NotEmpty(_observed);
        Assert.All(_observed, path => Assert.False(File.Exists(path)));
    }

    /// <summary>Lists only Shared's distinctive snapshot prefix, without reading or deleting any path.</summary>
    /// <returns>Snapshot paths currently visible in the existing temporary directory.</returns>
    private static IEnumerable<string> Paths() => Directory.EnumerateFiles(Path.GetTempPath(),
        "multitool-seekable-*.tmp", SearchOption.TopDirectoryOnly);
}
