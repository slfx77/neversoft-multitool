using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     Rebuilds the rider texture page of the three <c>S3D</c> version-11 carts —
///     THUG, THUG2 and American Sk8land — from the ROM, the way each cartridge
///     composites it into IWRAM at load.
///     <para>
///         <b>The mechanism is THPS4's</b> (<see cref="GbaThps4RiderTexturePage" />):
///         the same skip-zero page writer, whose eight-group instruction shape occurs
///         exactly once in each of these carts and never in THPS2, THPS3 or Downhill
///         Jam. Its live copy is inlined into an <i>apply</i> routine (THUG
///         <c>0x08024F7C</c>, THUG2 <c>0x08033D3C</c>, Sk8land <c>0x0802E2CC</c>) that
///         allocates 4,096 bytes, decompresses a part's art through the cart's own
///         dispatcher, and stores <c>src + base - 1</c> for every non-zero source byte;
///         a standalone twin of the writer next to it is dead code nothing reaches.
///         The <i>compose</i> caller walks a job of 12-byte entries
///         <c>
///             {u32 partId, u32
///             art, u32 palette}
///         </c>
///         and takes each part's base from an explicit
///         <b>base table</b> that is the 160-seeded prefix sum of a <b>size table</b> —
///         precomputed where THPS4 sums at run time — and the palette routine copies
///         <c>size[part]</c> BGR555 words from <c>palette + 2</c>. Every reachable
///         art stream is a BIOS RLE stream expanding to exactly one page.
///     </para>
///     <para>
///         <b>The outfit grammar</b>: a slot table of pointers to option
///         arrays of 32-byte records <c>{parts*, decals*, flags, 0xFFFFFFFF, ...}</c>
///         that end on a record whose fourth word is <c>0xFFFFFFFE</c>; part lists
///         end on part id 10. The pro roster resolves pro <i>k</i> to one option of
///         the pro slot plus deck entry <i>k</i> (part 5) appended last, so
///         <see cref="TryBuildRider" /> takes a pro index. Each cart's tables are
///         named by a <see cref="CartProfile" /> selected on the cartridge's game code
///         and accepted only when its bases really are the prefix sums of its sizes
///         and its slot table is all ROM pointers. All 35 retail pro options have
///         empty decal lists. Options with a separate decal program remain unsupported.
///     </para>
/// </summary>
public static class GbaS3DRiderTexturePage
{
    /// <summary>The OBJ palette entry part 0's first colour lands on.</summary>
    public const int PaletteSeed = 160;

    public const int SizeCount = 6;
    public const int BaseCount = 10;
    public const int OptionRecordBytes = 32;
    public const int PartEntryBytes = 12;
    public const int ListTerminator = 10;
    public const int DeckPart = 5;
    public const int PageSize = GbaRiderPage.Size;

    private const uint RomBase = 0x08000000;
    private const int GameCodeOffset = 0xAC;
    private const uint ArrayEndWord3 = 0xFFFFFFFE;
    private const int PageBytes = PageSize * PageSize;
    private const int MaxListLength = 40;
    private const int MaxOptions = 128;

    public static readonly CartProfile Thug =
        new("BTOE", 0x0805D1C4, 0x0805D1EC, 0x0805F368, 10, 9, 0x0805F390, 28);

    public static readonly CartProfile Thug2 =
        new("B2TE", 0x08072BF4, 0x08072C1C, 0x08073DE8, 9, 8, 0x08073E0C, 10);

    public static readonly CartProfile Sk8land =
        new("BH9E", 0x0806AF3C, 0x0806AF64, 0x0806D674, 10, 9, 0x0806D69C, 8);

    public static readonly IReadOnlyList<CartProfile> Profiles = [Thug, Thug2, Sk8land];

    /// <summary>
    ///     The profile this ROM is, or null: the game code must match and the
    ///     profile's own arithmetic must close on this image.
    /// </summary>
    public static CartProfile? Locate(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < GameCodeOffset + 4)
        {
            return null;
        }

        var code = Encoding.ASCII.GetString(rom.Slice(GameCodeOffset, 4));
        foreach (var profile in Profiles)
        {
            if (profile.GameCode == code && ClosureHolds(rom, profile))
            {
                return profile;
            }
        }

