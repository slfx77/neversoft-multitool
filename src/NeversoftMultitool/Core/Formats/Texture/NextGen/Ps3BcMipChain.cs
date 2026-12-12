// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

/// <summary>Owns the authored lower levels of one tightly packed 2D PS3 BC1 or BC3 image.</summary>
internal sealed class Ps3BcMipChain
{
    private readonly Level[] _levels;
    private readonly byte[] _bytes;
    private readonly int _blockBytes;

    private Ps3BcMipChain(Level[] levels, ReadOnlySpan<byte> bytes, int blockBytes)
    {
        _levels = levels;
        _bytes = bytes.ToArray();
        _blockBytes = blockBytes;
    }

    internal static Ps3BcMipChain? Read(int width, int height, byte mipCount, int offset, int length,
        ReadOnlySpan<byte> gcm, ReadOnlySpan<byte> vram)
    {
        // Unflagged 2D, one slice, identity BC channel remap and an offset matching the dictionary record.
        if (gcm is not [0x86 or 0x88, > 1, 2, 0, ..] || gcm.Length != 24 || gcm[1] != mipCount
            || BinaryPrimitives.ReadUInt32BigEndian(gcm[4..]) != 0xAAE4
            || BinaryPrimitives.ReadUInt16BigEndian(gcm[8..]) != width
            || BinaryPrimitives.ReadUInt16BigEndian(gcm[10..]) != height
            || BinaryPrimitives.ReadUInt16BigEndian(gcm[12..]) != 1
            || BinaryPrimitives.ReadUInt16BigEndian(gcm[14..]) != 0
            || BinaryPrimitives.ReadUInt32BigEndian(gcm[16..]) != 0
            || BinaryPrimitives.ReadUInt32BigEndian(gcm[20..]) != (uint)offset
            || offset < 0 || length <= 0 || offset > vram.Length - length)
        {
            return null;
        }

        var blockBytes = gcm[0] == 0x86 ? 8 : 16;
        var baseLength = EncodedSize(width, height, blockBytes);
        var next = baseLength;
        var lower = new Level[mipCount - 1];
        for (var index = 0; index < lower.Length; index++)
        {
            if (width == 1 && height == 1)
            {
                return null;
            }

            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            var bytes = EncodedSize(width, height, blockBytes);
            if (next > length - bytes)
            {
                return null;
            }

            lower[index] = new Level(width, height, next - baseLength, bytes);
            next += bytes;
        }

        return next == length ? new Ps3BcMipChain(lower, vram.Slice(offset + baseLength, next - baseLength), blockBytes) : null;
    }

    internal IReadOnlyList<SceneImageMipLevel> Decode(CancellationToken token)
    {
        var mips = new SceneImageMipLevel[_levels.Length];
        for (var index = 0; index < _levels.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var level = _levels[index];
            var blocks = _bytes.AsSpan(level.Offset, level.Length);
            var storedRows = _blockBytes == 8
                ? DxtDecoder.DecodeDxt1(blocks, level.Width, level.Height)
                : DxtDecoder.DecodeDxt5(blocks, level.Width, level.Height);
            var pixels = NextGenTexFile.FlipRows(storedRows, level.Width, level.Height);
            var png = ImageWriter.WritePngToMemory(level.Width, level.Height, pixels);
            mips[index] = new SceneImageMipLevel(level.Width, level.Height, png);
        }
        token.ThrowIfCancellationRequested();
        return mips;
    }

    private static int EncodedSize(int width, int height, int blockBytes) =>
        checked(((width + 3) / 4) * ((height + 3) / 4) * blockBytes);

    private readonly record struct Level(int Width, int Height, int Offset, int Length);
}
