// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Fits original top-down Remix signs and Project 8 posters/loading images.</summary>
internal static class PspRemixParkArtwork
{
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(artwork);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        using var stream = artwork.OpenRead(token);
        // P8's posters are 128 square and its loading artwork is 480 × 272.
        // Bound encoded and decoded extents before the general IMG parser allocates.
        var bytes = SourceFileRead.ReadRemainingBytes(stream, artwork.DisplayName, 32 + 1024 * 1024 * 4 + 1024,
            cancellationToken: token);
        var project8 = bytes.Length >= 32 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 4;
        if (!PspImgFile.IsPspImg(bytes) || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) > 10 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)) > 10 ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28)) > 1024 ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(30)) > 1024)
        {
            throw new InvalidDataException("Invalid PSP park artwork header.");
        }
        var result = PspImgFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.Textures.Count != 1 || result.Textures[0].Pixels is not { } rgba ||
            (!project8 && (result.Textures[0].Width != 64 || result.Textures[0].Height != 64)))
        {
            throw new InvalidDataException(result.ErrorMessage ?? "Invalid PSP park artwork.");
        }
        return ImageThumbnailFitter.Fit(new DecodedImage(result.Textures[0].Width, result.Textures[0].Height, rgba), pixels, token);
    }
}
