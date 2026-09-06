using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     A Downhill Jam rider's skin: the 32x32 8bpp page its texture coordinates
///     address and the 48-colour palette the page indexes, read from the
///     cartridge's resource table.
///
///     <para><b>Where it is.</b> Downhill Jam keeps a 341-entry resource table at
///     <see cref="ResourceTable" /> — 16-byte entries <c>{u32 kind (1 raw,
///     0x12345678 compressed), u32 size, u32 rel, 0}</c> whose data sits at
///     <c>table + rel - 4</c> (resolver <c>0x08004244</c>; the table pointer is
///     copied to IWRAM <c>0x03002810</c> at init). Rider model <i>k</i> is
///     resource <c>0x10E + 2k</c> — its data is the <c>JBOG</c> record whose
///     <c>+0x38</c> is the model header the parser locates — and its skin is the
///     next resource, <c>0x10F + 2k</c>: <c>{u32 0x01234567, LZSS stream}</c>.
///     The word the model parser keys its end on is this resource's magic.</para>
///
///     <para><b>What it is.</b> The stream is the ordinary Okumura LZSS the PRE
///     archives use (<see cref="LzssDecoder" />; the cart's own ARM decoder is at
///     <c>0x08000FC0</c>) and expands to exactly <c>0x600</c> bytes: 256 BGR555
///     palette entries, of which 48 are used, then a 32x32 page of values 0..46.
///     The loader <c>0x0801AB04</c> adds the model header's marker, 128, to every
///     texel and uploads the 48 colours to BG palette 128..175; decoding skin
///     <c>0x135</c> reproduces the frame-4800 capture's page at IWRAM
///     <c>0x03005AF4</c> byte for byte. All 24 skins close to <c>0x600</c> with
///     0-3 bytes of <c>0xCD</c> pad left; byte-shuffled payloads close 0 of 24.</para>
///
///     <para><b>Two classes of skin.</b> Models 0-9 are the pros, whose palettes
///     are complete (only slot 0 is a pure key colour, the green the rasterizer
///     never draws). Models 10-23 are create-a-skater bodies sharing one skin per
///     class with nine key slots the game fills from the player's profile at
///     load; they are exported with those slots as stored, keys and all, since
///     the profile is runtime state.</para>
/// </summary>
public static class GbaDhjSkin
{
    public const int ResourceTable = 0x087395E8;
    public const int ResourceEntryBytes = 16;
    public const uint RawKind = 1;
    public const uint CompressedKind = 0x12345678;
    public const uint SkinMagic = 0x01234567;

    /// <summary>The first model's resource id; model k is this + 2k, its skin one more.</summary>
    public const int ModelResourceBase = 0x10E;

    /// <summary>The <c>JBOG</c> record a model header sits inside, and how far in.</summary>
    public const int ModelHeaderInJbog = 0x38;

    public const int SkinBytes = 0x600;
    public const int PaletteEntries = 256;
    public const int ColoursUsed = 48;
    public const int PageSize = GbaDhjModel.TexturePageSize;

    /// <summary>The green the page's index 0 carries: the key the rasterizer skips.</summary>
    public const ushort KeyColour = 0x03E0;

    private const uint RomBase = 0x08000000;
    private const int MaxResources = 1024;
    private const int MaxPadBytes = 3;

    /// <summary>One resource-table entry, its data already resolved to a ROM offset.</summary>
    public readonly record struct Resource(int Index, uint Kind, int Size, int DataOffset);

    /// <summary>
    ///     A decoded skin. <see cref="Palette" /> is the whole 256-entry block the
    ///     stream carries, but only its first <see cref="ColoursUsed" /> entries
    ///     belong to this rider: slots 48 upward are a grey ramp stepping one
    ///     level per eight entries that is <b>byte-identical in all 24 skins</b>,
    ///     and the live hardware palette holds unrelated colours where they would
    ///     land. Use <see cref="OwnedColour" /> rather than indexing directly.
    /// </summary>
    public sealed record Skin(
        int ModelIndex, int ResourceIndex, ushort[] Palette, byte[] Page, int PayloadBytes, int ConsumedBytes)
    {
        /// <summary>
        ///     The colour an index shows, or null when it falls outside the 48
        ///     colours this skin owns — the engine's flat path can form a 6-bit
        ///     index reaching 63, and those faces read a palette bank the skin
        ///     does not carry.
        /// </summary>
        public ushort? OwnedColour(int index) =>
            index >= 0 && index < ColoursUsed ? Palette[index] : null;

        /// <summary>How many of the 48 slots are pure key colours (every channel 0 or 31).</summary>
        public int KeySlotCount => Palette.Take(ColoursUsed).Count(IsPureKey);

        /// <summary>The page as RGBA, index 0 transparent.</summary>
        public byte[] ToRgba()
        {
            var rgba = new byte[PageSize * PageSize * 4];
            for (var i = 0; i < PageSize * PageSize; i++)
            {
                var index = Page[i];
                if (index == 0)
                    continue;
                var (r, g, b) = ToRgb(Palette[index]);
                rgba[i * 4] = r;
                rgba[i * 4 + 1] = g;
                rgba[i * 4 + 2] = b;
                rgba[i * 4 + 3] = 255;
            }

            return rgba;
        }
    }

