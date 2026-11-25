// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture.Psp;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Fits the menu's original, top-down 64 × 64 Remix level-select sign.</summary>
internal static class PspRemixParkArtwork
{
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(artwork);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        using var stream = artwork.OpenRead(token);
        // The shipped signs are 2,144-byte swizzled T4 IMGs with a 16-color RGBA palette.
        var bytes = SourceFileRead.ReadRemainingBytes(stream, artwork.DisplayName, 32 + 64 * 64 * 4,
            cancellationToken: token);
        var result = PspImgFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        if (!result.Success || BitConverter.ToUInt32(bytes, 4) != PspImgFile.PspBuildWord ||
            result.Textures.Count != 1 || result.Textures[0] is not { Width: 64, Height: 64, Pixels: { } rgba })
        {
            throw new InvalidDataException(result.ErrorMessage ?? "Invalid Remix park sign.");
        }
        return ImageThumbnailFitter.Fit(new DecodedImage(64, 64, rgba), pixels, token);
    }
}
