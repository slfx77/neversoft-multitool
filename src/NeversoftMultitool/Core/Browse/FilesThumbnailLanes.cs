// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Which producer draws a node's tile. Files asks its producers ("lanes") in a fixed order, and the first lane
///     whose media the node has draws the tile: models first, then pictures. So a PSX, which is a model and a
///     texture file, gets the model's isometric picture; a lane that declines a node passes it to the next lane with
///     one of its media, so a PSX that holds only textures gets its first texture.
/// </summary>
internal static class FilesThumbnailLanes
{
    /// <summary>
    ///     The media the model lane draws: models and levels, as the Models view's gallery draws them. That lane is
    ///     registered first, so it is asked first.
    /// </summary>
    public const BrowseMedia Models = BrowseMedia.Model | BrowseMedia.Level;

    /// <summary>The media the picture lane draws: textures and bitmaps.</summary>
    public const BrowseMedia Pictures = BrowseMedia.Texture | BrowseMedia.Bitmap;

    /// <summary>The lane that draws a node's tile.</summary>
    /// <param name="node">Any node.</param>
    /// <param name="lanes">The media of each registered lane, in the order the lanes are asked.</param>
    /// <returns>The index of the first lane whose media the node has, or -1 when the tile keeps its glyph.</returns>
    /// <exception cref="ArgumentNullException">The node or the lanes are null.</exception>
    public static int Select(BrowseNode node, IReadOnlyList<BrowseMedia> lanes)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Select(node.Kind, node.Media, lanes);
    }

    /// <summary>The lane that draws the tile of a kind and media; a folder never has a picture.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <param name="lanes">The media of each registered lane, in the order the lanes are asked.</param>
    /// <returns>The index of the first lane whose media intersects, or -1.</returns>
    /// <exception cref="ArgumentNullException">The lanes are null.</exception>
    public static int Select(BrowseNodeKind kind, BrowseMedia media, IReadOnlyList<BrowseMedia> lanes) =>
        Next(kind, media, lanes, -1);

    /// <summary>The lane asked after another lane declined a node.</summary>
    /// <param name="node">Any node.</param>
    /// <param name="lanes">The media of each registered lane, in the order the lanes are asked.</param>
    /// <param name="after">The index of the lane that declined the node, or -1 for the first lane.</param>
    /// <returns>The index of the next lane whose media the node has, or -1 when the tile keeps its glyph.</returns>
    /// <exception cref="ArgumentNullException">The node or the lanes are null.</exception>
    public static int Next(BrowseNode node, IReadOnlyList<BrowseMedia> lanes, int after)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Next(node.Kind, node.Media, lanes, after);
    }

    /// <summary>The lane after a given one whose media intersects a kind and media; a folder never has a picture.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <param name="lanes">The media of each registered lane, in the order the lanes are asked.</param>
    /// <param name="after">The index to search after, or -1 to search from the first lane.</param>
    /// <returns>The index of the next lane whose media intersects, or -1.</returns>
    /// <exception cref="ArgumentNullException">The lanes are null.</exception>
    public static int Next(BrowseNodeKind kind, BrowseMedia media, IReadOnlyList<BrowseMedia> lanes, int after)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        if (kind == BrowseNodeKind.Folder)
        {
            return -1;
        }

        for (var index = Math.Max(after + 1, 0); index < lanes.Count; index++)
        {
            if ((media & lanes[index]) != 0)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    ///     Whether the picture lane and the image preview read a node with the texture readers (true) or with the
    ///     bitmap decoder (false). Texture comes first, so a PNG, which both claim, looks as it does in Textures. A GIF
    ///     never has texture media in Files (<see cref="IsBitmapFirst" />), so the bitmap decoder reads it.
    /// </summary>
    /// <param name="media">The node media.</param>
    /// <returns>True when the node has texture media.</returns>
    public static bool IsTexture(BrowseMedia media) => (media & BrowseMedia.Texture) != 0;

    /// <summary>
    ///     Whether Files leaves a name to the bitmap decoder although the texture reader takes it too: a GIF (owner
    ///     ruling of 2026-12-08). Only the bitmap decoder offers a GIF's frames in the preview and converts the first
    ///     frame of an animated GIF, which the texture reader refuses. Files' texture name rule skips these names, so
    ///     their nodes have bitmap media only and are previewed, tiled and extracted as bitmaps. PNG and BMP stay with
    ///     the textures.
    /// </summary>
    /// <param name="fileName">A file name or path; only its extension is read.</param>
    /// <returns>True for a .gif name.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    public static bool IsBitmapFirst(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return OrdinalFileName.HasSuffix(fileName, ".gif");
    }
}
