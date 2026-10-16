// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Supplies exact nested mobile occurrences while rejecting whole-container array reads.</summary>
/// <param name="entries">The original ordered parent descriptors.</param>
/// <param name="open">Creates the owning cursor for the selected original occurrence.</param>
/// <param name="depth">The parent nesting depth used by the existing admission gate.</param>
internal sealed class NestedMobileParentFileSystem(
    IReadOnlyList<ArchiveEntry> entries, Func<ArchiveEntry, Stream> open, int depth = 0)
    : ArchiveFileSystemBase("outer.pre", "missing/outer.pre", ArchiveAssetType.Pre, depth, entries, null)
{
    /// <summary>Gets the number of original cursor requests.</summary>
    internal int OpenCalls { get; private set; }

    /// <summary>Gets the token forwarded to the most recent original cursor request.</summary>
    internal CancellationToken LastOpenToken { get; private set; }

    /// <summary>Gets whether explicit parent retirement has begun.</summary>
    internal bool WasDisposed { get; private set; }

    /// <inheritdoc />
    public override byte[] ReadEntry(ArchiveEntry entry)
        => throw new InvalidOperationException("Nested mobile admission requested a whole-container array.");

    /// <inheritdoc />
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Contains(entry, Entries);
        OpenCalls++;
        LastOpenToken = cancellationToken;
        return open(entry);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}
