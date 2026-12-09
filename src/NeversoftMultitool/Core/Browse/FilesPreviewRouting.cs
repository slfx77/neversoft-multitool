// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Which surface previews a node. Media decides first, so a texture or model whose name is also an archive name
///     (x.img.ps2, a PC .dat image, a GBA cart, a worldzone PAK) and a container with pictures or sound get their
///     picture, player or 3D view on a single click. Only folders, and archives and containers without media, get the
///     placeholder. A container with pictures shows its first member, as the Textures view shows a selected PSX.
/// </summary>
internal static class FilesPreviewRouting
{
    /// <summary>The surface for a node.</summary>
    /// <param name="node">The selected node.</param>
    /// <returns>The surface.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static FilesPreviewSurface Select(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Select(node.Kind, node.Media);
    }

    /// <summary>
    ///     The surface for a kind and media, first match: folder, model or level, video, picture, audio, level without
    ///     media, else contents. A cart with pictures and music shows its pictures; its sounds play as its members.
    /// </summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <returns>The surface.</returns>
    public static FilesPreviewSurface Select(BrowseNodeKind kind, BrowseMedia media)
    {
        if (kind == BrowseNodeKind.Folder)
        {
            return FilesPreviewSurface.Placeholder;
        }

        if ((media & (BrowseMedia.Model | BrowseMedia.Level)) != 0)
        {
            return FilesPreviewSurface.Model;
        }

        if ((media & BrowseMedia.Video) != 0)
        {
            return FilesPreviewSurface.Media;
        }

        if ((media & (BrowseMedia.Texture | BrowseMedia.Bitmap)) != 0)
        {
            return FilesPreviewSurface.Image;
        }

        if ((media & BrowseMedia.Audio) != 0)
        {
            return FilesPreviewSurface.Audio;
        }

        return kind is BrowseNodeKind.Archive or BrowseNodeKind.Container
            ? FilesPreviewSurface.Placeholder
            : FilesPreviewSurface.Contents;
    }

    /// <summary>
    ///     The surface for a node when one of the media surfaces is not available: the next surface the node's media
    ///     has, in the same order, then the placeholder or contents. So until the 3D view exists a PSX, which is a
    ///     model and a texture file, shows its first texture and not its bytes.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <param name="isAvailable">Whether a surface can show the node; asked for Model, Media, Image and Audio only.</param>
    /// <returns>The first available surface, or Placeholder or Contents, which always are.</returns>
    /// <exception cref="ArgumentNullException">The node or the test is null.</exception>
    public static FilesPreviewSurface Select(BrowseNode node, Func<FilesPreviewSurface, bool> isAvailable)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Select(node.Kind, node.Media, isAvailable);
    }

    /// <summary>The surface for a kind and media among the available ones; see the node overload.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <param name="isAvailable">Whether a surface can show the node; asked for Model, Media, Image and Audio only.</param>
    /// <returns>The first available surface, or Placeholder or Contents.</returns>
    /// <exception cref="ArgumentNullException">The test is null.</exception>
    public static FilesPreviewSurface Select(BrowseNodeKind kind, BrowseMedia media,
        Func<FilesPreviewSurface, bool> isAvailable)
    {
        ArgumentNullException.ThrowIfNull(isAvailable);
        var remaining = media;
        while (true)
        {
            var surface = Select(kind, remaining);
            if (surface is FilesPreviewSurface.Placeholder or FilesPreviewSurface.Contents || isAvailable(surface))
            {
                return surface;
            }

            remaining &= ~MediaOf(surface);
        }
    }

    /// <summary>
    ///     Whether a node has bytes of its own that Contents (text and hex) can show beside its media surface: a file,
    ///     archive or container of the source or of an entered archive. A folder has none, and neither has a member of
    ///     a container, which is a part of its container's bytes.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <returns>True when Contents can show the node.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static bool HasContents(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return !node.IsFolder && node.Origin is SourceEntryOrigin or ArchiveEntryOrigin;
    }

    /// <summary>The media a surface shows.</summary>
    /// <param name="surface">A media surface.</param>
    /// <returns>The media flags that route to it.</returns>
    private static BrowseMedia MediaOf(FilesPreviewSurface surface) => surface switch
    {
        FilesPreviewSurface.Model => BrowseMedia.Model | BrowseMedia.Level,
        FilesPreviewSurface.Media => BrowseMedia.Video,
        FilesPreviewSurface.Image => BrowseMedia.Texture | BrowseMedia.Bitmap,
        FilesPreviewSurface.Audio => BrowseMedia.Audio,
        _ => ~BrowseMedia.None
    };
}
