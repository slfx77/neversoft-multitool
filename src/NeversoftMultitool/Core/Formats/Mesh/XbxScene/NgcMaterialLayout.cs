// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The material directory and pass layout preceding a GX scene's vertex pools.</summary>
internal sealed record NgcMaterialLayout(int PoolStart, int MaterialStart, bool[] Textured, bool IsWii)
{
    private const int SceneHeaderSize = 64;
    private const int BlendRecordSize = 8;
    private const int GameCubeTextureRecordSize = 24;
    private const int WiiTextureRecordSize = 40;
    internal const int MaterialRecordSize = 32;
    private const int GameCubePassSize = 32;
    private const int WiiPassSize = 44;

    internal int PassSize => IsWii ? WiiPassSize : GameCubePassSize;

    internal static NgcMaterialLayout Read(ReadOnlySpan<byte> source, int blendCount, int materialCount,
        int colorWibbleCount, int uvWibbleCount, int passCount, uint poolBytes)
    {
        if (TryReadWii(source, blendCount, materialCount, colorWibbleCount, uvWibbleCount, passCount, poolBytes)
            is { } wii)
        {
            return wii;
        }

        var directoryEnd = DirectoryEnd(blendCount, materialCount, GameCubeTextureRecordSize);
        if (directoryEnd > source.Length)
        {
            throw Overrun("tables", SceneHeaderSize, directoryEnd - SceneHeaderSize, source.Length);
        }
        var poolStart = PoolStartAfterDirectory(source, blendCount, materialCount, GameCubeTextureRecordSize, directoryEnd);
        if (poolStart > source.Length)
        {
            throw Overrun("data", directoryEnd, poolStart - directoryEnd, source.Length);
        }
        return Create(source, blendCount, materialCount, (int)poolStart, (int)poolStart, wii: false);
    }

    private static NgcMaterialLayout? TryReadWii(ReadOnlySpan<byte> source, int blendCount, int materialCount,
        int colorWibbleCount, int uvWibbleCount, int passCount, uint poolBytes)
    {
        if (materialCount == 0 || passCount == 0)
        {
            return null;
        }
        var directoryEnd = DirectoryEnd(blendCount, materialCount, WiiTextureRecordSize);
        if (directoryEnd > source.Length)
        {
            return null;
        }
        var textureStart = SceneHeaderSize + blendCount * BlendRecordSize;
        var lastRecordEnd = textureStart + materialCount * WiiTextureRecordSize;
        if (source[lastRecordEnd..directoryEnd].ContainsAnyExcept((byte)0))
        {
            return null;
        }
        for (var i = 0; i < materialCount; i++)
        {
            var start = textureStart + i * WiiTextureRecordSize;
            var entry = source.Slice(start, WiiTextureRecordSize);
            // This Wii profile adds eight unused signed patch slots to the earlier directory record.
            if (entry[GameCubeTextureRecordSize..].ContainsAnyExcept((byte)0xFF) ||
                BinaryPrimitives.ReadUInt32BigEndian(entry) % 32 != 0 ||
                BinaryPrimitives.ReadUInt32BigEndian(entry[4..]) != 0)
            {
                return null;
            }
        }

        var poolStart = PoolStartAfterDirectory(source, blendCount, materialCount, WiiTextureRecordSize, directoryEnd);
        var poolEnd = poolStart + poolBytes;
        if (poolStart > source.Length || poolEnd - source.Length >= 32 ||
            !TryFindWiiMaterials(source, (int)poolStart, (int)Math.Min(poolEnd, source.Length),
                colorWibbleCount, materialCount, uvWibbleCount, passCount, out var materialStart))
        {
            return null;
        }
        return Create(source, blendCount, materialCount, (int)poolStart, materialStart, wii: true);
    }

