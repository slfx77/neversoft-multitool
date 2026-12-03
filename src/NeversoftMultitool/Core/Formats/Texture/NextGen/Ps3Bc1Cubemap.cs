// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Texture.NextGen;

/// <summary>The base levels of a packed RSX BC1 cube in its original face and row order.</summary>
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
        if (gcm.Length != 24 || gcm[0] != 0x86 || gcm[1] is not (1 or 5) || gcm[2] != 2 || gcm[3] != 1 ||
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
        if ((offset & 127) != 0 || (faceBytes & 127) != 0 ||
            offset < 0 || length <= 0 || offset > vram.Length || length > vram.Length - offset)
        {
            return null;
        }
        var payload = vram.Slice(offset, length);
        var faces = gcm[1] == 1 && length == faceBytes * 6
            ? payload.ToArray()
            : gcm[1] == 5 && width == 64 ? ReadFiveMipFaces(payload) : null;
        return faces is null ? null : new(checksum, width, BinaryPrimitives.ReadUInt32BigEndian(gcm[4..]), faces);
    }

    private static byte[]? ReadFiveMipFaces(ReadOnlySpan<byte> payload)
    {
        const int baseBytes = 0x800;
        const int allMipBytes = 0xAA8;
        const int faceStride = 0xB00;
        const int facesEnd = 6 * faceStride;
        // Project 8's 64² reflection image has five tightly packed mip levels
        // in each 128-byte-aligned face and its own final allocation padding.
        if (payload.Length != 0x42C0 || payload[facesEnd..].ContainsAnyExcept((byte)0xEF))
        {
            return null;
        }
        for (var face = 0; face < 6; face++)
        {
            var padding = payload.Slice(face * faceStride + allMipBytes, faceStride - allMipBytes);
            for (var byteIndex = 0; byteIndex < padding.Length; byteIndex += 2)
            {
                if (BinaryPrimitives.ReadUInt16BigEndian(padding[byteIndex..]) != 0xCEFA)
                {
                    return null;
                }
            }
        }
        var faces = new byte[6 * baseBytes];
        for (var face = 0; face < 6; face++)
        {
            payload.Slice(face * faceStride, baseBytes).CopyTo(faces.AsSpan(face * baseBytes, baseBytes));
        }
        return faces;
    }
}
