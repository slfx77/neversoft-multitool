// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     The picture lane of the Files tiles: a texture file shows its first texture, a texture member its own
///     texture, a bitmap its top image at the width the preview uses. The decoders are the Textures and Bitmaps
///     views' own. Nothing is written to disk: the producer has no disk cache and decodes straight from the node's
///     bytes; pictures are kept by the loader, in memory.
/// </summary>
/// <remarks>
///     <see cref="Prepare" /> runs on the UI thread, <see cref="Produce" /> on the lane's worker. Files holds the
///     node's lease from before the request until the loader has drained.
/// </remarks>
internal sealed class FilesPictureProducer : IFilesThumbnailProducer
{
    private const int MaximumDetail = 4096;

    private readonly FilesBitmapRows _bitmaps;
    private readonly TextureBrowserThumbnailProducer _producer = TextureBrowserThumbnailProducer.ForFiles();
    private readonly FilesTextureRows _textures;
    private readonly BrowseTree _tree;

    /// <summary>Draws the pictures of one tree.</summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="textures">The texture rows shared with the preview and the member listing.</param>
    /// <param name="bitmaps">The bitmap rows shared with the preview, which carry each bitmap's width.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesPictureProducer(BrowseTree tree, FilesTextureRows textures, FilesBitmapRows bitmaps)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(bitmaps);
        _tree = tree;
        _textures = textures;
        _bitmaps = bitmaps;
    }

    /// <summary>Makes the node's row from the tree, so the worker reads no tree state.</summary>
    /// <param name="node">The tile's node.</param>
    /// <returns>False when the node has no bytes the picture readers can borrow.</returns>
    public bool Prepare(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return FilesThumbnailLanes.IsTexture(node.Media)
            ? _textures.TryResolve(node, _tree, out _, out _)
            : _bitmaps.Get(node, _tree) is not null;
    }

    /// <summary>Decodes and fits one picture.</summary>
    /// <param name="node">A prepared node.</param>
    /// <param name="cellPixels">The tile's edge in device pixels.</param>
    /// <param name="token">Cancels the read and the decode.</param>
    /// <returns>The picture; a result with the reason when the file cannot be decoded; null when it has no picture.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public ThumbnailContent? Produce(BrowseNode node, int cellPixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        var texture = FilesThumbnailLanes.IsTexture(node.Media);
        try
        {
            var image = texture ? ProduceTexture(node, cellPixels, token) : ProduceBitmap(node, cellPixels, token);
            return image is null ? null : new ThumbnailContent(image);
        }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException or ArgumentException
                                          or IOException or UnauthorizedAccessException or OverflowException
                                          or IndexOutOfRangeException)
        {
            token.ThrowIfCancellationRequested();
            var detail = error.Message.Length > MaximumDetail ? error.Message[..MaximumDetail] : error.Message;
            return new ThumbnailContent(null,
                [DocumentText.Resource(texture ? "Status.TexturePreviewFailed" : "Status.BitmapPreviewFailed", detail)]);
        }
    }

    /// <summary>Retires what the decoders left open, before the leases are released.</summary>
    /// <returns>Completion of this attempt; a failure keeps the inputs for another call.</returns>
    public ValueTask DisposeAsync() => _producer.DisposeAsync();

    /// <summary>The first texture of a file, or the texture of a member.</summary>
    /// <param name="node">A texture file or member node.</param>
    /// <param name="cellPixels">The tile's edge in device pixels.</param>
    /// <param name="token">Cancels the decode.</param>
    /// <returns>The fitted picture, or null when the file has no such texture.</returns>
    private DecodedImage? ProduceTexture(BrowseNode node, int cellPixels, CancellationToken token)
    {
        if (!_textures.TryFind(node, out var parent, out var member))
        {
            return null;
        }

        var format = parent.Format;
        // Not persistent: the producer then neither opens a disk cache nor snapshots the file to a temporary one.
        return _producer.Produce(parent.Source, Identity(node), member?.Index ?? 0, cellPixels, false,
            (source, index, cancellation) => DecodeTexture(source, index, format, cancellation), token);
    }

    /// <summary>The top image of a bitmap at the width its row gives.</summary>
    /// <param name="node">A bitmap file node.</param>
    /// <param name="cellPixels">The tile's edge in device pixels.</param>
    /// <param name="token">Cancels the decode.</param>
    /// <returns>The fitted picture, or null when the node has no row.</returns>
    private DecodedImage? ProduceBitmap(BrowseNode node, int cellPixels, CancellationToken token)
    {
        if (_bitmaps.Find(node) is not { } row)
        {
            return null;
        }

        return _producer.Produce(row.Source, Identity(node), 0, cellPixels, false,
            (source, _, cancellation) => DecodeBitmap(source, row, cancellation), token);
    }

    /// <summary>The name the producer requires for a request; it keys nothing while nothing is persistent.</summary>
    /// <param name="node">The tile's node.</param>
    /// <returns>The node's path, or its name for a node without one.</returns>
    private static string Identity(BrowseNode node) => node.Path.Length > 0 ? node.Path : node.Name;

    /// <summary>Adapts the texture readers' RGBA result, as the Textures browser does.</summary>
    /// <param name="source">The file's bytes.</param>
    /// <param name="index">The texture's index in the file.</param>
    /// <param name="format">The file's format.</param>
    /// <param name="token">Cancels the decode.</param>
    /// <returns>The texture, or null when the file has none at the index.</returns>
    private static DecodedImage? DecodeTexture(AssetSource source, int index, TextureFileFormat format,
        CancellationToken token)
    {
        var result = TextureTabTextureOperations.GetPreviewRgba(source, index, format, token);
        return result is { } image ? new DecodedImage(image.width, image.height, image.rgba) : null;
    }

    /// <summary>Decodes a bitmap as its preview does, so tile and preview agree.</summary>
    /// <param name="source">The file's bytes.</param>
    /// <param name="row">The bitmap's row with its width.</param>
    /// <param name="token">Cancels the decode.</param>
    /// <returns>The picture.</returns>
    /// <exception cref="InvalidDataException">The decoder reported an error.</exception>
    private static DecodedImage DecodeBitmap(AssetSource source, FilesBitmapRow row, CancellationToken token)
    {
        var preview = BitmapPreviewLoader.Decode(source, row.FileName, row.EffectiveWidth(token), token);
        return preview.Image ?? throw new InvalidDataException(preview.Result.ErrorMessage ?? row.FileName);
    }
}