    private static bool TryFindWiiMaterials(ReadOnlySpan<byte> source, int start, int end, int colorWibbleCount,
        int materialCount, int uvWibbleCount, int passCount, out int materialStart)
    {
        materialStart = 0;
        for (var i = 0; i < colorWibbleCount; i++)
        {
            if (end - start < 8)
            {
                return false;
            }
            var frames = BinaryPrimitives.ReadUInt32BigEndian(source[start..]);
            var size = 8L + frames * 8L;
            if (size > end - start)
            {
                return false;
            }
            start += (int)size;
        }

        if (!TrySkipWiiColorBlocks(source, ref start, end))
        {
            return false;
        }
        var passStart = start + (long)(materialCount + uvWibbleCount) * MaterialRecordSize;
        if (passStart + (long)passCount * WiiPassSize > end)
        {
            return false;
        }
        for (var i = 0; i < materialCount; i++)
        {
            var header = source[(start + i * MaterialRecordSize)..];
            var firstPass = BinaryPrimitives.ReadUInt16BigEndian(header[12..]);
            if (firstPass + header[4] > passCount || !float.IsFinite(BinaryPrimitives.ReadSingleBigEndian(header[8..])))
            {
                return false;
            }
        }
        for (var i = 0; i < passCount; i++)
        {
            var tail = source[((int)passStart + i * WiiPassSize + GameCubePassSize)..];
            // The word between these two sentinels varies in original Wii terrain passes.
            if (BinaryPrimitives.ReadUInt64BigEndian(tail) != ulong.MaxValue ||
                BinaryPrimitives.ReadUInt16BigEndian(tail[10..]) != ushort.MaxValue)
            {
                return false;
            }
        }
        materialStart = start;
        return true;
    }

    private static bool TrySkipWiiColorBlocks(ReadOnlySpan<byte> source, ref int start, int end)
    {
        // The Wii extension declares the additional 16-byte-header blocks and their total key count.
        var blocks = BinaryPrimitives.ReadUInt16BigEndian(source[0x20..]);
        var keys = (int)BinaryPrimitives.ReadUInt16BigEndian(source[0x22..]);
        for (var i = 0; i < blocks; i++)
        {
            const int headerBytes = 16;
            if (end - start < headerBytes)
            {
                return false;
            }
            var header = source[start..];
            var frames = BinaryPrimitives.ReadUInt32BigEndian(header);
            var bytes = headerBytes + frames * 8L;
            if (frames > keys || bytes > end - start ||
                BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != ushort.MaxValue ||
                BinaryPrimitives.ReadUInt32BigEndian(header[12..]) != 0)
            {
                return false;
            }
            start += (int)bytes;
            keys -= (int)frames;
        }
        return keys == 0;
    }

    private static int DirectoryEnd(int blendCount, int materialCount, int textureSize)
    {
        var size = blendCount * BlendRecordSize + materialCount * textureSize;
        return SceneHeaderSize + ((size + 31) & ~31);
    }

    private static long PoolStartAfterDirectory(ReadOnlySpan<byte> source, int blendCount, int materialCount,
        int textureSize, int directoryEnd)
    {
        long offset = directoryEnd;
        for (var i = 0; i < blendCount; i++)
        {
            offset += BinaryPrimitives.ReadUInt32BigEndian(source[(SceneHeaderSize + i * BlendRecordSize)..]);
        }
        int textureStart = SceneHeaderSize + blendCount * BlendRecordSize;
        for (var i = 0; i < materialCount; i++)
        {
            offset += BinaryPrimitives.ReadUInt32BigEndian(source[(textureStart + i * textureSize)..]);
        }
        return offset;
    }

    private static NgcMaterialLayout Create(ReadOnlySpan<byte> source, int blendCount, int materialCount, int poolStart,
        int materialStart, bool wii)
    {
        var textureStart = SceneHeaderSize + blendCount * BlendRecordSize;
        var textureSize = wii ? WiiTextureRecordSize : GameCubeTextureRecordSize;
        var textured = new bool[materialCount];
        for (var i = 0; i < materialCount; i++)
        {
            // The first signed patch slot identifies the primary texture address in either layout.
            textured[i] = BinaryPrimitives.ReadInt16BigEndian(source[(textureStart + i * textureSize + 8)..]) >= 0;
        }
        return new(poolStart, materialStart, textured, wii);
    }

    private static InvalidDataException Overrun(string part, int offset, long count, int end) =>
        new($"NGC scene material display-list {part} overruns its containing region at 0x{offset:X} " +
            $"(need {count} bytes, end 0x{end:X})");
}
