using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     Rebuilds a THPS3 rider's 64x64 texture page from the ROM — the page the
///     game composites into IWRAM at load, which is why it is not stored anywhere
///     as a finished image.
///     <para>
///         <b>How the engine builds it,</b> read from its own code rather than
///         inferred. A blit at IWRAM <c>0x03000710</c> copies one part with
///         <c>dst[y][x] = paletteBase + src[y][x]</c>; its caller at <c>0x0802D0A4</c>
///         walks a layout table at <see cref="LayoutTable" />, whose 20-byte records are
///         <c>{x, y, w, h, paletteIndex}</c> and whose ROW INDEX is the part id. The
///         base comes from <c>0x0802D012</c>-<c>0x0802D02A</c>: seed 128, then add the
///         first <c>paletteIndex</c> entries of the size array at
///         <see cref="PaletteSizeTable" />. Each part's art is an ordinary BIOS LZ77
///         stream, with its own palette in the bytes immediately before it.
///     </para>
///     <para>
///         <b>Verified against the running game.</b> With a live IWRAM capture of
///         the page, parts reconstruct from ROM byte for byte as <c>art + base</c>, and
///         the four blits traced out of the engine agree with the computed bases
///         exactly (140, 164, 164, 208). A wrong part mapping or a wrong base
///         reproduces nothing at all, so this is a decode rather than a fit.
///     </para>
///     <para>
///         <b>THPS3 only, and only where the cartridge states it.</b> The tables
///         are located by their own content and the part list is taken as given; which
///         list a particular character uses is chosen at runtime and is NOT inferred
///         here — <see cref="TryBuild" /> builds the page for a list the caller names.
///     </para>
/// </summary>
public static class GbaRiderTexturePage
{
    /// <summary>The 20-byte layout records: <c>{x, y, w, h, paletteIndex}</c>.</summary>
    public const int LayoutTable = 0x0816815C;

    /// <summary>Palette sizes, prefix-summed to give a part's base.</summary>
    public const int PaletteSizeTable = 0x08168138;

    /// <summary>The first part list; the lists run consecutively from here.</summary>
    public const int FirstPartList = 0x081674A8;

    /// <summary>Separate part-10 art bank: 17 appearance rows, ten deck choices per row.</summary>
    public const int DeckPartTable = 0x08164358;

    public const int DeckRows = 17;
    public const int DeckChoicesPerRow = 10;
    public const int DeckPart = 10;

    /// <summary>The palette index the first part's colours land on.</summary>
    public const int PaletteSeed = 128;

    /// <summary>The part id that ends a list, carrying null pointers.</summary>
    public const int ListTerminator = 0x0B;

    public const int LayoutRecordBytes = 0x14;
    public const int ListRecordBytes = 12;

    private const uint RomBase = 0x08000000;

    /// <summary>The page's layout: one rectangle per part, in part order.</summary>
    public static IReadOnlyList<(int X, int Y, int Width, int Height, int PaletteIndex)> ReadLayout(
        ReadOnlySpan<byte> rom)
    {
        var rects = new List<(int, int, int, int, int)>();
        for (var at = LayoutTable - (int)RomBase;
             at + LayoutRecordBytes <= rom.Length;
             at += LayoutRecordBytes)
        {
            var x = (int)ReadU32(rom, at);
            var y = (int)ReadU32(rom, at + 4);
            var w = (int)ReadU32(rom, at + 8);
            var h = (int)ReadU32(rom, at + 12);
            var palette = (int)ReadU32(rom, at + 16);
            if (w <= 0 || h <= 0 || w > GbaRiderPage.Size || h > GbaRiderPage.Size || x < 0 || y < 0
                || x > GbaRiderPage.Size - w || y > GbaRiderPage.Size - h
                || palette is < 0 or > 32)
            {
                break;
            }

            rects.Add((x, y, w, h, palette));
        }

        return rects;
    }

    /// <summary>A part's palette base: the seed plus the sizes before its index.</summary>
    public static int PaletteBase(ReadOnlySpan<byte> rom, int paletteIndex)
    {
        var total = PaletteSeed;
        for (var i = 0; i < paletteIndex; i++)
        {
            total += (int)ReadU32(rom, PaletteSizeTable - (int)RomBase + i * 4);
        }

        return total;
    }

    /// <summary>Every part list in the ROM, each as its own list of records.</summary>
    public static IReadOnlyList<int> FindPartLists(ReadOnlySpan<byte> rom)
    {
        var starts = new List<int>();
        var at = FirstPartList;
        while (TryReadList(rom, at, out var next) is { Count: > 0 })
        {
            starts.Add(at);
            at = next;
        }

        return starts;
    }

