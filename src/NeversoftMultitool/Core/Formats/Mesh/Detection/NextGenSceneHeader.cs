// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Detection;

/// <summary>Locates the big-endian Xbox 360 / PS3 CScene past its material list and declared padding.</summary>
internal static class NextGenSceneHeader
{
    private const int HeaderSize = 0x28;
    internal const uint MaterialEnd = 0xBABEFACE;

    internal static bool TryFindSceneOffset(ReadOnlySpan<byte> data, out int scene)
    {
        scene = 0;
        if (!TryFindMarker(data, data.Length, out var marker) ||
            !TryReadMarker(data[(int)marker..], marker, data.Length, out var offset))
        {
            return false;
        }
        scene = (int)offset;
        return true;
    }

    /// <summary>Reads just the fixed header and eight bytes at its original material-end offset.</summary>
    internal static bool IsNextGenScene(Stream input)
    {
        var length = input.Length;
        if (length < 0x40)
        {
            return false;
        }
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        if (!TryFindMarker(header, length, out var marker))
        {
            return false;
        }
        input.Position = marker;
        Span<byte> record = stackalloc byte[8];
        input.ReadExactly(record);
        return TryReadMarker(record, marker, length, out _);
    }

    internal static bool TryFindMarker(ReadOnlySpan<byte> header, long length, out long marker)
    {
        marker = 0;
        if (length < 0x40 || header.Length < HeaderSize)
        {
            return false;
        }
        for (var offset = 4; offset < 0x20; offset += 4)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(header[offset..]) != 0xFAAABACA)
            {
                return false;
            }
        }
        var materialSize = BinaryPrimitives.ReadInt32BigEndian(header[0x24..]);
        marker = 0x20L + materialSize;
        return materialSize > 0 && marker <= length - 8;
    }

    private static bool TryReadMarker(ReadOnlySpan<byte> record, long marker, long length, out long scene)
    {
        var pad = BinaryPrimitives.ReadInt32BigEndian(record[4..]);
        scene = marker + 8 + pad;
        return BinaryPrimitives.ReadUInt32BigEndian(record) == MaterialEnd && pad >= 0 && scene < length;
    }
}
