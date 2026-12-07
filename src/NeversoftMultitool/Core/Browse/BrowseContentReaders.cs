// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Readers for the Contents surface (text and hex): one per selected file, reading the exact entry it shows. A
///     loose file, or the one entry of a plain file opened as the source, is read under the source's own lease; an
///     entry of an entered archive, nested ones included, is read from that archive under its scope's lease.
/// </summary>
internal static class BrowseContentReaders
{
    /// <summary>Creates an unopened reader for an entry of the tree.</summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>
    ///     A reader the caller owns, or null when the node has no bytes of its own, an unknown length, or belongs to
    ///     another tree or source.
    /// </returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    /// <exception cref="InvalidOperationException">The tree's source was already replaced.</exception>
    /// <exception cref="ObjectDisposedException">The tree closed its archives meanwhile.</exception>
    /// <exception cref="OperationCanceledException">The tree's source already retired.</exception>
    /// <remarks>
    ///     Opening is deferred to the first page read and runs on a worker. The reader's lease keeps its archive open
    ///     after the tree is disposed, until the reader is disposed.
    /// </remarks>
    public static Task<AssetContentReader?> CreateAsync(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return node.Origin switch
        {
            SourceEntryOrigin entry => CreateSourceReaderAsync(node, entry, tree),
            ArchiveEntryOrigin entry => CreateArchiveReaderAsync(entry, tree),
            _ => Task.FromResult<AssetContentReader?>(null)
        };
    }

    /// <summary>Reads a listed entry of the tree's source under a source lease.</summary>
    /// <param name="node">The node, which carries the listed length.</param>
    /// <param name="entry">Its origin.</param>
    /// <param name="tree">The tree.</param>
    /// <returns>The reader, or null for an unknown length or another source's entry.</returns>
    private static async Task<AssetContentReader?> CreateSourceReaderAsync(BrowseNode node, SourceEntryOrigin entry,
        BrowseTree tree)
    {
        var snapshot = tree.Snapshot;
        if (node.Size is not { } length || length < 0 ||
            !StringComparer.Ordinal.Equals(entry.Reference.SourceId, snapshot.Source.Id))
        {
            return null;
        }

        snapshot.CancellationToken.ThrowIfCancellationRequested();
        var lease = snapshot.AcquireLease();
        try
        {
            return new AssetContentReader(lease, entry.Reference, length);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reads an entry of an entered archive under its scope's lease; nothing is opened until the first read.</summary>
    /// <param name="entry">The node's origin.</param>
    /// <param name="tree">The tree, which must still own the entry's scope.</param>
    /// <returns>The reader, or null for an unknown length or a scope the tree does not own.</returns>
    private static async Task<AssetContentReader?> CreateArchiveReaderAsync(ArchiveEntryOrigin entry, BrowseTree tree)
    {
        var length = entry.Entry.Size;
        if (length < 0 || !tree.Holds(entry.Scope))
        {
            return null;
        }

        var sourceCancellation = tree.Snapshot.CancellationToken;
        sourceCancellation.ThrowIfCancellationRequested();
        var reference = entry.Scope.GetReference(entry.FileSystem, entry.Entry);
        var lease = entry.Scope.AcquireLease();
        try
        {
            var archive = entry.FileSystem;
            var archived = entry.Entry;
            return new AssetContentReader(
                token => new ValueTask<Stream>(Task.Run(() => archive.OpenRead(archived, token), token)),
                lease, reference, length, sourceCancellation);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
