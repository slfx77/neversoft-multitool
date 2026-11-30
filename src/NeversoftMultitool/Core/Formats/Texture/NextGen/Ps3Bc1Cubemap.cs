// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

/// <summary>A single-level, packed RSX BC1 cube in its original face and row order.</summary>
internal sealed class Ps3Bc1Cubemap
{
    private readonly byte[] _blocks;

    private Ps3Bc1Cubemap(uint checksum, int size, uint channelRemap, byte[] blocks)
    {
        Checksum = checksum;
        Size = size;
        ChannelRemap = channelRemap;
        _blocks = blocks;
    }

    internal uint Checksum { get; }
    internal int Size { get; }
    internal uint ChannelRemap { get; }

    /// <summary>Original BC1 blocks for +X, −X, +Y, −Y, +Z, −Z respectively. Rows are in RSX sampling order.</summary>
    internal ReadOnlyMemory<byte> GetFace(int face)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(face);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 5);
        var length = _blocks.Length / 6;
        return _blocks.AsMemory(face * length, length);
    }

    internal static Ps3Bc1Cubemap? Read(uint checksum, int width, int height, int offset, int length,
        ReadOnlySpan<byte> gcm, ReadOnlySpan<byte> vram)
    {
        // gcmTexture begins with format, mip count, dimension and cubemap flag.
        // Only the measured single-level, tightly packed, local VRAM layout is handled here.
        if (gcm.Length != 24 || gcm[0] != 0x86 || gcm[1] != 1 || gcm[2] != 2 || gcm[3] != 1 ||
            width != height || !BitOperations.IsPow2(width) ||
            BinaryPrimitives.ReadUInt16BigEndian(gcm[8..]) != width ||
            BinaryPrimitives.ReadUInt16BigEndian(gcm[10..]) != height ||
            BinaryPrimitives.ReadUInt16BigEndian(gcm[12..]) != 1 || gcm[14] != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(gcm[16..]) != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(gcm[20..]) != (uint)offset)
        {
            return null;
        }

        var blocksAcross = (width + 3L) / 4;
        var faceBytes = blocksAcross * blocksAcross * 8;
        if ((offset & 127) != 0 || (faceBytes & 127) != 0 || length != faceBytes * 6 ||
            offset < 0 || offset > vram.Length - length)
        {
            return null;
        }

        // The material can outlive its package. Retain just these six faces, independently of the full TVX.
        return new(checksum, width, BinaryPrimitives.ReadUInt32BigEndian(gcm[4..]), vram.Slice(offset, length).ToArray());
    }
}
