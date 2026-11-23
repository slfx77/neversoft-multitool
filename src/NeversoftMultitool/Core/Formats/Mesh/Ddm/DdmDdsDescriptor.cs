// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Reads validated DDS storage metadata and visible BC1 selectors without decoding or retaining pixels.</summary>
internal static class DdmDdsDescriptor
{
    internal static SceneTextureDescriptor Read(Stream member, CancellationToken token)
    {
        var chain = DdsImageDecoder.InspectMipChain(member, token);
        // The shared chain reader restores the cursor, validates lower levels, and supplies the actual header size.
        Span<byte> header = stackalloc byte[148];
        header = header[..checked((int)chain.Levels[0].EncodedOffset)];
        member.ReadExactly(header);
        var info = DdsImageDecoder.InspectHeader(header, token);
        var channels = info.Compression == "BC1"
            ? (UsesTransparency(member, chain, token) ? "RGBA" : "RGB")
            : info.StoredChannels;
        var organization = channels switch
        {
            "R" => SceneTextureChannels.R,
            "RG" => SceneTextureChannels.Rg,
            "RGB" => SceneTextureChannels.Rgb,
            "RGBA" => SceneTextureChannels.Rgba,
            "L" => SceneTextureChannels.Luminance,
            "LA" => SceneTextureChannels.LuminanceAlpha,
            _ => SceneTextureChannels.Unknown
        };
        var mips = chain.Levels.Select(mip => new SceneTextureMip(mip.Level, SceneTextureMipPresence.Authored,
            mip.Width, mip.Height, 1));
        return new SceneTextureDescriptor(chain.Width, chain.Height, depth: 1, arrayLayers: 1, isCube: false,
            mipLevels: mips, pixelFormatNamespace: "DDS", pixelFormatCode: chain.FormatId, bitsPerPixel: chain.BitsPerPixel,
            channels: organization, compression: chain.Compression, colorSpace: chain.ColorSpace,
            colorSpaceProvenance: chain.ColorSpace == SceneColorSpace.Unknown ? SceneValueProvenance.Unknown : SceneValueProvenance.Authored,
            alphaMeaning: chain.AlphaMode, layout: channels);
    }

    private static bool UsesTransparency(Stream member, DdsMipChainInfo chain, CancellationToken token)
    {
        const int blockSize = 8;
        const int blockWidth = 4;
        Span<byte> buffer = stackalloc byte[4096];
        foreach (var level in chain.Levels)
        {
            member.Position = level.EncodedOffset;
            var blocksWide = (int)(((long)level.Width + blockWidth - 1) / blockWidth);
            var blocksHigh = (int)(((long)level.Height + blockWidth - 1) / blockWidth);
            for (var y = 0; y < blocksHigh;)
            {
                // Narrow levels fit several whole block rows. A wide level is tiled within its current row.
                var rows = Math.Min(blocksHigh - y, Math.Max(1, buffer.Length / blockSize / blocksWide));
                var height = Math.Min(level.Height - y * blockWidth, rows * blockWidth);
                for (var x = 0; x < blocksWide;)
                {
                    token.ThrowIfCancellationRequested();
                    var columns = Math.Min(blocksWide - x, buffer.Length / blockSize);
                    var width = Math.Min(level.Width - x * blockWidth, columns * blockWidth);
                    var tile = buffer[..(rows * columns * blockSize)];
                    member.ReadExactly(tile);
                    if (Bc1BlockInspector.UsesTransparency(tile, width, height, token)) return true;
                    x += columns;
                }
                y += rows;
            }
        }
        return false;
    }
}
