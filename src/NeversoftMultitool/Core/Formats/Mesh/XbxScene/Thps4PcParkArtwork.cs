// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Fits the original loading screen selected by the park's Levels.qb entry.</summary>
internal static class Thps4PcParkArtwork
{
    // All original park loading screens are 640x448 BGRA32, including the shared editor artwork.
    private const int MaximumBytes = 32 + 1024 * 1024 * 4;

    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        using var stream = artwork.OpenRead(token);
        var bytes = SourceFileRead.ReadRemainingBytes(stream, artwork.DisplayName, MaximumBytes, cancellationToken: token);
        var result = Thps4PcDatImageFile.Parse(bytes);
        if (!result.Success || result.Textures.Count != 1 || result.Textures[0].Pixels is not { } rgba)
            throw new InvalidDataException(result.ErrorMessage ?? "Invalid THPS4 PC loading image.");
        var image = result.Textures[0];
        return ImageThumbnailFitter.Fit(new DecodedImage(image.Width, image.Height, rgba), pixels, token);
    }
}
