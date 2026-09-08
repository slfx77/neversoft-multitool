using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Source-bound CGB bitmap descriptors selected by THPS3's 0D08 loader.
///     Nine 15-byte records at 0500 each contain four compressed bank/pointer
///     pairs and one palette pair. The distinct non-CGB descriptor at 0587 is
///     outside this catalog. Rendering selects the complete authored background
///     before live palette fades or subsequent text/object overlays.
/// </summary>
public sealed class GbcThps3BitmapCatalog
{
    public const string SupportedSha256 = "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec";
    public const int BitmapCount = 9;
    public const int WidthTiles = 20;
    public const int HeightTiles = 18;

    public const string RasterPolicy =
        "Native 20x18 CGB background; signed tile addressing, two VRAM banks, authored flips and palette selectors; original RGB555 palette scaled to nearest 8-bit values before live fades, overlays or LCD color correction";

    private const int RomBytes = 1048576;
    private const int DescriptorBase = 0x500;
    private const int DescriptorBytes = 15;
    private readonly byte[][][] _decoded;
    private readonly byte[] _rom;

    private GbcThps3BitmapCatalog(byte[] rom, byte[][][] decoded, Bitmap[] bitmaps)
    {
        _rom = rom;
        _decoded = decoded;
        Bitmaps = Array.AsReadOnly(bitmaps);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Bitmap> Bitmaps { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length == RomBytes && Hash(rom) == SupportedSha256;
    }

    public static GbcThps3BitmapCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        var decoded = new byte[BitmapCount][][];
        var bitmaps = new Bitmap[BitmapCount];
        for (var index = 0; index < BitmapCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var descriptorOffset = DescriptorBase + index * DescriptorBytes;
            var streams = new StreamSource[4];
            decoded[index] = new byte[4][];
            for (var slot = 0; slot < 4; slot++)
            {
                var field = descriptorOffset + slot * 3;
                var (bank, address, offset) = ReadPointer(snapshot, field);
                var available = Math.Min(snapshot.Length - offset, 0x8000 - address);
                var result = GbcThps3Compression.Decompress(snapshot.AsSpan(offset, available), 4096, token);
                var size = result.Data.Length;
                if ((slot & 1) != 0 ? size != WidthTiles * HeightTiles : size is < 16 or > 4096 || size % 16 != 0)
                {
                    throw new InvalidDataException("Unexpected THPS3 GBC bitmap stream extent");
                }

                decoded[index][slot] = result.Data;
                streams[slot] = new StreamSource(slot, field, bank, address, offset, result.ConsumedBytes, size,
                    Hash(snapshot.AsSpan(offset, result.ConsumedBytes)), Hash(result.Data), result.LiteralCount,
                    result.ShortCopyCount, result.LongCopyCount, result.ExtendedCopyCount);
            }

            var paletteField = descriptorOffset + 12;
            var (paletteBank, paletteAddress, paletteOffset) = ReadPointer(snapshot, paletteField);
            if (paletteAddress > 0x8000 - 64 || paletteOffset > snapshot.Length - 64)
            {
                throw new InvalidDataException("THPS3 GBC bitmap palette crosses its source bank");
            }

            var palette = new PaletteSource(paletteField, paletteBank, paletteAddress, paletteOffset, 64,
                Hash(snapshot.AsSpan(paletteOffset, 64)));
            // Native uploads begin at 9000, wrap at 9800 to 8800, and therefore
            // source tile ordinal is exactly the map byte's unsigned value.
            // Require every selected tile to have been uploaded by this record;
            // zero-filled unrelated VRAM must never invent a missing tile.
            for (var cell = 0; cell < WidthTiles * HeightTiles; cell++)
            {
                var sourceSlot = (decoded[index][3][cell] & 8) == 0 ? 0 : 2;
                if (decoded[index][1][cell] >= decoded[index][sourceSlot].Length / 16)
                {
                    throw new InvalidDataException("THPS3 GBC bitmap requires uninitialized external tile data");
                }
            }

            var evidence = index switch
            {
                <= 2 => "Startup sequence table at 001:6E93, consumed by 001:6E5D",
                <= 5 => "State selector at 001:6574 chooses 3/4/5 before calling 001:73DD",
                7 => "Literal selector 7 at 001:75D5",
                8 => "Literal selector 8 at 001:718C",
                _ => "Authored descriptor; runtime selector not yet located"
            };
            bitmaps[index] = new Bitmap(index, $"screen_{index:D2}", descriptorOffset,
                Convert.ToHexStringLower(snapshot.AsSpan(descriptorOffset, DescriptorBytes)), evidence,
                Array.AsReadOnly(streams), palette);
        }

        return new GbcThps3BitmapCatalog(snapshot, decoded, bitmaps);
    }

