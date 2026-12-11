// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

/// <summary>Reads lower levels from the separate, tiled allocation of a square BC1 or BC3 texture.</summary>
internal static class XenosPackedMipChain
{
    internal const int RecordBytes = 40;
    private const int TileBlocks = 32;
    private const int BlockSize = 4;
    private const int PageBytes = 4096;
    private const int TailBaseLog2 = 4;

    internal static bool TryReadLayout(ReadOnlySpan<byte> file, int tableOffset, int count, int index,
        int fetchEnd, int firstPayload, out Layout layout)
    {
        layout = default;
        if (fetchEnd > file.Length || !TryReadRow(file.Slice(tableOffset + index * RecordBytes, RecordBytes),
                file.Slice(fetchEnd - 24, 24), firstPayload, file.Length, out layout))
        {
            return false;
        }
        var end = layout.Offset + layout.Length;
        for (var i = 0; i < count; i++)
        {
            var row = file.Slice(tableOffset + i * RecordBytes, RecordBytes);
            var baseOffset = BinaryPrimitives.ReadInt32BigEndian(row[0x24..]);
            var mipOffset = BinaryPrimitives.ReadInt32BigEndian(row[0x18..]);
            if ((baseOffset >= layout.Offset && baseOffset < end) ||
                (i != index && mipOffset >= layout.Offset && mipOffset < end))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryReadRow(ReadOnlySpan<byte> row, ReadOnlySpan<byte> fetch,
        int firstPayload, int fileLength, out Layout layout)
    {
        layout = default;
        var flags = BinaryPrimitives.ReadUInt32BigEndian(fetch);
        var format = BinaryPrimitives.ReadUInt32BigEndian(fetch[4..]);
        var dimensions = BinaryPrimitives.ReadUInt32BigEndian(fetch[8..]);
        var lod = BinaryPrimitives.ReadUInt32BigEndian(fetch[16..]);
        var storage = BinaryPrimitives.ReadUInt32BigEndian(fetch[20..]);
        var size = BinaryPrimitives.ReadUInt16BigEndian(row[8..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(row[10..]);
        var maxLevel = (int)((lod >> 6) & 15);
        var bytesPerBlock = (format & 63) switch { 18 => 8, 20 => 16, _ => 0 };
        if (bytesPerBlock == 0 || size is < 32 or > 128 || height != size || !BitOperations.IsPow2(size) ||
            (dimensions & 0x1FFF) + 1 != size || ((dimensions >> 13) & 0x1FFF) + 1 != size ||
            (flags & 0x80000000u) == 0 || ((format >> 6) & 3) != 1 || (format & 0x400) != 0 ||
            ((storage >> 9) & 7) != 5 || ((lod >> 2) & 15) != 0 ||
            maxLevel == 0 || maxLevel > BitOperations.Log2(size) || row[0x14] != maxLevel + 1)
        {
            return false;
        }

        // The fetch addresses are relocated when the game loads the texture.
        // The dictionary keeps the lower allocation's file address in its row.
        var offset = BinaryPrimitives.ReadInt32BigEndian(row[0x18..]);
        var tail = BitOperations.Log2(size) - TailBaseLog2;
        var tileByteLength = TileBlocks * TileBlocks * bytesPerBlock;
        var length = Math.Min(maxLevel, tail) * tileByteLength;
        if (offset < firstPayload || offset > fileLength - length || offset % PageBytes != 0)
        {
            return false;
        }
        layout = new Layout(size, maxLevel, tail, bytesPerBlock, offset, length);
        return true;
    }

    internal static IReadOnlyList<SceneImageMipLevel> Decode(ReadOnlySpan<byte> file, Layout layout,
        CancellationToken token)
    {
        var levels = new SceneImageMipLevel[layout.LowerLevelCount];
        var tileBytes = TileBlocks * TileBlocks * layout.BytesPerBlock;
        for (var level = 1; level <= layout.LowerLevelCount; level++)
        {
            token.ThrowIfCancellationRequested();
            var size = layout.Size >> level;
            var blocks = Math.Max(1, size / BlockSize);
            var packedIndex = level - layout.TailLevel;
            var x = packedIndex is >= 0 and < 3 ? 4 >> packedIndex : 0;
            var y = packedIndex >= 3 ? 4 >> (packedIndex - 2) : 0;
            var tile = Math.Min(level, layout.TailLevel) - 1;
            var source = file.Slice(layout.Offset + tile * tileBytes, tileBytes);
            var rowBytes = blocks * layout.BytesPerBlock;
            var linear = new byte[blocks * rowBytes];
            XenosTextureLayout.Untile(source, linear, blocks, blocks, TileBlocks,
                layout.BytesPerBlock, rowBytes, x, y);
            for (var i = 0; i < linear.Length; i += 2)
            {
                (linear[i], linear[i + 1]) = (linear[i + 1], linear[i]);
            }
            var pixels = layout.BytesPerBlock == 8 ? DxtDecoder.DecodeDxt1(linear, size, size) :
                DxtDecoder.DecodeDxt5(linear, size, size);
            levels[level - 1] = new SceneImageMipLevel(size, size,
                ImageWriter.WritePngToMemory(size, size, NextGenTexFile.FlipRows(pixels, size, size)));
        }
        return levels;
    }

    internal readonly record struct Layout(int Size, int LowerLevelCount, int TailLevel,
        int BytesPerBlock, int Offset, int Length);
}
