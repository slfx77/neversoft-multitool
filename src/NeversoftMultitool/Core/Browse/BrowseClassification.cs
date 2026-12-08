// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>What the name classifier says about one file name.</summary>
/// <param name="Kind">Archive when the name is an archive name and no media rule claims it; otherwise File.</param>
/// <param name="Media">Every media kind a name rule claims.</param>
/// <param name="HasArchiveName">Whether the name is an archive name, whatever the media rules say.</param>
/// <param name="Members">
///     The provider that lists the file's members when it is activated (a PSX's textures), or null when no provider
///     claims the name.
/// </param>
internal readonly record struct BrowseClassification(BrowseNodeKind Kind, BrowseMedia Media, bool HasArchiveName,
    IBrowseMemberProvider? Members = null)
{
    /// <summary>The classification of a path-made folder or a folder source's root.</summary>
    public static BrowseClassification Folder { get; } = new(BrowseNodeKind.Folder, BrowseMedia.None, false);

    /// <summary>The classification of the root of an archive or single file opened as the source.</summary>
    public static BrowseClassification SourceArchive { get; } = new(BrowseNodeKind.Archive, BrowseMedia.None, false);
}
