using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     Rebuilds a THPS4 rider's 64x64 texture page from the ROM — the page the
///     game composites into IWRAM at load, which is why no finished image exists
///     anywhere in the cartridge.
///     <para>
///         <b>How the engine builds it,</b> read from its own code. The page is
///         assembled by the walker at <c>0x0803D20C</c>, which visits nine outfit
///         <b>slots</b>: slot <i>n</i>'s option array is pointer <i>n</i> of the table at
///         <see cref="SlotTable" />, an option is a 36-byte record
///         <c>{id, parts*, decals*, ...}</c> whose array ends on a first word of
///         <c>0xFFFFFFFF</c>, and both lists are 12-byte entries
///         <c>
///             {u8 partId, 3, u32 art,
///             u32 palette}
///         </c>
///         ending on part id 7. A <b>part</b> (list at <c>+4</c>) goes
///         through <c>0x0803DA6C</c>: seed 160, add the first <c>partId</c> entries of the
///         size array at <see cref="PaletteSizeTable" /> (ids 0 and 6 short-circuit to
///         the seed), decompress the art into a 4,096-byte scratch, then the writer at
///         <c>0x080045A4</c> copies every NON-ZERO source byte as <c>src + (base - 1)</c>
///         — <c>subs r2, r4, #1</c> immediately before the call — so texel 1 lands on
///         <c>base</c> and index 0 is a hole rather than a colour; <c>0x08027100</c> then
///         DMAs <c>size</c> BGR555 words from <c>palette + 2</c> into OBJ palette
///         entries <c>base..</c>. A <b>decal</b> (list at <c>+8</c>) goes through
///         <c>0x0803DA34</c> instead: the same copy with a fixed add of 3, or
///         <c>0xCF</c> for part 11, and no palette upload at all.
///     </para>
///     <para>
///         <b>What the data says back.</b> Every reachable art stream — 368
///         distinct across the option lists and the deck table — is a BIOS RLE stream
///         (<see cref="GbaBiosRle" />) expanding to exactly 4,096 bytes: each part is a
///         whole transparent-keyed page, not a rectangle. The size array reads
///         <c>24, 8, 16, 16, 8, 24, 72</c>; parts 0-5 therefore tile palette entries
///         160-255 <i>exactly</i>, and no stream's texel exceeds its part's size
///         (186 of 186; a label-shuffle control holds for ~130), with the part-wide
///         maximum equal to the size for every part — the closure that ties the size
///         array to the art. The palette block in front of each art is
///         <c>{u16 0x7C1F, one colour per texel value used, pad to 4}</c> with the art
///         immediately after; the upload copies <c>size</c> words from two bytes in
///         regardless, so a stream using fewer colours has a few unreferenced entries
///         filled from its own RLE header, exactly as the console does.
///     </para>
///     <para>
///         <b>Whose page.</b> A pro skater's page is exactly one slot-8 option
///         plus one deck entry: the roster keeps pro <i>k</i>'s outfit byte at
///         <c>2k</c> (its alternate outfit is <c>2k + 1</c>), so
///         <c>2k</c> is the faithful default and
///         <see cref="TryBuildRider" /> builds it. Named rows use the original deck
///         selected by <see cref="GbaThps4ProRoster" />. Slots 0-7 are read only for the custom
///         skater. The decal parts 8-10 index OBJ entries 4-7, which every level
///         uploads as one block from the palette at <see cref="LevelPaletteTable" /> —
///         black and three greys — and part 11 indexes 208-211, inside part 3's own
///         window; both are painted with those colours.
///     </para>
/// </summary>
public static class GbaThps4RiderTexturePage
{
    /// <summary>Nine pointers, one per outfit slot, to that slot's option array.</summary>
    public const int SlotTable = 0x080C5568;

    public const int SlotCount = 9;

    /// <summary>The slot whose options are complete outfits (parts 0-4).</summary>
    public const int OutfitSlot = 8;

    /// <summary>Palette sizes per part, prefix-summed onto the seed for a base.</summary>
    public const int PaletteSizeTable = 0x080C8334;

    public const int PaletteSizeCount = 7;

    /// <summary>The OBJ palette entry part 0's first colour lands on.</summary>
    public const int PaletteSeed = 160;

    /// <summary>Deck-art entries, every one part 5.</summary>
    public const int DeckPartTable = 0x080C55A4;

    public const int DeckPart = 5;

