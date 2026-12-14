// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One texture of a version-4 texture section.</summary>
/// <param name="Header">Offset of the texture's 20-byte header within the section.</param>
/// <param name="Width">The width in texels.</param>
/// <param name="Height">The height in texels.</param>
/// <param name="PaletteSize">16 for a 4-bit texture, 256 for an 8-bit one.</param>
/// <param name="PaletteId">The id of the palette the texture draws with.</param>
/// <param name="HashIndex">The texture's index in the section's texture-hash table.</param>
internal readonly record struct PsxV4Texture(int Header, int Width, int Height, int PaletteSize, uint PaletteId, int HashIndex)
{
    internal const int HeaderSize = 20;

    internal bool IsEightBit => PaletteSize == 256;
}

/// <summary>
///     The texture section that ends a PlayStation version-4 model, held as bytes so textures and palettes can be
///     replaced in place and the section written at another file offset.
/// </summary>
/// <remarks>
///     Layout, from the texture-hash table to the end of the file: u32 count and that many texture hashes; u32
///     count of 4-bit palettes, each {u32 id, 16 u16 colours}; u32 count of 8-bit palettes, each {u32 id, 256 u16
///     colours}; u32 count and that many absolute file offsets of textures; then the textures, each {u32, u32
///     palette size, u32 palette id, u32 hash index, u16 width, u16 height} followed by its texels (one byte per
///     texel for an 8-bit texture). The texture offsets are the only absolute offsets in the section.
/// </remarks>
internal sealed class PsxV4TextureSection
{
    private const int SmallPaletteSize = 16;
    private const int LargePaletteSize = 256;
    private readonly byte[] _bytes;
    private readonly int _pointerTable;
    private readonly Dictionary<uint, (int Offset, int Count)> _palettes;

    private PsxV4TextureSection(byte[] bytes, int pointerTable, uint[] hashes, PsxV4Texture[] textures,
        Dictionary<uint, (int Offset, int Count)> palettes)
    {
        _bytes = bytes;
        _pointerTable = pointerTable;
        Hashes = hashes;
        Textures = textures;
        _palettes = palettes;
    }

    internal IReadOnlyList<uint> Hashes { get; }

    internal IReadOnlyList<PsxV4Texture> Textures { get; }

    internal int Length => _bytes.Length;

    /// <summary>Reads the section that starts at <paramref name="offset" /> and runs to the end of the file.</summary>
    /// <exception cref="InvalidDataException">A count, table or texture runs past the file.</exception>
    internal static PsxV4TextureSection Read(ReadOnlySpan<byte> file, int offset)
    {
        var bytes = file[offset..].ToArray();
        var cursor = 0;
        var hashes = new uint[Count(bytes, ref cursor, 4)];
        for (var i = 0; i < hashes.Length; i++)
        {
            hashes[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor + (i * 4)));
        }

        cursor += hashes.Length * 4;
        var palettes = new Dictionary<uint, (int Offset, int Count)>();
        foreach (var size in (ReadOnlySpan<int>)[SmallPaletteSize, LargePaletteSize])
        {
            var stride = 4 + (size * 2);
            var count = Count(bytes, ref cursor, stride);
            for (var i = 0; i < count; i++, cursor += stride)
            {
                if (!palettes.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor)), (cursor + 4, size)))
                {
                    throw new InvalidDataException("Two palettes of the texture section share an id.");
                }
            }
        }

        var pointerTable = cursor;
        var textures = new PsxV4Texture[Count(bytes, ref cursor, 4)];
        for (var i = 0; i < textures.Length; i++)
        {
            var header = (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pointerTable + 4 + (i * 4))) - offset;
            if (header < cursor + (textures.Length * 4L) || header > bytes.Length - PsxV4Texture.HeaderSize)
            {
                throw new InvalidDataException($"Texture {i} of the texture section is outside the file.");
            }

            var at = bytes.AsSpan((int)header);
            var paletteSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(at[4..]);
            var texture = new PsxV4Texture((int)header, BinaryPrimitives.ReadUInt16LittleEndian(at[16..]),
                BinaryPrimitives.ReadUInt16LittleEndian(at[18..]), paletteSize, BinaryPrimitives.ReadUInt32LittleEndian(at[8..]),
                (int)BinaryPrimitives.ReadUInt32LittleEndian(at[12..]));
            if (texture.IsEightBit && texture.Width * texture.Height > bytes.Length - header - PsxV4Texture.HeaderSize)
            {
                throw new InvalidDataException($"The texels of texture {i} run past the file.");
            }

            textures[i] = texture;
        }

        return new PsxV4TextureSection(bytes, pointerTable, hashes, textures, palettes);
    }

    /// <summary>The texture drawn for <paramref name="hash" />, or null when the section has none.</summary>
    internal PsxV4Texture? FindByHash(uint hash)
    {
        for (var index = 0; index < Hashes.Count; index++)
        {
            if (Hashes[index] != hash)
            {
                continue;
            }

            foreach (var texture in Textures)
            {
                if (texture.HashIndex == index)
                {
                    return texture;
                }
            }
        }

        return null;
    }

    /// <summary>The texels of an 8-bit texture, row by row from the top.</summary>
    internal Span<byte> Texels(PsxV4Texture texture)
    {
        if (!texture.IsEightBit)
        {
            throw new InvalidOperationException("Only 8-bit textures expose one texel per byte.");
        }

        return _bytes.AsSpan(texture.Header + PsxV4Texture.HeaderSize, texture.Width * texture.Height);
    }

    /// <summary>The colours of the palette a texture draws with, or an empty span when the section lacks it.</summary>
    internal Span<ushort> Palette(PsxV4Texture texture)
    {
        if (!_palettes.TryGetValue(texture.PaletteId, out var palette) || palette.Count != texture.PaletteSize)
        {
            return [];
        }

        return MemoryMarshal.Cast<byte, ushort>(
            _bytes.AsSpan(palette.Offset, palette.Count * 2));
    }

    internal PsxV4TextureSection Clone() =>
        new((byte[])_bytes.Clone(), _pointerTable, [.. Hashes], [.. Textures], _palettes);

    /// <summary>Writes the section for a file in which it starts at <paramref name="origin" />.</summary>
    internal void WriteTo(Span<byte> destination, int origin)
    {
        _bytes.CopyTo(destination);
        var table = destination[(_pointerTable + 4)..];
        for (var index = 0; index < Textures.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(table[(index * 4)..], (uint)(origin + Textures[index].Header));
        }
    }

    private static int Count(byte[] bytes, ref int cursor, int stride)
    {
        if (cursor > bytes.Length - 4)
        {
            throw new InvalidDataException("A count of the texture section is outside the file.");
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(cursor));
        cursor += 4;
        if (count > (uint)((bytes.Length - cursor) / stride))
        {
            throw new InvalidDataException("A table of the texture section runs past the file.");
        }

        return (int)count;
    }
}
