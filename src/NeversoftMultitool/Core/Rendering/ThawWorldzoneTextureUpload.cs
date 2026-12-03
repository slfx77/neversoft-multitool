// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GsDump;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Packs the original texture levels into a little-endian GPU upload record.</summary>
internal static class ThawWorldzoneTextureUpload
{
    private const int MaxMipmaps = 7;
    private const int LevelCountBytes = sizeof(uint);
    private const int LevelHeaderBytes = 4 * sizeof(uint);
    private const int TexelBytes = 4;
    private const int CopyChunkBytes = 256 * 1024;

    internal static byte[] Pack(GsTexture texture, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(texture);
        token.ThrowIfCancellationRequested();

        var levelCount = 1 + Math.Min(MaxMipmaps, texture.Mipmaps.Count);
        var headerSize = LevelCountBytes + levelCount * LevelHeaderBytes;
        Span<int> storedTexels = stackalloc int[levelCount];
        long totalSize = headerSize;
        for (var index = 0; index < levelCount; index++)
        {
            var level = Level(texture, index);
            if (level.Width <= 0 || level.Height <= 0)
            {
                throw new InvalidDataException($"WorldZone texture level {index} must have positive dimensions.");
            }

            var pixelCount = (long)level.Width * level.Height;
            if (pixelCount > uint.MaxValue)
            {
                throw new InvalidDataException($"WorldZone texture level {index} exceeds the shader's texel index range.");
            }

            storedTexels[index] = (int)Math.Min(pixelCount, level.Rgba.Length / TexelBytes);
            totalSize += (long)storedTexels[index] * TexelBytes;
        }

        if (totalSize > Array.MaxLength)
        {
            throw new InvalidDataException("WorldZone texture exceeds the upload record size limit.");
        }

        token.ThrowIfCancellationRequested();
        var packed = new byte[(int)totalSize];
        BinaryPrimitives.WriteUInt32LittleEndian(packed, (uint)levelCount);
        var payloadOffset = headerSize;
        for (var index = 0; index < levelCount; index++)
        {
            var level = Level(texture, index);
            var header = packed.AsSpan(LevelCountBytes + index * LevelHeaderBytes, LevelHeaderBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)level.Width);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)level.Height);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)storedTexels[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)payloadOffset);

            var payloadSize = storedTexels[index] * TexelBytes;
            CopyTexels(level.Rgba, packed.AsSpan(payloadOffset, payloadSize), token);
            payloadOffset += payloadSize;
        }

        token.ThrowIfCancellationRequested();
        return packed;
    }

    private static GsTexture Level(GsTexture texture, int index)
    {
        return index == 0 ? texture : texture.Mipmaps[index - 1];
    }

    private static void CopyTexels(byte[] source, Span<byte> destination, CancellationToken token)
    {
        for (var offset = 0; offset < destination.Length;)
        {
            token.ThrowIfCancellationRequested();
            var length = Math.Min(CopyChunkBytes, destination.Length - offset);
            source.AsSpan(offset, length).CopyTo(destination.Slice(offset, length));
            offset += length;
        }
    }
}