    /// <summary>The fixed add the decal path uses for parts 8-10.</summary>
    public const int DecalBase = 3;

    /// <summary>The decal path's other fixed add, for part 11.</summary>
    public const int LogoBase = 0xCF;

    public const int LogoPart = 11;

    /// <summary>
    ///     Per-level 60-byte records whose word at <c>+0x30</c> points at the 160-entry
    ///     OBJ palette block the level loader uploads at entry 0 (every level names the
    ///     same block, <c>0x082EAE80</c>), where the decal entries 4-7 live.
    /// </summary>
    public const int LevelPaletteTable = 0x080B0D98;

    // Each native level palette record occupies 60 bytes.
    public const int LevelPalettePointerField = 0x30;
    public const int DecalPaletteEntries = 4;

    public const int OptionRecordBytes = 36;
    public const int PartEntryBytes = 12;
    public const int ListTerminator = 7;

    /// <summary>The page's size in texels along each edge.</summary>
    public const int PageSize = GbaRiderPage.Size;

    private const uint RomBase = 0x08000000;
    private const uint OptionArrayEnd = 0xFFFFFFFF;
    private const int PageBytes = PageSize * PageSize;
    private const int MaxListLength = 32;
    private const int MaxOptions = 128;

    /// <summary>The seven palette sizes, in part order.</summary>
    public static IReadOnlyList<int> PaletteSizes(ReadOnlySpan<byte> rom)
    {
        var sizes = new int[PaletteSizeCount];
        for (var i = 0; i < PaletteSizeCount; i++)
        {
            sizes[i] = (int)ReadU32(rom, PaletteSizeTable - (int)RomBase + i * 4);
        }

        return sizes;
    }

    /// <summary>
    ///     The OBJ palette entry a part's texel 1 lands on: the seed plus the sizes
    ///     before it, with ids 0 and 6 short-circuited to the seed as the engine does.
    /// </summary>
    public static int PaletteBase(ReadOnlySpan<byte> rom, int partId)
    {
        if (partId is 0 or 6)
        {
            return PaletteSeed;
        }

        var total = PaletteSeed;
        var sizes = PaletteSizes(rom);
        for (var i = 0; i < partId && i < sizes.Count; i++)
        {
            total += sizes[i];
        }

        return total;
    }

    /// <summary>How many options a slot's array holds before its terminator.</summary>
    public static int OptionCount(ReadOnlySpan<byte> rom, int slot)
    {
        var array = SlotArray(rom, slot);
        if (array < 0)
        {
            return 0;
        }

        var count = 0;
        while (count < MaxOptions && array + (count + 1) * OptionRecordBytes <= rom.Length
                                  && ReadU32(rom, array + count * OptionRecordBytes) != OptionArrayEnd)
        {
            count++;
        }

        return count;
    }

    /// <summary>One slot's option, or null when the slot or index is not there.</summary>
    public static OutfitOption? ReadOption(ReadOnlySpan<byte> rom, int slot, int index)
    {
        var array = SlotArray(rom, slot);
        if (array < 0 || index < 0 || index >= OptionCount(rom, slot))
        {
            return null;
        }

        var record = array + index * OptionRecordBytes;
        var parts = ReadList(rom, ReadU32(rom, record + 4));
        var decals = ReadList(rom, ReadU32(rom, record + 8));
        return parts == null || decals == null ? null : new OutfitOption(slot, index, parts, decals);
    }

    /// <summary>A deck-art entry (part 5) from its own table, or null past the end.</summary>
    public static PartEntry? ReadDeckEntry(ReadOnlySpan<byte> rom, int index)
    {
        var at = DeckPartTable - (int)RomBase + index * PartEntryBytes;
        if (index < 0 || at + PartEntryBytes > rom.Length)
        {
            return null;
        }

        var entry = new PartEntry((int)ReadU32(rom, at), ReadU32(rom, at + 4), ReadU32(rom, at + 8));
        return entry.PartId == DeckPart && IsRomPointer(rom, entry.Art) && IsRomPointer(rom, entry.Palette)
            ? entry
            : null;
    }

    /// <summary>How many consecutive deck-art entries the table holds.</summary>
    public static int DeckEntryCount(ReadOnlySpan<byte> rom)
    {
        var count = 0;
        while (ReadDeckEntry(rom, count) != null)
        {
            count++;
        }

        return count;
    }

