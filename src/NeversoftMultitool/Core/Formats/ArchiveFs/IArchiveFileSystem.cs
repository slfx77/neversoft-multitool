using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     A game archive treated as a read-only filesystem: lazily-indexed entries,
///     thread-safe per-entry reads, and in-place opening of nested archives.
///     Obtain instances via <see cref="ArchiveFileSystem.TryOpen(string)" />.
/// </summary>
public interface IArchiveFileSystem : IDisposable
{
    /// <summary>"SKATE3.WAD" for a root archive; "SKATE3.WAD::pre/Ap.pre" for nested.</summary>
    string DisplayPath { get; }

    /// <summary>Real disk path of the outermost container file.</summary>
    string ContainerPath { get; }

    ArchiveAssetType Type { get; }

    /// <summary>0 for a root archive; children add 1 (capped at <see cref="ArchiveFileSystem.MaxNestingDepth" />).</summary>
    int NestingDepth { get; }

    /// <summary>The archive this one is nested inside, or null for a root archive.</summary>
    IArchiveFileSystem? Parent { get; }

    IReadOnlyList<ArchiveEntry> Entries { get; }

    /// <summary>
    ///     Decompressed bytes of one entry. Safe for concurrent callers. Throws
    ///     <see cref="InvalidDataException" /> for entries whose data is not
    ///     present in the container (THUG WAD NO_WAD references, missing PAK
    ///     companions, out-of-range tables).
    /// </summary>
    byte[] ReadEntry(ArchiveEntry entry);

    /// <summary>Opens a read-only entry stream, using bounded disk reads when the filesystem supports them.</summary>
    /// <param name="entry">The original archive entry occurrence, without another name lookup.</param>
    /// <param name="cancellationToken">Cancels opening; pass the job token to subsequent asynchronous reads too.</param>
    /// <returns>A caller-disposed stream. The default implementation materializes the existing decoded payload.</returns>
    /// <remarks>Retain the filesystem owner, including its source lease when applicable, until all reads and stream disposal finish. A stream does not acquire ownership of its filesystem.</remarks>
    /// <exception cref="OperationCanceledException">Opening was canceled.</exception>
    Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
        => ArchiveEntryDecoder.OpenDecodedStream(this, entry, cancellationToken);

    /// <summary>Full relative-path lookup; case-insensitive; '\' and '/' both accepted.</summary>
    ArchiveEntry? FindByPath(string relativePath);

    /// <summary>Legacy flat basename match, first-wins (preserves the historical companion behavior).</summary>
    ArchiveEntry? FindByName(string basename);

    /// <summary>All entries sharing a basename — lets locators disambiguate by directory.</summary>
    IReadOnlyList<ArchiveEntry> FindAllByName(string basename);

    /// <summary>
    ///     Opens a nested archive entry (.pre/.prx/.prd/.prf/.prg/.pkr/.pak/.apk/.gob)
    ///     as a child filesystem. Null for non-archives, raw-data paks, parse
    ///     failures, or when the nesting depth cap is reached. The child holds a
    ///     reference to this parent; dispose the root last.
    /// </summary>
    IArchiveFileSystem? TryOpenNested(ArchiveEntry entry);

    /// <summary>Opens a nested archive with cancellation during admission when its backend supports it.</summary>
    /// <param name="entry">The exact original nested archive occurrence.</param>
    /// <param name="cancellationToken">Cancels opening, without governing the returned child's later reads.</param>
    /// <returns>The caller-owned child, or null when existing format or nesting gates reject it.</returns>
    /// <remarks>The compatibility default checks cancellation before invoking the original synchronous opener.</remarks>
    /// <exception cref="OperationCanceledException">Admission was canceled.</exception>
    IArchiveFileSystem? TryOpenNested(ArchiveEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return TryOpenNested(entry);
    }
}