    /// <summary>BGR555 to RGB888, top bits replicated into the low ones.</summary>
    public static (byte R, byte G, byte B) ToRgb(ushort colour)
    {
        var r = (colour & 0x1F) << 3;
        var g = ((colour >> 5) & 0x1F) << 3;
        var b = ((colour >> 10) & 0x1F) << 3;
        return ((byte)(r | (r >> 5)), (byte)(g | (g >> 5)), (byte)(b | (b >> 5)));
    }

    /// <summary>True for a colour whose every channel is 0 or 31: the keys the profile overwrites.</summary>
    public static bool IsPureKey(ushort colour)
    {
        var r = colour & 0x1F;
        var g = (colour >> 5) & 0x1F;
        var b = (colour >> 10) & 0x1F;
        return r is 0 or 31 && g is 0 or 31 && b is 0 or 31;
    }

    /// <summary>
    ///     The resource table, read until an entry stops being one: a kind other
    ///     than raw or compressed, or data outside the ROM.
    /// </summary>
    public static IReadOnlyList<Resource> ReadResourceTable(ReadOnlySpan<byte> rom)
    {
        var table = ResourceTable - (int)RomBase;
        var resources = new List<Resource>();
        while (resources.Count < MaxResources && table + (resources.Count + 1) * ResourceEntryBytes <= rom.Length)
        {
            var at = table + resources.Count * ResourceEntryBytes;
            var kind = ReadU32(rom, at);
            var size = (int)ReadU32(rom, at + 4);
            var rel = (int)ReadU32(rom, at + 8);
            if (kind != RawKind && kind != CompressedKind)
                break;
            var data = table + rel - 4;
            if (size <= 0 || data < 0 || data + size > rom.Length)
                break;
            resources.Add(new Resource(resources.Count, kind, size, data));
        }

        return resources;
    }

    /// <summary>
    ///     The skin paired with a model, or null when the pairing or the decode
    ///     does not close: the model's own resource must be the <c>JBOG</c> record
    ///     its header sits in, the skin must open with the magic, and the stream
    ///     must expand to exactly one palette and page consuming its payload to
    ///     within the pad.
    /// </summary>
    public static Skin? TryRead(ReadOnlySpan<byte> rom, GbaDhjModel.ModelInfo model)
    {
        var resources = ReadResourceTable(rom);
        var modelIndex = ModelResourceBase + 2 * model.Index;
        var skinIndex = modelIndex + 1;
        if (skinIndex >= resources.Count)
            return null;

        var modelResource = resources[modelIndex];
        if (modelResource.Kind != RawKind || modelResource.DataOffset != model.HeaderOffset - ModelHeaderInJbog)
            return null;

        var skinResource = resources[skinIndex];
        if (skinResource.Kind != CompressedKind || skinResource.Size <= 4
            || ReadU32(rom, skinResource.DataOffset) != SkinMagic)
        {
            return null;
        }

        var payload = rom.Slice(skinResource.DataOffset + 4, skinResource.Size - 4);
        if (!TryDecodePayload(payload, out var palette, out var page, out var consumed))
            return null;

        return new Skin(model.Index, skinIndex, palette, page, payload.Length, consumed);
    }

    /// <summary>
    ///     Expand one skin stream. It closes when the decoder consumes the payload
    ///     to within the pad while producing exactly a palette and a page, and
    ///     every page value is one of the 48 colours; a byte-shuffled payload
    ///     closes on none of the 24 shipped skins.
    /// </summary>
    public static bool TryDecodePayload(
        ReadOnlySpan<byte> payload, out ushort[] palette, out byte[] page, out int consumed)
    {
        palette = [];
        page = [];
        var bytes = LzssDecoder.Decode(payload, SkinBytes, out consumed);
        if (bytes.Length != SkinBytes || consumed < payload.Length - MaxPadBytes)
            return false;

        var colours = new ushort[PaletteEntries];
        for (var i = 0; i < PaletteEntries; i++)
            colours[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2, 2));
        var texels = bytes.AsSpan(PaletteEntries * 2, PageSize * PageSize).ToArray();
        if (texels.Any(v => v >= ColoursUsed))
            return false;

        palette = colours;
        page = texels;
        return true;
    }

    private static uint ReadU32(ReadOnlySpan<byte> rom, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(offset, 4));
}
