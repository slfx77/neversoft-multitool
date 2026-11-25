// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

/// <summary>Fits the original PS2 menu photograph without changing its orientation or owning its archive.</summary>
internal static class Thps3Ps2LevelArtwork
{
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        using var stream = artwork.OpenRead(token);
        var original = ImageThumbnailDecoder.Decode(stream, 1024 * 1024, 1024, token);
        return ImageThumbnailFitter.Fit(original, pixels, token);
    }
}
