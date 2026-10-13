using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>Records catalog cleanup and supplies nested archives without replacing production ownership or discovery.</summary>
/// <param name="name">Readable archive identity recorded by cleanup.</param>
/// <param name="releaseOrder">Ordered observations shared by the test's archive tree.</param>
/// <param name="failures">Number of initial cleanup attempts that fail.</param>
internal sealed class ArchiveAnimationCatalogTestArchive(string name, List<string> releaseOrder, int failures = 0)
    : IArchiveFileSystem
{
    private int _failures = failures;
    public IOException CleanupFailure { get; } = new("Archive cleanup failed.");
    public Func<ArchiveEntry, IArchiveFileSystem?>? OpenNested { get; init; }

    /// <summary>Optional observation invoked during every disposal attempt, including a deliberate failure.</summary>
    public Action? OnDispose { get; init; }
    public string DisplayPath => name;
    public string ContainerPath => name;
    public ArchiveAssetType Type => ArchiveAssetType.Pre;
    public int NestingDepth => 0;
    public IArchiveFileSystem? Parent => null;
    public IReadOnlyList<ArchiveEntry> Entries { get; init; } = [];

    /// <summary>Rejects unintended payload reads; these fixtures contain only child-archive entries.</summary>
    /// <param name="entry">Unexpected payload entry.</param>
    /// <returns>No payload; this fixture only exercises archive ownership.</returns>
    public byte[] ReadEntry(ArchiveEntry entry) => throw new NotSupportedException();

    /// <summary>Locates an existing table entry by its full path.</summary>
    /// <param name="relativePath">Case-insensitive path to match.</param>
    /// <returns>The original entry or null.</returns>
    public ArchiveEntry? FindByPath(string relativePath)
        => Entries.FirstOrDefault(entry => entry.FullName.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Locates the first original entry with the requested name.</summary>
    /// <param name="basename">Case-insensitive name to match.</param>
    /// <returns>The first match or null.</returns>
    public ArchiveEntry? FindByName(string basename)
    {
        var matches = FindAllByName(basename);
        return matches.Count == 0 ? null : matches[0];
    }

    /// <summary>Returns all original table entries with a matching name.</summary>
    /// <param name="basename">Case-insensitive name to match.</param>
    /// <returns>Matching entries in their original order.</returns>
    public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
        => Entries.Where(entry => entry.Name.Equals(basename, StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>Invokes the fixture's nested opener, including deliberate worker blocking or discovery failures.</summary>
    /// <param name="entry">The exact entry being visited by production discovery.</param>
    /// <returns>The retained child archive, or null for a leaf.</returns>
    public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => OpenNested?.Invoke(entry);

    /// <summary>Records every cleanup attempt and throws the same marker for the requested number of failures.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3877",
        Justification = "Injected disposal failures verify production retention and explicit retry of the same owned archive.")]
    public void Dispose()
    {
        releaseOrder.Add(name);
        OnDispose?.Invoke();
        if (_failures-- > 0) { throw CleanupFailure; }
    }
}
