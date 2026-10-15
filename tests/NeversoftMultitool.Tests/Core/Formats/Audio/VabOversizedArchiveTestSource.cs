using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exposes a virtual oversized VAB occurrence while rejecting every attempt to open or materialize it.</summary>
internal sealed class VabOversizedArchiveTestSource : IArchiveFileSystem
{
    /// <summary>Gets cursor-opening attempts before oversized admission.</summary>
    internal int Opens { get; private set; }

    /// <summary>Gets forbidden whole-entry reads.</summary>
    internal int Reads { get; private set; }

    /// <summary>Gets whether the borrowed archive was incorrectly retired by a source operation.</summary>
    internal bool Disposed { get; private set; }

    /// <inheritdoc />
    public string DisplayPath => "fixture.pre";
    /// <inheritdoc />
    public string ContainerPath => "fixture.pre";
    /// <inheritdoc />
    public ArchiveAssetType Type => ArchiveAssetType.Pre;
    /// <inheritdoc />
    public int NestingDepth => 0;
    /// <inheritdoc />
    public IArchiveFileSystem? Parent => null;
    /// <inheritdoc />
    public IReadOnlyList<ArchiveEntry> Entries { get; } =
        [new() { Name = "large.vab", Directory = "audio", Size = (long)int.MaxValue + 1 }];

    /// <summary>Records and rejects an oversized original cursor opening.</summary>
    /// <param name="entry">The exact oversized occurrence.</param>
    /// <param name="cancellationToken">The original opening token.</param>
    /// <returns>Never returns; entry-size admission must precede this call.</returns>
    /// <exception cref="InvalidOperationException">The guard incorrectly admitted a source cursor.</exception>
    public Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        Opens++;
        throw new InvalidOperationException("An oversized VAB must not open its original cursor.");
    }

    /// <summary>Records and rejects a whole-payload fallback for the virtual oversized entry.</summary>
    /// <param name="entry">The exact oversized occurrence.</param>
    /// <returns>Never returns; the fixture provides no materialized payload.</returns>
    /// <exception cref="InvalidOperationException">The operation attempted a whole-payload read.</exception>
    public byte[] ReadEntry(ArchiveEntry entry)
    {
        Reads++;
        throw new InvalidOperationException("An oversized VAB must not materialize its payload.");
    }

    /// <inheritdoc />
    public ArchiveEntry? FindByPath(string relativePath) => throw new NotSupportedException();
    /// <inheritdoc />
    public ArchiveEntry? FindByName(string basename) => throw new NotSupportedException();
    /// <inheritdoc />
    public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => throw new NotSupportedException();
    /// <inheritdoc />
    public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => throw new NotSupportedException();
    /// <summary>Records explicit test-owned archive retirement without allocating any payload.</summary>
    public void Dispose() => Disposed = true;
}
