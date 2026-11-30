// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original Game Boy Color character-select artwork from the retail THPS3 cartridge.</summary>
internal static class GbcThps3SkaterCards
{
    private const int RosterTable = 0x7637;
    private const int RosterCount = 13;
    private const int EntryBytes = 15;
    private const int Columns = 5;
    private const int Rows = 12;
    private const int CardX = 15 * 8;
    private const int CardY = 2 * 8;
    private const int CardBytes = Columns * Rows * 16;
    private const int VramBankBytes = 8192;
    private const int PaletteIndex = 6;
    private const byte BankOnePaletteAttribute = 8 | PaletteIndex;

    internal static IReadOnlyList<GbcSkaterCards.Actor> Read(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!GbcThps3BitmapCatalog.IsSupported(rom))
        {
            return [];
        }

        var actors = new GbcSkaterCards.Actor[RosterCount];
        for (var index = 0; index < actors.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            // 01:5128 resolves the menu index. 01:5A0F uses the same row's name pointer.
            var row = rom.Slice(RosterTable + index * EntryBytes, EntryBytes);
            var nameBytes = rom.Slice(Word(row[1..]), 20);
            var end = nameBytes.IndexOf((byte)0);
            if (end <= 0)
            {
                throw new InvalidDataException("Invalid THPS3 skater selection name");
            }

            var lower = Encoding.ASCII.GetString(nameBytes[..end]).ToLowerInvariant();
            var name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(lower);
            actors[index] = new GbcSkaterCards.Actor(lower[(lower.LastIndexOf(' ') + 1)..], name, Render(rom, row, token));
        }

        return Array.AsReadOnly(actors);
    }

    private static DecodedImage Render(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> row, CancellationToken token)
    {
        // 01:5349 decompresses a BG stream at 8800 and an OBJ stream at 8000, both in VRAM bank one.
        // The menu alternates buffer destinations and palette slots 6/7 with each cursor change.
        var vram = new byte[VramBankBytes * 2];
        ReadTiles(rom, row[3..], token).CopyTo(vram.AsSpan(VramBankBytes + 0x800));
        ReadTiles(rom, row[6..], token).CopyTo(vram.AsSpan(VramBankBytes));
        var bgPalettes = ReadPalette(rom, row[9..]);
        var objPalettes = ReadPalette(rom, row[12..]);

        // 01:53FF draws sequential BG tiles at map cell (15, 2).
        var map = new byte[Columns * Rows];
        var attributes = new byte[map.Length];
        for (var cell = 0; cell < map.Length; cell++)
        {
            map[cell] = (byte)(0x80 + cell);
            attributes[cell] = BankOnePaletteAttribute;
        }
        var background = GbcGraphics.RenderTilemap(vram, map, attributes, bgPalettes, Columns, Rows,
            unsignedTileAddressing: false);

        // The render callback at 01:5447 places five 8x16 sprites per row over that same rectangle.
        var oam = new byte[160];
        for (var sprite = 0; sprite < Columns * (Rows / 2); sprite++)
        {
            var index = sprite * 4;
            oam[index] = (byte)(CardY + 16 + sprite / Columns * 16);
            oam[index + 1] = (byte)(CardX + 8 + sprite % Columns * 8);
            oam[index + 2] = (byte)(sprite * 2);
            oam[index + 3] = BankOnePaletteAttribute;
        }

        var overlay = GbcSpritePlane.Render(oam, vram, objPalettes, token);
        return GbcSkaterCards.CompositeArtwork(background, overlay, CardX, CardY, token);
    }

    private static ReadOnlySpan<byte> ReadTiles(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> pointer,
        CancellationToken token)
    {
        var address = Word(pointer[1..]);
        var source = rom.Slice(InBank(pointer[0], address), 0x8000 - address);
        var tiles = GbcThps3Compression.Decompress(source, CardBytes, token).Data;
        if (tiles.Length != CardBytes)
        {
            throw new InvalidDataException("THPS3 character-select tile upload has the wrong size");
        }

        return tiles;
    }

    private static byte[] ReadPalette(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> pointer)
    {
        var palettes = new byte[64];
        // 01:53C6 skips the first four colors before copying the four displayed RGB555 words.
        rom.Slice(InBank(pointer[0], Word(pointer[1..])) + 8, 8).CopyTo(palettes.AsSpan(PaletteIndex * 8));
        return palettes;
    }

    private static int InBank(int bank, int address) => (bank - 1) * 0x4000 + address;
    private static ushort Word(ReadOnlySpan<byte> source) => BinaryPrimitives.ReadUInt16LittleEndian(source);
}