    public Image<Rgba32> Render(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var bitmap = GetBitmap(index);
        var vram = new byte[16384];
        for (var bank = 0; bank < 2; bank++)
        {
            var tiles = _decoded[index][bank * 2];
            for (var tile = 0; tile < tiles.Length / 16; tile++)
            {
                var destination = bank * 8192 + (tile < 128 ? 4096 + tile * 16 : 2048 + (tile - 128) * 16);
                tiles.AsSpan(tile * 16, 16).CopyTo(vram.AsSpan(destination, 16));
            }
        }

        token.ThrowIfCancellationRequested();
        return GbcGraphics.RenderTilemap(vram, _decoded[index][1], _decoded[index][3],
            _rom.AsSpan(bitmap.Palette.RomOffset, bitmap.Palette.Bytes), WidthTiles, HeightTiles,
            false);
    }

    public byte[] ReadDecodedStream(int index, int slot)
    {
        GetStream(index, slot);
        return (byte[])_decoded[index][slot].Clone();
    }

    public byte[] ReadStoredStream(int index, int slot)
    {
        var source = GetStream(index, slot);
        return _rom.AsSpan(source.RomOffset, source.StoredBytes).ToArray();
    }

    public byte[] ReadPalette(int index)
    {
        var source = GetBitmap(index).Palette;
        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    public byte[] ReadDescriptor(int index)
    {
        return _rom.AsSpan(GetBitmap(index).DescriptorOffset, DescriptorBytes).ToArray();
    }

    private Bitmap GetBitmap(int index)
    {
        return index is >= 0 and < BitmapCount
            ? Bitmaps[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private StreamSource GetStream(int index, int slot)
    {
        return slot is >= 0 and < 4
            ? GetBitmap(index).Streams[slot]
            : throw new ArgumentOutOfRangeException(nameof(slot));
    }

    private static (byte Bank, ushort Address, int Offset) ReadPointer(byte[] rom, int field)
    {
        var bank = rom[field];
        var address = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(field + 1, 2));
        if (address is < 0x4000 or >= 0x8000 || bank >= rom.Length / 16384)
        {
            throw new InvalidDataException("THPS3 GBC descriptor pointer is outside its selected ROM bank");
        }

        return (bank, address, bank * 16384 + address - 0x4000);
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record StreamSource(
        int Slot,
        int DescriptorOffset,
        byte Bank,
        ushort Address,
        int RomOffset,
        int StoredBytes,
        int DecodedBytes,
        string StoredSha256,
        string DecodedSha256,
        int LiteralCount,
        int ShortCopyCount,
        int LongCopyCount,
        int ExtendedCopyCount);

    public sealed record PaletteSource(
        int DescriptorOffset,
        byte Bank,
        ushort Address,
        int RomOffset,
        int Bytes,
        string Sha256);

    public sealed record Bitmap(
        int Index,
        string Name,
        int DescriptorOffset,
        string DescriptorHex,
        string SelectorEvidence,
        IReadOnlyList<StreamSource> Streams,
        PaletteSource Palette);
}
