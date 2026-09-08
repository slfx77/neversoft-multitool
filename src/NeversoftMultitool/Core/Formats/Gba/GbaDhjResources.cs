using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     Downhill Jam's resource table — the cartridge's only content directory.
///     <para>
///         Visual Impact's engine has no filename table; every asset is fetched
///         by number through the resolver at ROM <c>0x08004244</c>, which indexes a
///         341-entry table at <see cref="TableAddress" /> of 16-byte records
///         <c>{u32 kind, u32 size, u32 rel, 0}</c>. <c>rel</c> is relative to the
///         table itself, biased by four: the data sits at
///         <c>table + rel - 4</c>. Two kinds ship — <see cref="RawKind" /> stores the
///         bytes directly and <see cref="CompressedKind" /> stores
///         <c>{u32 0x01234567, LZSS stream}</c>, the same Okumura codec the PRE
///         archives use (the cart's own ARM decoder is at <c>0x08000FC0</c>).
///     </para>
///     <para>
///         Nothing states a compressed resource's expanded size — the fourth
///         record word is zero in all 341 entries — so a stream is decoded until its
///         own stored payload is exhausted, and every consumer checks the result
///         against a shape it can verify. Reading past the payload silently walks
///         into the neighbouring resource.
///     </para>
/// </summary>
public static class GbaDhjResources
{
    public const int TableAddress = 0x087395E8;
    public const int EntryBytes = 16;

    /// <summary>Stored verbatim.</summary>
    public const uint RawKind = 1;

    /// <summary>Stored as <see cref="CompressedMagic" /> then an LZSS stream.</summary>
    public const uint CompressedKind = 0x12345678;

    public const uint CompressedMagic = 0x01234567;

    private const uint RomBase = 0x08000000;
    private const int MaxEntries = 1024;

    /// <summary>
    ///     The table, walked until an entry stops being one: a kind that is
    ///     neither of the two, or data that does not lie inside the ROM.
    /// </summary>
    public static IReadOnlyList<Resource> Read(ReadOnlySpan<byte> rom)
    {
        var table = TableAddress - (int)RomBase;
        if (table < 0 || table >= rom.Length)
        {
            return [];
        }

        var resources = new List<Resource>();
        while (resources.Count < MaxEntries
               && table + (resources.Count + 1) * EntryBytes <= rom.Length)
        {
            var at = table + resources.Count * EntryBytes;
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(at, 4));
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(at + 4, 4));
            var relative = (int)BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(at + 8, 4));
            if (kind != RawKind && kind != CompressedKind)
            {
                break;
            }

            var data = table + relative - 4;
            if (size <= 0 || data < 0 || data + size > rom.Length)
            {
                break;
            }

            resources.Add(new Resource(resources.Count, kind, size, data));
        }

        return resources;
    }

    /// <summary>
    ///     A resource's bytes: the stored span for a raw entry, or the expansion
    ///     of a compressed one. Null when a compressed entry does not carry the
    ///     magic, since nothing else identifies the payload as a stream.
    /// </summary>
    public static byte[]? TryExpand(ReadOnlySpan<byte> rom, Resource resource)
    {
        if (resource.DataOffset < 0 || resource.DataOffset + resource.Size > rom.Length)
        {
            return null;
        }

        var stored = rom.Slice(resource.DataOffset, resource.Size);
        if (!resource.IsCompressed)
        {
            return stored.ToArray();
        }

        if (stored.Length <= 4
            || BinaryPrimitives.ReadUInt32LittleEndian(stored[..4]) != CompressedMagic)
        {
            return null;
        }

        return LzssDecoder.DecodeToEnd(stored[4..]);
    }

    /// <summary>One table entry, its data already resolved to a ROM offset.</summary>
    public readonly record struct Resource(int Index, uint Kind, int Size, int DataOffset)
    {
        public bool IsCompressed => Kind == CompressedKind;
    }
}