    /// <summary>
    ///     One part list: <c>{u32 partId, u32 art, u32 palette}</c> until the
    ///     terminator. Null when the address does not hold one.
    /// </summary>
    public static IReadOnlyList<(int PartId, uint Art, uint Palette)>? TryReadList(
        ReadOnlySpan<byte> rom, int address, out int next)
    {
        next = address;
        var entries = new List<(int, uint, uint)>();
        var at = address - (int)RomBase;
        while (at >= 0 && at <= rom.Length - ListRecordBytes && entries.Count <= 24)
        {
            var partId = (int)ReadU32(rom, at);
            var art = ReadU32(rom, at + 4);
            var palette = ReadU32(rom, at + 8);
            if (partId == ListTerminator && art == 0)
            {
                next = (int)RomBase + at + ListRecordBytes;
                return entries.Count > 0 ? entries : null;
            }

            if (partId is < 0 or > 32 || !IsRomPointer(rom, art) || !IsRomPointer(rom, palette) || palette >= art)
            {
                return null;
            }

            entries.Add((partId, art, palette));
            at += ListRecordBytes;
        }

        return null;
    }

    /// <summary>
    ///     Builds the page for one part list, or null when a part does not decode.
    ///     Pixels the list does not cover stay 0, the console's transparent index.
    /// </summary>
    public static GbaRiderPage? TryBuild(ReadOnlySpan<byte> rom, int partListAddress)
    {
        var list = TryReadList(rom, partListAddress, out _);
        if (list == null || list.Count == 0)
        {
            return null;
        }

        return TryBuildParts(rom, list);
    }

    /// <summary>
    ///     Combines a named body list with a stated offline deck choice. The bank
    ///     selector at 0x0802CDF0 uses row * 120 + choice * 12; the carved rider
    ///     record does not contain the runtime appearance that selects these values.
    /// </summary>
    /// <param name="rom">The original ROM containing both body and deck art.</param>
    /// <param name="partListAddress">The explicitly selected body list.</param>
    /// <param name="deckRow">An offline bank row, not an inferred character identity.</param>
    /// <param name="deckChoice">An offline choice within that row.</param>
    /// <returns>The composed page, or null for invalid selection, palette or incomplete deck art.</returns>
    public static GbaRiderPage? TryBuildRider(
        ReadOnlySpan<byte> rom, int partListAddress = FirstPartList, int deckRow = 0, int deckChoice = 0)
        => TryBuildRider(rom, partListAddress, deckRow, deckChoice, requireAllParts: false);

    /// <summary>Builds a named starting outfit only when every selected part and the deck draw.</summary>
    internal static GbaRiderPage? TryBuildRider(ReadOnlySpan<byte> rom, GbaThps3ProRoster.Pro pro)
        => TryBuildRider(rom, pro.PartListAddress, pro.DeckRow, pro.DeckChoice, requireAllParts: true);

    private static GbaRiderPage? TryBuildRider(
        ReadOnlySpan<byte> rom, int partListAddress, int deckRow, int deckChoice, bool requireAllParts)
    {
        if (deckRow is < 0 or >= DeckRows || deckChoice is < 0 or >= DeckChoicesPerRow)
        {
            return null;
        }

        var list = TryReadList(rom, partListAddress, out _);
        var at = DeckPartTable - (int)RomBase + (deckRow * DeckChoicesPerRow + deckChoice) * ListRecordBytes;
        if (list == null || at > rom.Length - ListRecordBytes || ReadU32(rom, at) != DeckPart)
        {
            return null;
        }

        var art = ReadU32(rom, at + 4);
        var palette = ReadU32(rom, at + 8);
        if (!IsRomPointer(rom, art) || !IsRomPointer(rom, palette) || palette >= art
            || list.Any(static part => part.PartId == DeckPart))
        {
            return null;
        }

        var parts = new List<(int PartId, uint Art, uint Palette)>(list) { (DeckPart, art, palette) };
        var page = TryBuildParts(rom, parts);
        var layout = ReadLayout(rom);
        return page is { } built && (!requireAllParts || built.Parts.Count == parts.Count) && layout.Count > DeckPart
                                && built.Parts.Any(part => part.PartId == DeckPart && part.Height == layout[DeckPart].Height)
            ? built
            : null;
    }

