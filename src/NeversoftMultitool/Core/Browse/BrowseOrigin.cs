// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Browse;

/// <summary>Where a node's bytes come from, so a reader or a preview can open exactly that occurrence.</summary>
internal abstract record BrowseOrigin;

/// <summary>The root of the opened source: the folder, or the archive or file opened as the source.</summary>
/// <param name="SourceId">The identity of the source the tree was listed from.</param>
internal sealed record SourceRootOrigin(string SourceId) : BrowseOrigin;

/// <summary>A folder made from the path segments of the listed entries; it has no bytes of its own.</summary>
internal sealed record FolderOrigin : BrowseOrigin
{
    /// <summary>The one instance every path-made folder shares.</summary>
    public static FolderOrigin Instance { get; } = new();
}

/// <summary>
///     One entry the source listed: a loose file of a folder, or the one entry of a plain file opened as the source.
///     Entries of an archive opened as the source are <see cref="ArchiveEntryOrigin" />.
/// </summary>
/// <param name="Reference">The entry's exact reference, including any occurrence token.</param>
/// <param name="Provenance">The source's provenance text, such as the physical path of a loose file.</param>
internal sealed record SourceEntryOrigin(AssetReference Reference, string? Provenance) : BrowseOrigin;

/// <summary>
///     One entry of an archive entered in Files: a root archive opened from a folder or as the source, or an archive
///     nested in it. The scope that opened the archive keeps it open; the entry is read through that scope's lease.
/// </summary>
/// <param name="Scope">The scope of the entered root archive, which opened every archive nested in it.</param>
/// <param name="FileSystem">The archive the entry belongs to: the scope's root or one of its nested archives.</param>
/// <param name="Entry">The exact original entry object of that archive.</param>
internal sealed record ArchiveEntryOrigin(ArchiveScope Scope, IArchiveFileSystem FileSystem, ArchiveEntry Entry)
    : BrowseOrigin;
