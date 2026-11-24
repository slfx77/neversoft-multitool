// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Decodes the PS2 loading image named in the park's original level script.</summary>
internal static class ThugPs2ParkArtwork
{
    internal static DecodedImage Read(AssetSource artwork, int pixels, CancellationToken token)
    {
        using var stream = artwork.OpenRead(token);
        var bytes = SourceFileRead.ReadRemainingBytes(stream, artwork.DisplayName, 4 * 1024 * 1024,
            cancellationToken: token);
        if (bytes.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 2)
            throw new InvalidDataException("Expected a version 2 PS2 loading image.");
        var result = Ps2ImgV2File.Parse(bytes);
        if (!result.Success || result.Textures.Count != 1 || result.Textures[0].Pixels is not { } rgba)
            throw new InvalidDataException(result.ErrorMessage ?? "Invalid Underground PS2 loading image.");
        var image = result.Textures[0];
        return ImageThumbnailFitter.Fit(new DecodedImage(image.Width, image.Height, rgba), pixels, token);
    }
}