        return null;
    }

    /// <summary>
    ///     The profile's guard: bases 0-5 are the seed-160 prefix sums of the sizes,
    ///     the sizes fill the palette to entry 256, and every slot is a ROM pointer.
    /// </summary>
    public static bool ClosureHolds(ReadOnlySpan<byte> rom, CartProfile profile)
    {
        var end = Math.Max(profile.SizeTable + SizeCount * 4, profile.BaseTable + BaseCount * 4) - (int)RomBase;
        if (end > rom.Length || profile.SlotTable - (int)RomBase + profile.SlotCount * 4 > rom.Length)
        {
            return false;
        }

        var sizes = Sizes(rom, profile);
        var bases = Bases(rom, profile);
        var running = PaletteSeed;
        for (var i = 0; i < SizeCount; i++)
        {
            if (bases[i] != running || sizes[i] <= 0)
            {
                return false;
            }

            running += sizes[i];
        }

        if (running != 256)
        {
            return false;
        }

        for (var slot = 0; slot < profile.SlotCount; slot++)
        {
            if (!IsRomPointer(rom, ReadU32(rom, profile.SlotTable - (int)RomBase + slot * 4)))
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<int> Sizes(ReadOnlySpan<byte> rom, CartProfile profile)
    {
        var sizes = new int[SizeCount];
        for (var i = 0; i < SizeCount; i++)
        {
            sizes[i] = (int)ReadU32(rom, profile.SizeTable - (int)RomBase + i * 4);
        }

        return sizes;
    }

    public static IReadOnlyList<int> Bases(ReadOnlySpan<byte> rom, CartProfile profile)
    {
        var bases = new int[BaseCount];
        for (var i = 0; i < BaseCount; i++)
        {
            bases[i] = (int)ReadU32(rom, profile.BaseTable - (int)RomBase + i * 4);
        }

        return bases;
    }

    /// <summary>How many options a slot's array holds before its terminator.</summary>
    public static int OptionCount(ReadOnlySpan<byte> rom, CartProfile profile, int slot)
    {
        var array = SlotArray(rom, profile, slot);
        if (array < 0)
        {
            return 0;
        }

        var count = 0;
        while (count < MaxOptions && array + (count + 1) * OptionRecordBytes <= rom.Length
                                  && ReadU32(rom, array + count * OptionRecordBytes + 12) != ArrayEndWord3)
        {
            count++;
        }

        return count;
    }

    /// <summary>One slot's option, or null when the slot or index is not there.</summary>
    public static OutfitOption? ReadOption(ReadOnlySpan<byte> rom, CartProfile profile, int slot, int index)
    {
        var array = SlotArray(rom, profile, slot);
        if (array < 0 || index < 0 || index >= OptionCount(rom, profile, slot))
        {
            return null;
        }

        var record = array + index * OptionRecordBytes;
        var parts = ReadList(rom, ReadU32(rom, record));
        var decals = ReadList(rom, ReadU32(rom, record + 4));
        return parts == null || decals == null ? null : new OutfitOption(slot, index, parts, decals)
        {
            FaceGroupMask = ReadU32(rom, record + 8)
        };
    }

    /// <summary>
    ///     A pro's deck entry, or null past the table or where the entry is not a
    ///     ROM part-5 stream (THUG's entry 17 is the custom deck in EWRAM).
    /// </summary>
    public static PartEntry? ReadDeckEntry(ReadOnlySpan<byte> rom, CartProfile profile, int index)
    {
        if (index < 0 || index >= profile.DeckCount)
        {
            return null;
        }

        var at = profile.DeckTable - (int)RomBase + index * PartEntryBytes;
        if (at + PartEntryBytes > rom.Length)
        {
            return null;
        }

        var entry = new PartEntry((int)ReadU32(rom, at), ReadU32(rom, at + 4), ReadU32(rom, at + 8));
        return entry.PartId == DeckPart && IsRomPointer(rom, entry.Art) && IsRomPointer(rom, entry.Palette)
            ? entry
            : null;
    }

    /// <summary>
    ///     Pro <paramref name="pro" />'s page: the pro slot's option of that index
    ///     with the pro's own deck appended, as the roster resolves it. The index
    ///     is a stated choice; the first pro is the default.
    /// </summary>
    public static GbaRiderPage? TryBuildRider(ReadOnlySpan<byte> rom, int pro = 0)
    {
        var profile = Locate(rom);
        if (profile == null)
        {
            return null;
        }

        var option = ReadOption(rom, profile, profile.ProSlot, pro);
        if (option is not { } outfit || outfit.Parts.Count == 0 || outfit.Decals.Count != 0 ||
            ReadDeckEntry(rom, profile, pro) is not { } deck)
        {
            return null;
        }

        var parts = new List<PartEntry>(outfit.Parts) { deck };
        if (TryBuild(rom, profile, parts) is not { } page || page.Parts.Count != parts.Count)
        {
            return null;
        }

        // Sampling uses the resulting shared OBJ palette. On Sk8land a body texel can
        // cross its own part's colour window into one uploaded by another outfit part.
        var sizes = Sizes(rom, profile);
        var uploaded = new bool[256];
        uploaded[0] = true; // Transparent.
        foreach (var part in page.Parts)
        {
            if (part.Colours.Count != sizes[part.PartId]) return null;
            Array.Fill(uploaded, true, part.PaletteBase, part.Colours.Count);
        }
        return page.Indices.All(index => uploaded[index]) ? page : null;
    }

    /// <summary>
    ///     Composites entries in job order — later entries overwrite — with the
    ///     writer's rule <c>src + base - 1</c> and the palette routine's
    ///     <c>size</c>-word upload. Entries whose part has no size, or whose art is
    ///     not a whole-page RLE stream in ROM, are skipped.
    /// </summary>
    public static GbaRiderPage? TryBuild(ReadOnlySpan<byte> rom, CartProfile profile, IEnumerable<PartEntry> entries)
    {
        var sizes = Sizes(rom, profile);
        var bases = Bases(rom, profile);
        var indices = new byte[PageBytes];
        var palette = new ushort[256];
        var painted = new List<GbaRiderPart>();

        foreach (var entry in entries)
        {
            if (entry.PartId < 0 || entry.PartId >= SizeCount || sizes[entry.PartId] <= 0)
            {
                continue;
            }

            var pixels = TryReadPartPixels(rom, entry.Art);
            if (pixels == null)
            {
                continue;
            }

            var basePalette = bases[entry.PartId];
            var colours = ReadColours(rom, entry.Palette, sizes[entry.PartId]);
            for (var i = 0; i < colours.Length && basePalette + i < palette.Length; i++)
            {
                palette[basePalette + i] = colours[i];
            }

            for (var i = 0; i < PageBytes; i++)
            {
                if (pixels[i] != 0)
                {
                    indices[i] = (byte)(pixels[i] + basePalette - 1);
                }
            }

            painted.Add(new GbaRiderPart(entry.PartId, 0, 0, PageSize, PageSize, basePalette, colours, pixels));
        }

        return painted.Count == 0 ? null : new GbaRiderPage(indices, palette, painted);
    }

    /// <summary>A part's local texel indices: the whole-page RLE stream at <paramref name="art" />.</summary>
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

    /// <summary>One list of part entries, read until the terminator id; empty for a null pointer.</summary>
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
            var partId = (int)ReadU32(rom, at);
            if (partId == ListTerminator)
            {
                return entries;
            }

            if (partId < 0 || partId > ListTerminator)
            {
                return null;
            }

            entries.Add(new PartEntry(partId, ReadU32(rom, at + 4), ReadU32(rom, at + 8)));
            at += PartEntryBytes;
        }

        return null;
    }

    private static int SlotArray(ReadOnlySpan<byte> rom, CartProfile profile, int slot)
    {
        if (slot < 0 || slot >= profile.SlotCount)
        {
            return -1;
        }

        var pointer = ReadU32(rom, profile.SlotTable - (int)RomBase + slot * 4);
        return IsRomPointer(rom, pointer) ? (int)(pointer - RomBase) : -1;
    }

    // {u16 0x7C1F, colours..., pad}; the routine copies exactly `size` words from
    // two bytes in, whatever the block's own length.
    private static ushort[] ReadColours(ReadOnlySpan<byte> rom, uint paletteAt, int size)
    {
        if (!IsRomPointer(rom, paletteAt))
        {
            return [];
        }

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

    /// <summary>Where one cartridge keeps its page tables.</summary>
    /// <param name="GameCode">The four-character code at ROM <c>0xAC</c>.</param>
    /// <param name="SizeTable">Six u32 palette sizes, parts 0-5.</param>
    /// <param name="BaseTable">Ten u32 palette bases; the first six are the prefix sums.</param>
    /// <param name="SlotTable">Pointers to the option arrays.</param>
    /// <param name="SlotCount">How many slot pointers.</param>
    /// <param name="ProSlot">The slot whose options are the pro skaters' outfits.</param>
    /// <param name="DeckTable">Part-5 entries, one per pro, in list grammar.</param>
    /// <param name="DeckCount">How many deck entries are pros'.</param>
    public sealed record CartProfile(
        string GameCode,
        int SizeTable,
        int BaseTable,
        int SlotTable,
        int SlotCount,
        int ProSlot,
        int DeckTable,
        int DeckCount);

    /// <summary>One list entry: the part it paints and where its art and colours are.</summary>
    public readonly record struct PartEntry(int PartId, uint Art, uint Palette);

    /// <summary>One option of one slot.</summary>
    public readonly record struct OutfitOption(
        int Slot,
        int Index,
        IReadOnlyList<PartEntry> Parts,
        IReadOnlyList<PartEntry> Decals)
    {
        /// <summary>Face groups enabled when this option is included in the outfit.</summary>
        public uint FaceGroupMask { get; init; }
    }
}
