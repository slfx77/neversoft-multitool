// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>The original full-body character-select cards composed from THPS2's background and OBJ layers.</summary>
internal static class GbcThps2SkaterCards
{
    private const int Count = 13;
    private const int Columns = 7, Rows = 14;
    private const int CardX = 96, CardY = 24;
    internal sealed record Actor(string Id, string Name, DecodedImage Image);

    internal static IReadOnlyList<Actor> Read(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource { Entry.Size: not 2097152 } ||
            source.FileSystemPath is { } path && new FileInfo(path).Length != 2097152)
            return [];
        return Read(source.ReadBytes(), token);
    }

    internal static IReadOnlyList<Actor> Read(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!GbcThps2ScreenCatalog.IsSupported(rom)) return [];
        var actors = new Actor[Count];
        for (var index = 0; index < actors.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            // 06:7399 selects a fixed fifteen-character field through 06:42EC using the same C273 as the picture.
            var nameOffset = InBank(6, Word(rom, 0x182EC + index * 2));
            var sourceName = Encoding.ASCII.GetString(rom.Slice(nameOffset, 15)).TrimEnd(' ');
            var lower = sourceName.ToLowerInvariant();
            var name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(lower);
            actors[index] = new Actor(lower[(lower.LastIndexOf(' ') + 1)..], name, Render(rom, index, token));
        }
        return Array.AsReadOnly(actors);
    }

    private static DecodedImage Render(ReadOnlySpan<byte> rom, int index, CancellationToken token)
    {
        var vram = new byte[16384];
        // 06:47D0 selects a 0x620-byte raw character picture uploaded to 8800, bank zero.
        var descriptor = 0x189AC + index * 3;
        var tiles = InBank(rom[descriptor], Word(rom, descriptor + 1));
        rom.Slice(tiles, Rows * Columns * 16).CopyTo(vram.AsSpan(0x800));
        // 03:4000 writes sequential signed tile numbers starting at 80; 03:4017 adds six to each original attribute.
        var attributeOffset = InBank(3, Word(rom, 0xC03F + index * 2));
        var map = new byte[Rows * Columns];
        var attributes = new byte[map.Length];
        for (var cell = 0; cell < map.Length; cell++)
        {
            map[cell] = (byte)(0x80 + cell);
            attributes[cell] = (byte)(6 + rom[attributeOffset + cell]);
        }
        // 06:4873 calls 23E3 with B=6/C=2. Each actor owns two BG and two OBJ palettes.
        var bgPalettes = new byte[64];
        var objPalettes = new byte[64];
        rom.Slice(InBank(4, 0x533C) + index * 16, 16).CopyTo(bgPalettes.AsSpan(6 * 8));
        rom.Slice(InBank(4, 0x540C) + index * 16, 16).CopyTo(objPalettes.AsSpan(2 * 8));
        var body = GbcGraphics.RenderTilemap(vram, map, attributes, bgPalettes, Columns, Rows,
            unsignedTileAddressing: false);

        // 06:4813 decompresses selected slot C273+4; transfer 94 then installs the result in OBJ bank one at 8000.
        var compressed = 0x1F4B6 + (index + 4) * 4;
        var requested = rom[compressed] * 16;
        var address = Word(rom, compressed + 2);
        var encoded = rom.Slice(InBank(rom[compressed + 1], address), 0x8000 - address);
        var decoded = GbcThps2Compression.Decompress(encoded, requested, token);
        decoded.Data.AsSpan(0, requested).CopyTo(vram.AsSpan(8192));

        // Map-28 script creates type 8 at OAM X=104/Y=40. 06:4888 sets the frame offset to C273.
        var setup = InBank(3, Word(rom, 0xCAEC + 8 * 2));
        var kind = rom[setup] & 31;
        var frameTable = InBank(8, Word(rom, 0x201C7 + kind * 2));
        var template = InBank(8, Word(rom, frameTable + (rom[setup + 3] + index) * 2));
        var oam = new byte[160];
        var count = rom[template];
        for (var piece = 0; piece < count; piece++)
        {
            var p = template + 1 + piece * 5;
            var y = CardY + 16 + (sbyte)rom[p];
            var x = CardX + 8 + (sbyte)rom[p + 1];
            if ((uint)x >= 168 || (uint)y >= 160) continue;
            var dst = oam.AsSpan(piece * 4);
            dst[0] = (byte)y;
            dst[1] = (byte)x;
            dst[2] = (byte)(rom[p + 2] + rom[setup + 6]);
            dst[3] = (byte)(((rom[p + 3] ^ (rom[setup + 1] & 0xF0)) | rom[p + 4]) + rom[setup + 2]);
        }
        var overlay = GbcSpritePlane.Render(oam, vram, objPalettes, token);
        var pixels = body.Pixels.ToArray();
        for (var y = 0; y < body.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = overlay.Pixels.Span.Slice(((y + CardY) * overlay.Width + CardX) * 4, body.Width * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                if (row[x + 3] != 0) row.Slice(x, 4).CopyTo(pixels.AsSpan(y * body.Width * 4 + x, 4));
            }
        }
        return new DecodedImage(body.Width, body.Height, pixels);
    }

    private static int InBank(int bank, int address) => (bank - 1) * 0x4000 + address;
    private static ushort Word(ReadOnlySpan<byte> rom, int at) => BinaryPrimitives.ReadUInt16LittleEndian(rom[at..]);
}