    /// <summary>
    ///     The rider's page for one outfit and one deck: slot 8's option
    ///     <paramref name="outfit" /> plus deck entry <paramref name="deck" />. Both
    ///     indices are stated choices — the cartridge decides them at run time.
    /// </summary>
    public static GbaRiderPage? TryBuildRider(ReadOnlySpan<byte> rom, int outfit = 0, int deck = 0)
    {
        var option = ReadOption(rom, OutfitSlot, outfit);
        if (option == null)
        {
            return null;
        }

        var parts = new List<PartEntry>(option.Value.Parts);
        if (ReadDeckEntry(rom, deck) is { } deckEntry)
        {
            parts.Add(deckEntry);
        }

        return TryBuild(rom, parts, option.Value.Decals);
    }

    internal static GbaRiderPage? TryBuildPro(ReadOnlySpan<byte> rom, GbaThps4ProRoster.Pro pro)
    {
        if (ReadOption(rom, OutfitSlot, pro.OutfitIndex) is not { Parts.Count: > 0 } outfit ||
            ReadDeckEntry(rom, pro.DeckIndex) is not { } deck) return null;

        var sizes = PaletteSizes(rom);
        var parts = new List<PartEntry>(outfit.Parts) { deck };
        var uploaded = new bool[256];
        uploaded[0] = true;
        foreach (var part in parts)
        {
            if ((uint)part.PartId >= sizes.Count) return null;
            var first = PaletteBase(rom, part.PartId);
            var count = sizes[part.PartId];
            if ((uint)first >= 256 || count <= 0 || count > 256 - first ||
                (long)part.Palette - RomBase + 2L + 2L * count > rom.Length) return null;
            Array.Fill(uploaded, true, first, count);
        }
        if (outfit.Decals.Any(d => d.PartId is < 8 or > LogoPart)) return null;
        if (outfit.Decals.Any(d => d.PartId != LogoPart))
        {
            if (ReadDecalColours(rom) is not { Length: DecalPaletteEntries }) return null;
            Array.Fill(uploaded, true, DecalBase + 1, DecalPaletteEntries);
        }
        if (TryBuild(rom, parts, outfit.Decals) is not { } page ||
            page.Parts.Count != parts.Count + outfit.Decals.Count) return null;
        return page.Indices.All(index => uploaded[index]) ? page : null;
    }

    /// <summary>
    ///     OBJ palette entries 4-7 as the level loader uploads them: the first
    ///     level's palette block, or null when the table does not read as one.
    /// </summary>
    public static ushort[]? ReadDecalColours(ReadOnlySpan<byte> rom)
    {
        var at = LevelPaletteTable - (int)RomBase + LevelPalettePointerField;
        if (at + 4 > rom.Length)
        {
            return null;
        }

        var pointer = ReadU32(rom, at);
        if (!IsRomPointer(rom, pointer) || pointer - RomBase + (DecalBase + 1 + DecalPaletteEntries) * 2 > rom.Length)
        {
            return null;
        }

        var block = (int)(pointer - RomBase);
        var colours = new ushort[DecalPaletteEntries];
        for (var i = 0; i < DecalPaletteEntries; i++)
        {
            colours[i] = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(block + (DecalBase + 1 + i) * 2, 2));
        }

