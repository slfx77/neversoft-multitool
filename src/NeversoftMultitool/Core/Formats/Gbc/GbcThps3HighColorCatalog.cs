using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Three source-owned pictures from the fixed 1E90 loader and its scanline palette streamer.</summary>
public sealed class GbcThps3HighColorCatalog
{
    public const int Width = 160;
    public const int Height = 144;

    public const string RasterPolicy =
        "Three authored THPS3 high-color backgrounds with native signed tiles, two VRAM banks and scanline palette halves; title footer uses the source white palette, with its blinked background-map prompt retained separately; live entry/exit and other overlays excluded";

    private static readonly int[] DecodedExtents = [2048, 3712, 360, 360, 4608];
    private readonly byte[][][] _decoded;
    private readonly byte[] _promptTiles;
    private readonly byte[] _rom;
    private readonly byte[][] _vram;

    private GbcThps3HighColorCatalog(byte[] rom, byte[][][] decoded, byte[][] vram, Picture[] pictures,
        byte[] promptTiles, PromptSource prompt, SourceEvidence[] evidence)
    {
        _rom = rom;
        _decoded = decoded;
        _vram = vram;
        _promptTiles = promptTiles;
        Pictures = Array.AsReadOnly(pictures);
        Prompt = prompt;
        Evidence = Array.AsReadOnly(evidence);
    }

    public string RomSha256 => GbcThps3BitmapCatalog.SupportedSha256;
    public IReadOnlyList<Picture> Pictures { get; }
    public PromptSource Prompt { get; }
    public IReadOnlyList<SourceEvidence> Evidence { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps3BitmapCatalog.IsSupported(rom);
    }

    public static GbcThps3HighColorCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS3 high-color cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 high-color cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        var decoded = new byte[3][][];
        var vram = new byte[3][];
        var pictures = new Picture[3];
        for (var index = 0; index < pictures.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = 0x2110 + index * 16;
            if (snapshot[offset + 15] != 0)
            {
                throw new InvalidDataException("Unexpected high-color descriptor tail");
            }

            var streams = new CompressedResource[5];
            decoded[index] = new byte[5][];
            for (var slot = 0; slot < 5; slot++)
            {
                var field = offset + slot * 3;
                (streams[slot], decoded[index][slot]) = Decompress(snapshot, snapshot[field], U16(snapshot, field + 1),
                    DecodedExtents[slot], token);
            }

            vram[index] = new byte[16384];
            decoded[index][0].CopyTo(vram[index], 0x800);
            decoded[index][1].AsSpan(0, 2048).CopyTo(vram[index].AsSpan(0x1000));
            decoded[index][1].AsSpan(2048, 1664).CopyTo(vram[index].AsSpan(0x2800));
            for (var cell = 0; cell < 360; cell++)
            {
                var address = TileOffset(decoded[index][2][cell], decoded[index][3][cell]);
                if (!(address is >= 0x800 and < 0x1800 || address is >= 0x2800 and < 0x2E80))
                {
                    throw new InvalidDataException("High-color tile lacks an upload owner");
                }
            }

            // Native pre-write PPU states prove that chunks0/1 begin on physical
            // VBlank line153 (LY already0), then one half changes per HBlank.
            // Selector0 stops after chunk128; other pictures consume all144.
            var even = index == 0 ? 128 : 142;
            var odd = index == 0 ? 127 : 143;
            var scanlines = Enumerable.Range(0, Height).Select(y => new Scanline(y,
                Math.Min(even, 2 * ((y + 1) / 2)), Math.Min(odd, 2 * (y / 2) + 1), index == 0 && y >= 129)).ToArray();
            var evidence = index switch
            {
                0 => "Natural title caller 1:4CB7 with C=0",
                1 => "Literal A=1 at 1:4DF2 through 1:4E13; controlled native rendering verified",
                _ => "Authored table record with controlled native rendering; natural selector caller not yet located"
            };
            pictures[index] = new Picture(index, $"highcolor_{index:D2}", offset,
                Convert.ToHexStringLower(snapshot.AsSpan(offset, 16)), evidence, index == 0 ? 129 : 144,
                Array.AsReadOnly(streams), Array.AsReadOnly(scanlines));
        }

