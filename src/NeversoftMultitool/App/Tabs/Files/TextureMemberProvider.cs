// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>
///     Lists the textures inside a texture file, so double-clicking a PSX in Files shows just its textures. The
///     listing is the Textures view's own (<see cref="TextureContainerChildren" />); each member keeps its
///     <see cref="PsxTextureEntry" />, which the picture preview and the tile pictures read.
/// </summary>
/// <remarks>
///     Registers nothing on the request's lifetime: a texture row keeps only names and sizes, and every later read
///     opens the file again under the reader's own lease.
/// </remarks>
internal sealed class TextureMemberProvider : IBrowseMemberProvider
{
    private readonly FilesTextureRows _rows;

    /// <summary>Lists through the rows Files keeps per texture file.</summary>
    /// <param name="rows">The rows shared with the picture preview and the tile pictures.</param>
    /// <exception cref="ArgumentNullException">The rows are null.</exception>
    internal TextureMemberProvider(FilesTextureRows rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _rows = rows;
    }

    /// <summary>
    ///     The texture name rule of Files' classifier: texture media for every name the texture exporters claim
    ///     (<see cref="TextureTabTextureOperations.IsTextureFile" />), except a name Files leaves to the bitmap decoder
    ///     (<see cref="FilesThumbnailLanes.IsBitmapFirst" />: a GIF), which then has bitmap media only.
    /// </summary>
    /// <param name="fileName">A file name.</param>
    /// <returns>Texture when the exporters claim the name and Files does not leave it to the bitmap decoder.</returns>
    internal static BrowseMedia NameRule(string fileName) =>
        TextureTabTextureOperations.IsTextureFile(fileName) && !FilesThumbnailLanes.IsBitmapFirst(fileName)
            ? BrowseMedia.Texture
            : BrowseMedia.None;

    /// <summary>
    ///     Claims every texture file whose format can hold several textures. Formats that always hold one picture
    ///     (PNG and BMP, PVR, a carved N64 record) are not claimed, so double-clicking them reads nothing.
    /// </summary>
    /// <param name="fileName">The file's name.</param>
    /// <param name="media">The media the name rules claim.</param>
    /// <returns>True for a texture file that may hold several textures.</returns>
    public bool Claims(string fileName, BrowseMedia media)
    {
        if ((media & BrowseMedia.Texture) == 0)
        {
            return false;
        }

        return TextureTabTextureOperations.ClassifyFormat(fileName) is not (TextureFileFormat.StandardImage
            or TextureFileFormat.Pvr or TextureFileFormat.N64Tex);
    }

    /// <summary>Reads the file's texture list and returns one member per texture, in the file's order.</summary>
    /// <param name="request">The container node and its bytes.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>The members; a file the reader cannot list gives none, and it is then not entered.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var parent = _rows.Get(request.Container, request.Source);
        TextureContainerChildren.Ensure(parent, null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var children = parent.CachedChildren;
        if (children is null || children.Count == 0)
        {
            return [];
        }

        var members = new BrowseMemberRow[children.Count];
        for (var index = 0; index < members.Length; index++)
        {
            var texture = children[index];
            members[index] = new BrowseMemberRow(texture.NameDisplay, BrowseMedia.Texture, texture);
        }

        return members;
    }
}
