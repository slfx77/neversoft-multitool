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
    private const int AuxiliaryPatchCount = 2;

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
        var textureDataStart = TextureDisplayListStart(source, blendCount, directoryEnd);
        if (textureDataStart > source.Length)
        {
            return null;
        }
        var poolStart = (int)textureDataStart;
        var hasAuxiliaryTextures = false;
        for (var i = 0; i < materialCount; i++)
        {
            var start = textureStart + i * WiiTextureRecordSize;
            var entry = source.Slice(start, WiiTextureRecordSize);
            var size = BinaryPrimitives.ReadUInt32BigEndian(entry);
            var unusedSlotsStart = GameCubeTextureRecordSize + AuxiliaryPatchCount * sizeof(short);
            if (size % 32 != 0 || size > source.Length - poolStart ||
                BinaryPrimitives.ReadUInt32BigEndian(entry[4..]) != 0 ||
                entry[unusedSlotsStart..].ContainsAnyExcept((byte)0xFF))
            {
                return null;
            }
            for (var slot = 0; slot < AuxiliaryPatchCount; slot++)
            {
                var patch = ReadAuxiliaryPatch(entry, slot);
                if (patch == -1)
                {
                    continue;
                }
                if (!IsAuxiliaryTexturePatch(source.Slice(poolStart, (int)size), patch))
                {
                    return null;
                }
                hasAuxiliaryTextures = true;
            }
            poolStart += (int)size;
        }

        var poolEnd = (long)poolStart + poolBytes;
        if (poolEnd - source.Length >= 32 ||
            !TryFindWiiMaterials(source, poolStart, (int)Math.Min(poolEnd, source.Length),
                colorWibbleCount, materialCount, uvWibbleCount, passCount, textureStart, hasAuxiliaryTextures,
                out var materialStart))
        {
            return null;
        }
        return Create(source, blendCount, materialCount, poolStart, materialStart, wii: true);
    }

    private static short ReadAuxiliaryPatch(ReadOnlySpan<byte> entry, int slot) =>
        BinaryPrimitives.ReadInt16BigEndian(entry[(GameCubeTextureRecordSize + slot * sizeof(short))..]);

    private static bool IsAuxiliaryTexturePatch(ReadOnlySpan<byte> displayList, int offset)
    {
        // The patch points at six texture BP writes (mode 0/1, image 0–3), then matching S/T scale writes.
        const int commandSize = 5;
        if (offset < 0 || displayList.Length - offset < 8 * commandSize)
        {
            return false;
        }
        var commands = displayList[offset..];
        var firstRegister = commands[1];
        if ((firstRegister & 0xFC) is not (0x80 or 0xA0))
        {
            return false;
        }
        for (var i = 0; i < 6; i++)
        {
            if (commands[i * commandSize] != 0x61 || commands[i * commandSize + 1] != firstRegister + i * 4)
            {
                return false;
            }
        }
        var scaleS = commands[6 * commandSize + 1];
        return commands[6 * commandSize] == 0x61 && commands[7 * commandSize] == 0x61 &&
               (scaleS & 0xF1) == 0x30 && commands[7 * commandSize + 1] == scaleS + 1;
    }

    private static bool TryFindWiiMaterials(ReadOnlySpan<byte> source, int start, int end, int colorWibbleCount,
        int materialCount, int uvWibbleCount, int passCount, int textureStart, bool hasAuxiliaryTextures,
        out int materialStart)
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
        if (!HasWiiPassDirectory(source, start, (int)passStart, materialCount, passCount, textureStart, hasAuxiliaryTextures))
        {
            return false;
        }
        materialStart = start;
        return true;
    }

    private static bool HasWiiPassDirectory(ReadOnlySpan<byte> source, int materialStart, int passStart,
        int materialCount, int passCount, int textureStart, bool hasAuxiliaryTextures)
    {
        if (hasAuxiliaryTextures)
        {
            return HasWiiAuxiliaryPassDirectory(source, materialStart, passStart, materialCount, passCount, textureStart);
        }
        for (var i = 0; i < passCount; i++)
        {
            var tail = source[(passStart + i * WiiPassSize + GameCubePassSize)..];
            // The word between these two sentinels varies in original Wii terrain passes.
            if (BinaryPrimitives.ReadUInt64BigEndian(tail) != ulong.MaxValue ||
                BinaryPrimitives.ReadUInt16BigEndian(tail[10..]) != ushort.MaxValue)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasWiiAuxiliaryPassDirectory(ReadOnlySpan<byte> source, int materialStart, int passStart,
        int materialCount, int passCount, int textureStart)
    {
        var nextPass = 0;
        for (var i = 0; i < materialCount; i++)
        {
            var header = source[(materialStart + i * MaterialRecordSize)..];
            var count = header[4];
            if (BinaryPrimitives.ReadUInt16BigEndian(header[12..]) != nextPass ||
                BinaryPrimitives.ReadUInt16BigEndian(header[14..]) != i)
            {
                return false;
            }
            var entry = source[(textureStart + i * WiiTextureRecordSize)..];
            for (var slot = count; slot < AuxiliaryPatchCount; slot++)
            {
                if (ReadAuxiliaryPatch(entry, slot) != -1)
                {
                    return false;
                }
            }
            var hasPatch = ReadAuxiliaryPatch(entry, 0) != -1 || ReadAuxiliaryPatch(entry, 1) != -1;
            for (var pass = 0; pass < count; pass++)
            {
                var tail = source[(passStart + (nextPass + pass) * WiiPassSize + GameCubePassSize)..];
                var hasTexture = BinaryPrimitives.ReadUInt32BigEndian(tail[4..]) != uint.MaxValue;
                var selector = BinaryPrimitives.ReadUInt16BigEndian(tail[10..]);
                var hasPassPatch = pass < AuxiliaryPatchCount && ReadAuxiliaryPatch(entry, pass) != -1;
                // The auxiliary texture index has one matching patch per pass. A sibling may share selector 1.
                if (BinaryPrimitives.ReadUInt32BigEndian(tail) != uint.MaxValue || hasTexture != hasPassPatch ||
                    !(selector == ushort.MaxValue && !hasTexture || selector == 1 && hasPatch ||
                      selector == 0x0102 && hasTexture))
                {
                    return false;
                }
            }
            nextPass += count;
        }
        return nextPass == passCount;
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
        var offset = TextureDisplayListStart(source, blendCount, directoryEnd);
        int textureStart = SceneHeaderSize + blendCount * BlendRecordSize;
        for (var i = 0; i < materialCount; i++)
        {
            offset += BinaryPrimitives.ReadUInt32BigEndian(source[(textureStart + i * textureSize)..]);
        }
        return offset;
    }

    private static long TextureDisplayListStart(ReadOnlySpan<byte> source, int blendCount, int directoryEnd)
    {
        long offset = directoryEnd;
        for (var i = 0; i < blendCount; i++)
        {
            offset += BinaryPrimitives.ReadUInt32BigEndian(source[(SceneHeaderSize + i * BlendRecordSize)..]);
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