        return colours;
    }

    /// <summary>
    ///     Composites parts and decals in list order, the way the walker does.
    ///     Pixels no part paints stay 0, the console's transparent index; decal
    ///     texels land on the entries the level palette and part 3 provide.
    /// </summary>
    public static GbaRiderPage? TryBuild(
        ReadOnlySpan<byte> rom, IEnumerable<PartEntry> parts, IEnumerable<PartEntry> decals)
    {
        var indices = new byte[PageBytes];
        var palette = new ushort[256];
        var painted = new List<GbaRiderPart>();
        var sizes = PaletteSizes(rom);

        foreach (var entry in parts)
        {
            if (entry.PartId < 0 || entry.PartId >= sizes.Count)
            {
                continue;
            }

            var pixels = TryReadPartPixels(rom, entry.Art);
            if (pixels == null)
            {
                continue;
            }

            var basePalette = PaletteBase(rom, entry.PartId);
            var size = sizes[entry.PartId];
            var colours = ReadColours(rom, entry.Palette, size);
            for (var i = 0; i < colours.Length && basePalette + i < palette.Length; i++)
            {
                palette[basePalette + i] = colours[i];
            }

            // The writer's rule: a non-zero source byte becomes src + (base - 1).
            for (var i = 0; i < PageBytes; i++)
            {
                if (pixels[i] != 0)
                {
                    indices[i] = (byte)(pixels[i] + basePalette - 1);
                }
            }

            painted.Add(new GbaRiderPart(entry.PartId, 0, 0, PageSize, PageSize, basePalette, colours, pixels));
        }

        var decalColours = ReadDecalColours(rom);
        if (decalColours != null)
        {
            decalColours.CopyTo(palette, DecalBase + 1);
        }

        foreach (var entry in decals)
        {
            var pixels = TryReadPartPixels(rom, entry.Art);
            if (pixels == null)
            {
                continue;
            }

            var add = entry.PartId == LogoPart ? LogoBase : DecalBase;
            for (var i = 0; i < PageBytes; i++)
            {
                if (pixels[i] != 0)
                {
                    indices[i] = (byte)(pixels[i] + add);
                }
            }

            var colours = entry.PartId == LogoPart
                ? palette.AsSpan(add + 1, DecalPaletteEntries).ToArray()
                : decalColours ?? [];
            painted.Add(new GbaRiderPart(entry.PartId, 0, 0, PageSize, PageSize, add + 1, colours, pixels));
        }

        return painted.Count == 0 ? null : new GbaRiderPage(indices, palette, painted);
    }

    /// <summary>
    ///     A part's local texel indices, one byte each with 0 the hole: the BIOS
    ///     RLE stream at <paramref name="art" />, accepted only when it expands to
    ///     exactly one page.
    /// </summary>
    public static byte[]? TryReadPartPixels(ReadOnlySpan<byte> rom, uint art)
    {
        if (!IsRomPointer(rom, art))
        {
            return null;
        }

        return GbaBiosRle.TryDecompress(rom, (int)(art - RomBase), out var payload, out _, PageBytes)
               && payload.Length == PageBytes
            ? payload
            : null;
    }

    /// <summary>One list of part entries, read until the terminator id.</summary>
    public static IReadOnlyList<PartEntry>? ReadList(ReadOnlySpan<byte> rom, uint address)
    {
        if (address == 0)
        {
            return [];
        }

        if (!IsRomPointer(rom, address))
        {
            return null;
        }

        var entries = new List<PartEntry>();
        var at = (int)(address - RomBase);
        while (at + PartEntryBytes <= rom.Length && entries.Count < MaxListLength)
        {
            int partId = rom[at];
            if (partId == ListTerminator)
            {
                return entries;
            }

            var art = ReadU32(rom, at + 4);
            var paletteAt = ReadU32(rom, at + 8);
            if (!IsRomPointer(rom, art) || !IsRomPointer(rom, paletteAt))
            {
                return null;
            }

            entries.Add(new PartEntry(partId, art, paletteAt));
            at += PartEntryBytes;
        }

        return null;
    }

    private static int SlotArray(ReadOnlySpan<byte> rom, int slot)
    {
        if (slot < 0 || slot >= SlotCount)
        {
            return -1;
        }

        var pointer = ReadU32(rom, SlotTable - (int)RomBase + slot * 4);
        return IsRomPointer(rom, pointer) ? (int)(pointer - RomBase) : -1;
    }

    // The block is {u16 lead, size x BGR555, u16 trail}; the engine uploads from
    // the lead's far side, exactly `size` entries, whatever the block's own length.
    private static ushort[] ReadColours(ReadOnlySpan<byte> rom, uint paletteAt, int size)
    {
        var at = (int)(paletteAt - RomBase) + 2;
        var count = Math.Clamp(Math.Min(size, (rom.Length - at) / 2), 0, 256);
        var colours = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            colours[i] = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(at + i * 2, 2));
        }

        return colours;
    }

    private static bool IsRomPointer(ReadOnlySpan<byte> rom, uint value)
    {
        return value >= RomBase && value - RomBase + 4 <= (uint)rom.Length;
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
    }

    /// <summary>One list entry: the part it paints and where its art and colours are.</summary>
    public readonly record struct PartEntry(int PartId, uint Art, uint Palette);

    /// <summary>One option of one slot: the parts it paints and the decals it lays over them.</summary>
    public readonly record struct OutfitOption(
        int Slot,
        int Index,
        IReadOnlyList<PartEntry> Parts,
        IReadOnlyList<PartEntry> Decals);
}
