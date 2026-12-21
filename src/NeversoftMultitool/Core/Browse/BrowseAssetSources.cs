// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The bytes of a Files node in the form the format readers take them (<see cref="AssetSource" />), and the lease
///     that keeps those bytes readable: the picture, model and sound code of the other Explore views reads a node
///     through these, exactly as it reads a scanned row.
/// </summary>
/// <remarks>
///     A source is only a description; nothing is opened until it is read. Read it only while holding a lease from
///     <see cref="AcquireLease" />, taken on the thread that reads the tree.
/// </remarks>
internal static class BrowseAssetSources
{
    private static readonly ConditionalWeakTable<IArchiveFileSystem, ArchiveAssetBackend> Backends = new();

    /// <summary>The source of a file node: its physical file, or its entry of an entered archive.</summary>
    /// <param name="node">A file or container node; a member has no bytes of its own.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>
    ///     The source, or null for a folder, a member, an entry of an archive family the format readers cannot
    ///     borrow, a scope the tree no longer owns, or a source without physical files.
    /// </returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    public static AssetSource? Create(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        switch (node.Origin)
        {
            case SourceEntryOrigin loose:
                return BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose) is { } fullPath
                    ? new FileSystemAssetSource(fullPath)
                    : null;
            case ArchiveEntryOrigin entry when tree.Holds(entry.Scope):
                return BackendOf(entry.FileSystem) is { } backend ? new ArchiveAssetSource(backend, entry.Entry) : null;
            default:
                return null;
        }
    }

    /// <summary>The physical input protected by an individual preview export, including a nested archive's root.</summary>
    internal static string? PhysicalInputPath(BrowseNode node, BrowseTree tree)
    {
        var file = node.Origin is MemberOrigin member ? member.Container : node;
        return file.Origin switch
        {
            SourceEntryOrigin loose => BrowseSourceFiles.PhysicalPath(tree.Snapshot.Source, loose),
            ArchiveEntryOrigin entry when tree.Holds(entry.Scope) => entry.Scope.Root.ContainerPath,
            _ => null
        };
    }

    /// <summary>
    ///     A lease that keeps a node's bytes readable until the holder disposes it: the source generation for a
    ///     loose file, the entered archive's scope for an archive entry, the member scope for a member.
    /// </summary>
    /// <param name="node">A file, container or member node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The lease, or null for a folder or a scope the tree no longer owns.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    /// <exception cref="InvalidOperationException">The tree's source was already replaced.</exception>
    /// <exception cref="ObjectDisposedException">The scope was disposed meanwhile.</exception>
    /// <exception cref="OperationCanceledException">The tree's source already retired.</exception>
    public static MediaInputLease? AcquireLease(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        switch (node.Origin)
        {
            case SourceEntryOrigin:
                tree.Snapshot.CancellationToken.ThrowIfCancellationRequested();
                return MediaInputLease.Own(tree.Snapshot.AcquireLease());
            case ArchiveEntryOrigin entry when tree.Holds(entry.Scope):
                return entry.Scope.AcquireLease();
            case MemberOrigin member when tree.Members.Holds(member.Scope):
                return member.Scope.AcquireLease();
            default:
                return null;
        }
    }

    /// <summary>
    ///     The exact identity of a file node's occurrence, the one the other Explore views use for the same entry:
    ///     the listed reference of a loose file, or the occurrence-qualified reference of an archive entry.
    /// </summary>
    /// <param name="node">A file or container node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The reference, or null for a folder, a member or a scope the tree no longer owns.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    /// <exception cref="ObjectDisposedException">The scope was disposed meanwhile.</exception>
    /// <exception cref="OperationCanceledException">The tree's source was replaced.</exception>
    public static AssetReference? ReferenceOf(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return node.Origin switch
        {
            SourceEntryOrigin loose => loose.Reference,
            ArchiveEntryOrigin entry when tree.Holds(entry.Scope) =>
                entry.Scope.GetReference(entry.FileSystem, entry.Entry),
            _ => null
        };
    }

    /// <summary>The one borrowed backend of an archive of an entered scope; the scope keeps the archive open.</summary>
    /// <param name="fileSystem">The scope's root or one of its nested archives.</param>
    /// <returns>The backend, or null for a family the format readers do not enumerate.</returns>
    private static ArchiveAssetBackend? BackendOf(IArchiveFileSystem fileSystem)
    {
        if (Backends.TryGetValue(fileSystem, out var known))
        {
            return known;
        }

        if (ArchiveAssetBackend.TryBorrow(fileSystem, includeCut: true, includeZip: true) is not { } backend)
        {
            return null;
        }

        return Backends.GetValue(fileSystem, _ => backend);
    }
}