        var (promptSource, promptTiles) = Decompress(snapshot, 0x2D, 0x60EE, 320, token);
        var prompt = new PromptSource(promptSource, 0x2100, 16, Hash(snapshot.AsSpan(0x2100, 16)), 0x2046, 0x2093,
            "Separate source metadata: twenty sequential bank1 tiles at map9E00, attributes08; FFA6 bit4 enables rows129..135 using palette2100, then palette2108 restores white; no OAM sprites or general animation claim");
        (string Role, int Offset, int Bytes)[] ranges =
        [
            ("loader-and-palette-streamer", 0x1E90, 0x101), ("stream-copy-and-prompt", 0x2021, 0xDF),
            ("title-caller", 0x4CB1, 9), ("career-complete-caller", 0x4DEF, 8), ("picture-wrapper", 0x4E13, 0xE)
        ];
        var sourceEvidence = ranges.Select(range => new SourceEvidence(range.Role, range.Offset,
            Convert.ToHexStringLower(snapshot.AsSpan(range.Offset, range.Bytes)))).ToArray();
        token.ThrowIfCancellationRequested();
        return new GbcThps3HighColorCatalog(snapshot, decoded, vram, pictures, promptTiles, prompt, sourceEvidence);
    }

    public Image<Rgba32> RenderBackground(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var picture = GetPicture(index);
        var streams = _decoded[index];
        var tiles = new byte[360 * 64];
        for (var cell = 0; cell < 360; cell++)
        {
            GbcGraphics.DecodeTile(_vram[index].AsSpan(TileOffset(streams[2][cell], streams[3][cell]), 16),
                tiles.AsSpan(cell * 64, 64));
        }

        var image = new Image<Rgba32>(Width, Height);
        try
        {
            for (var y = 0; y < Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var line = picture.Scanlines[y];
                for (var x = 0; x < Width; x++)
                {
                    var cell = y / 8 * 20 + x / 8;
                    var attr = streams[3][cell];
                    var palette = attr & 7;
                    var sx = (attr & 32) != 0 ? 7 - x % 8 : x % 8;
                    var sy = (attr & 64) != 0 ? 7 - y % 8 : y % 8;
                    var color = tiles[cell * 64 + sy * 8 + sx];
                    var chunk = palette < 4 ? line.FirstHalfChunk : line.SecondHalfChunk;
                    var raw = line.Palette0White && palette == 0
                        ? (ushort)0x7FFF
                        : U16(streams[4], chunk * 32 + (palette & 3) * 8 + color * 2);
                    image[x, y] = GbcGraphics.DecodeColor(raw);
                }
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public byte[] ReadDescriptor(int index)
    {
        return _rom.AsSpan(GetPicture(index).DescriptorOffset, 16).ToArray();
    }

    public byte[] ReadDecodedStream(int index, int slot)
    {
        GetStream(index, slot);
        return (byte[])_decoded[index][slot].Clone();
    }

    public byte[] ReadStoredStream(int index, int slot)
    {
        return ReadStored(GetStream(index, slot));
    }

    public byte[] ReadPromptStored()
    {
        return ReadStored(Prompt.Tiles);
    }

    public byte[] ReadPromptTiles()
    {
        return (byte[])_promptTiles.Clone();
    }

    public byte[] ReadPromptPalettes()
    {
        return _rom.AsSpan(Prompt.PaletteRomOffset, Prompt.PaletteBytes).ToArray();
    }

    private byte[] ReadStored(CompressedResource resource)
    {
        return _rom.AsSpan(resource.RomOffset, resource.StoredBytes).ToArray();
    }

    private Picture GetPicture(int index)
    {
        return (uint)index < (uint)Pictures.Count
            ? Pictures[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private CompressedResource GetStream(int index, int slot)
    {
        return (uint)slot < 5
            ? GetPicture(index).Streams[slot]
            : throw new ArgumentOutOfRangeException(nameof(slot));
    }

    private static (CompressedResource Source, byte[] Data) Decompress(byte[] rom, byte bank, ushort address,
        int size, CancellationToken token)
    {
        if (bank is 0 or >= 64 || address is < 0x4000 or >= 0x8000)
        {
            throw new InvalidDataException("High-color pointer is outside its source bank");
        }

        var offset = bank * 16384 + address - 0x4000;
        var result = GbcThps3Compression.Decompress(rom.AsSpan(offset, 0x8000 - address), size, token);
        if (result.Data.Length != size)
        {
            throw new InvalidDataException("Unexpected high-color decoded extent");
        }

        return (new CompressedResource(bank, address, offset, result.ConsumedBytes, size,
            Hash(rom.AsSpan(offset, result.ConsumedBytes)), Hash(result.Data)), result.Data);
    }

    private static int TileOffset(byte tile, byte attr)
    {
        return ((attr >> 3) & 1) * 8192 + 4096 + unchecked((sbyte)tile) * 16;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record CompressedResource(
        byte Bank,
        ushort Address,
        int RomOffset,
        int StoredBytes,
        int DecodedBytes,
        string StoredSha256,
        string DecodedSha256);

    public sealed record Scanline(int Y, int FirstHalfChunk, int SecondHalfChunk, bool Palette0White);

    public sealed record Picture(
        int Index,
        string Name,
        int DescriptorOffset,
        string DescriptorHex,
        string SelectorEvidence,
        int ConsumedPaletteChunks,
        IReadOnlyList<CompressedResource> Streams,
        IReadOnlyList<Scanline> Scanlines);

    public sealed record PromptSource(
        CompressedResource Tiles,
        int PaletteRomOffset,
        int PaletteBytes,
        string PaletteSha256,
        int NativeLoaderOffset,
        int NativeUpdaterOffset,
        string Status);

    public sealed record SourceEvidence(string Role, int RomOffset, string Hex);
}