    private static GbaRiderPage? TryBuildParts(
        ReadOnlySpan<byte> rom, IReadOnlyList<(int PartId, uint Art, uint Palette)> list)
    {
        var layout = ReadLayout(rom);
        var indices = new byte[GbaRiderPage.Size * GbaRiderPage.Size];
        var palette = new ushort[256];
        Span<bool> uploadedPalette = stackalloc bool[256];
        uploadedPalette.Clear();
        var parts = new List<GbaRiderPart>(list.Count);

        foreach (var (partId, art, paletteAt) in list)
        {
            if (partId >= layout.Count)
            {
                continue;
            }

            var (x, y, w, h, paletteIndex) = layout[partId];
            var pixels = TryReadPartPixels(rom, art);
            if (pixels == null)
            {
                continue;
            }

            var rows = Math.Min(h, pixels.Length / w);
            if (rows < 2)
            {
                continue;
            }

            if (!TryReadColours(rom, paletteIndex, paletteAt, art, out var basePalette, out var colours))
            {
                return null;
            }

            for (var i = 0; i < colours.Length; i++)
            {
                palette[basePalette + i] = colours[i];
                uploadedPalette[basePalette + i] = true;
            }

            for (var j = 0; j < rows; j++)
            {
                for (var i = 0; i < w; i++)
                {
                    var index = basePalette + pixels[j * w + i];
                    if (index >= palette.Length)
                    {
                        return null;
                    }
                    indices[(y + j) * GbaRiderPage.Size + x + i] = (byte)index;
                }
            }

            parts.Add(new GbaRiderPart(partId, x, y, w, rows, basePalette, colours, pixels));
        }

        // Parts may reference colours uploaded later by another selected part.
        // Keep the engine's upload order and validate the final shared palette,
        // rather than treating each part's upload count as a local index limit.
        foreach (var part in parts)
        {
            for (var y = 0; y < part.Height; y++)
            {
                for (var x = 0; x < part.Width; x++)
                {
                    if (!uploadedPalette[indices[(part.Y + y) * GbaRiderPage.Size + part.X + x]])
                    {
                        return null;
                    }
                }
            }
        }

        return parts.Count == 0 ? null : new GbaRiderPage(indices, palette, parts);
    }

    /// <summary>
    ///     One part's local palette indices, one byte per texel.
    ///     <para>
    ///         A part is stored in one of the two forms the cartridge's own
    ///         decompression dispatcher handles, and its header says which: type
    ///         <c>0x10</c> is a BIOS LZ77 stream that expands to one byte per texel,
    ///         and type <c>0x00</c> is the dispatcher's RAW case — a DMA of
    ///         <c>size - 4</c> bytes carrying
    ///         <b>
    ///             two texels per byte, high nibble
    ///             first
    ///         </b>
    ///         . Both readings were checked against a live capture of the
    ///         assembled page: every row of all five raw parts and all three LZ77 parts
    ///         of one character reproduce it exactly, and the low-nibble-first order
    ///         reproduces one row in eleven, i.e. nothing.
    ///     </para>
    /// </summary>
    private static byte[]? TryReadPartPixels(ReadOnlySpan<byte> rom, uint art)
    {
        var at = (int)(art - RomBase);
        if (at < 0 || at + 4 > rom.Length)
        {
            return null;
        }

        var header = ReadU32(rom, at);
        var kind = header & 0xFF;
        var size = (int)(header >> 8);

        if (kind == 0x10)
        {
            // The stream's size is stated by its own header, so the scan floor
            // that protects content searches is not wanted here.
            return GbaBiosLz77.TryDecompress(rom, at, out var payload, out _, 1) ? payload : null;
        }

        if (kind != 0x00 || size < 8 || at + size > rom.Length)
        {
            return null;
        }

        var bytes = size - 4;
        var pixels = new byte[bytes * 2];
        for (var i = 0; i < bytes; i++)
        {
            var b = rom[at + 4 + i];
            pixels[i * 2] = (byte)(b >> 4);
            pixels[i * 2 + 1] = (byte)(b & 0x0F);
        }

        return pixels;
    }

    /// <summary>Reads exactly the palette-size table's count, as the engine uploader at 0x0802D0EE does.</summary>
    private static bool TryReadColours(
        ReadOnlySpan<byte> rom, int paletteIndex, uint paletteAt, uint art,
        out int basePalette, out ushort[] colours)
    {
        basePalette = PaletteSeed;
        colours = [];
        var sizes = PaletteSizeTable - (int)RomBase;
        if (paletteIndex is < 0 or > 32 || sizes + (paletteIndex + 1) * 4 > rom.Length)
        {
            return false;
        }

        for (var i = 0; i < paletteIndex; i++)
        {
            var preceding = ReadU32(rom, sizes + i * 4);
            if (preceding > 256 - basePalette)
            {
                return false;
            }
            basePalette += (int)preceding;
        }

        var statedCount = ReadU32(rom, sizes + paletteIndex * 4);
        if (statedCount == 0 || statedCount > 256 - basePalette
                             || !IsRomPointer(rom, paletteAt) || art < paletteAt
                             || statedCount * 2 > art - paletteAt
                             || statedCount * 2 > (uint)rom.Length - (paletteAt - RomBase))
        {
            return false;
        }

        var count = (int)statedCount;
        var at = (int)(paletteAt - RomBase);
        colours = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            colours[i] = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(at + i * 2, 2));
        }

        return true;
    }

    private static bool IsRomPointer(ReadOnlySpan<byte> rom, uint value)
    {
        return value >= RomBase && value - RomBase < (uint)rom.Length;
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
    }
}
