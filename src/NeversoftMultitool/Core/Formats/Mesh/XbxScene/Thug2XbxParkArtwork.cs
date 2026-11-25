// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Fits the original Xbox-format loading image selected by a THUG2 park manifest.</summary>
internal static class Thug2XbxParkArtwork
{
    /// <summary>Reads one bounded original IMG and returns upright, owned, aspect-preserving gallery pixels.</summary>
    /// <param name="artwork">The original image; its source owner remains borrowed through the read.</param>
    /// <param name="pixels">The positive physical cell extent.</param>
    /// <param name="token">Cancels opening, reading and fitting before publication.</param>
    /// <returns>Fitted RGBA pixels, independent of the retired input cursor.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cell extent is not positive.</exception>
    /// <exception cref="InvalidDataException">The original image cannot be decoded.</exception>
    /// <exception cref="NotSupportedException">The encoded image exceeds the bounded input allowance.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(artwork);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        token.ThrowIfCancellationRequested();
        using var stream = artwork.OpenRead(token);
        var bytes = SourceFileRead.ReadRemainingBytes(stream, artwork.DisplayName, 4 * 1024 * 1024,
            cancellationToken: token);
        var result = XbxImgFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.Textures.Count != 1 || result.Textures[0].Pixels is not { } rgba)
            throw new InvalidDataException(result.ErrorMessage ?? "Invalid THUG2 park loading image.");
        var image = result.Textures[0];
        // The park loading screens store their rows bottom-up. Reverse only these owned artwork pixels;
        // the generic IMG decoder and scene texture coordinate conventions remain unchanged.
        var stride = checked(image.Width * 4);
        var row = new byte[stride];
        for (var y = 0; y < image.Height / 2; y++)
        {
            token.ThrowIfCancellationRequested();
            var top = rgba.AsSpan(y * stride, stride);
            var bottom = rgba.AsSpan((image.Height - 1 - y) * stride, stride);
            top.CopyTo(row);
            bottom.CopyTo(top);
            row.CopyTo(bottom);
        }
        return ImageThumbnailFitter.Fit(new DecodedImage(image.Width, image.Height, rgba), pixels, token);
    }
}
