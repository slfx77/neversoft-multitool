// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture.Pvr;

namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

/// <summary>Decodes tightly packed, single-level PS3 A8R8G8B8 surfaces with channel selection remaps.</summary>
internal static class Ps3SwizzledArgbTexture
{
    internal static byte[]? TryDecode(ReadOnlySpan<byte> source, ReadOnlySpan<byte> descriptor,
        int width, int height, int payloadOffset)
    {
        var byteCount = checked(width * height * 4);
        if (descriptor is not [0x85, 1, 2, 0, ..] || descriptor.Length != 24 ||
            !BitOperations.IsPow2(width) || !BitOperations.IsPow2(height) ||
            BinaryPrimitives.ReadUInt16BigEndian(descriptor[8..]) != width ||
            BinaryPrimitives.ReadUInt16BigEndian(descriptor[10..]) != height ||
            BinaryPrimitives.ReadUInt32BigEndian(descriptor[12..]) != 0x00010000 ||
            BinaryPrimitives.ReadUInt32BigEndian(descriptor[16..]) != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(descriptor[20..]) != (uint)payloadOffset ||
            source.Length != byteCount)
        {
            return null;
        }

        var remap = BinaryPrimitives.ReadUInt32BigEndian(descriptor[4..]);
        if ((remap & 0xFFFFFF00) != 0xAA00) // Each destination channel selects one source component.
        {
            return null;
        }

        var tileSize = Math.Min(width, height);
        var columnOffsets = MortonOffsets(width, tileSize, vertical: false);
        var rowOffsets = MortonOffsets(height, tileSize, vertical: true);
        var red = (int)((remap >> 2) & 3);
        var green = (int)((remap >> 4) & 3);
        var blue = (int)((remap >> 6) & 3);
        var alpha = (int)(remap & 3);
        var rgba = new byte[byteCount];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var stored = 4 * (rowOffsets[y] + columnOffsets[x]);
                var pixel = 4 * (y * width + x);
                rgba[pixel] = source[stored + red];
                rgba[pixel + 1] = source[stored + green];
                rgba[pixel + 2] = source[stored + blue];
                rgba[pixel + 3] = source[stored + alpha];
            }
        }
        return rgba;
    }

    private static int[] MortonOffsets(int length, int tileSize, bool vertical)
    {
        var offsets = new int[length];
        for (var coordinate = 0; coordinate < length; coordinate++)
        {
            var withinTile = coordinate % tileSize;
            var morton = vertical ? MortonCurve.Interleave(0, withinTile) : MortonCurve.Interleave(withinTile, 0);
            offsets[coordinate] = coordinate / tileSize * tileSize * tileSize + morton;
        }
        return offsets;
    }
}
