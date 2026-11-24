// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Fits the park's original level-select photograph into a gallery tile.</summary>
internal static class Thps1PsxLevelArtwork
{
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        using var stream = artwork.OpenRead(token);
        var original = ImageThumbnailDecoder.Decode(stream, 1024 * 1024, 1024, token);
        return ImageThumbnailFitter.Fit(original, pixels, token);
    }
}
