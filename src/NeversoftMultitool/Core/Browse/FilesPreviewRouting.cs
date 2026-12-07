// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Which surface previews a node. Media decides first, so a texture or model whose name is also an archive name
///     (x.img.ps2, a PC .dat image, a GBA cart, a worldzone PAK) and a container with pictures or sound get their
///     picture, player or 3D view on a single click. Only folders, and archives and containers without media, get the
///     placeholder.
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

    /// <summary>The surface for a kind and media, first match: folder, model or level, audio or video, picture, level without media, else contents.</summary>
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

        if ((media & (BrowseMedia.Video | BrowseMedia.Audio)) != 0)
        {
            return FilesPreviewSurface.Media;
        }

        if ((media & (BrowseMedia.Texture | BrowseMedia.Bitmap)) != 0)
        {
            return FilesPreviewSurface.Image;
        }

        return kind is BrowseNodeKind.Archive or BrowseNodeKind.Container
            ? FilesPreviewSurface.Placeholder
            : FilesPreviewSurface.Contents;
    }
}
