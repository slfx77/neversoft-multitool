using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     One source-proven THPS2 CGB title background. Its native palette streamer
///     alternates four-slot halves across scanlines; a single ordinary palette
///     cannot render this image. Prompt sprites remain separate source metadata.
/// </summary>
public sealed class GbcThps2HighColorCatalog
{
    public const string SupportedSha256 = "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3";
    public const int Width = 160;
    public const int Height = 144;
    public const int PaletteChunkCount = 132;

    public const string RasterPolicy =
        "One authored THPS2 high-color title background, signed 2bpp tiles and explicit ROM scanline palette-half schedule, vivid RGB555; live entry/exit, fades and blinking prompt sprites excluded";

    private const int RomBytes = 2097152;
    private const int MapOffset = 0x6407F;
    private const int AttributeOffset = 0x641E7;
    private const int PaletteOffset = 0x6434F;
    private readonly byte[] _rom;
    private readonly byte[] _vram;

    private GbcThps2HighColorCatalog(byte[] rom, byte[] vram, Transfer[] transfers,
        PaletteChunk[] chunks, Scanline[] scanlines, PromptSource prompt, SourceEvidence[] evidence)
    {
        _rom = rom;
        _vram = vram;
        Transfers = Array.AsReadOnly(transfers);
        PaletteChunks = Array.AsReadOnly(chunks);
        Scanlines = Array.AsReadOnly(scanlines);
        Prompt = prompt;
        Evidence = Array.AsReadOnly(evidence);
        RowOffsetTable = Region(rom, 0x6405B, 36, "18 little-endian WRAM row offsets");
        TileMapSource = Region(rom, MapOffset, 360, "20x18 signed tile IDs");
        AttributeSource = Region(rom, AttributeOffset, 360, "20x18 CGB attributes");
        PaletteStreamSource = Region(rom, PaletteOffset, PaletteChunkCount * 32, "132 alternating four-palette chunks");
    }

    public string RomSha256 => SupportedSha256;
    public SourceRegion RowOffsetTable { get; }
    public SourceRegion TileMapSource { get; }
    public SourceRegion AttributeSource { get; }
    public SourceRegion PaletteStreamSource { get; }

    /// <summary>Original ordered background transfers 90,91,92, including their unused trailing tile bytes.</summary>
    public IReadOnlyList<Transfer> Transfers { get; }

    public IReadOnlyList<PaletteChunk> PaletteChunks { get; }
    public IReadOnlyList<Scanline> Scanlines { get; }
    public IReadOnlyList<SourceEvidence> Evidence { get; }

    /// <summary>Raw source provenance for the separate prompt; not a general sprite/animation catalog.</summary>
    public PromptSource Prompt { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length == RomBytes && Hash(rom) == SupportedSha256;
    }

    public static GbcThps2HighColorCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS2 high-color cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS2 high-color cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        Verify(snapshot, 0x181AC, "0e045a5b5c2d246a35");
        Verify(snapshot, 0x64000, "217f40");
        Verify(snapshot, 0x6401A, "0e14");
        Verify(snapshot, 0x64026, "fe12");
        Verify(snapshot, 0x6402A, "21e741");
        Verify(snapshot, 0x359D, "214f43f9");
        Verify(snapshot, 0x35E9, "3e84bb20c2");
        for (var row = 0; row < 18; row++)
        {
            if (U16(snapshot, 0x6405B + row * 2) != row * 32)
            {
                throw new InvalidDataException("THPS2 title row destination differs from its source shape");
            }
        }

        Transfer[] transfers = [ReadTransfer(snapshot, 90), ReadTransfer(snapshot, 91), ReadTransfer(snapshot, 92)];
        var vram = new byte[16384];
        var owners = new int[16384];
        Array.Fill(owners, -1);
        foreach (var transfer in transfers)
        {
            var target = transfer.VramBank * 8192 + transfer.VramAddress - 0x8000;
            snapshot.AsSpan(transfer.RomOffset, transfer.Bytes).CopyTo(vram.AsSpan(target));
            owners.AsSpan(target, transfer.Bytes).Fill(transfer.Index);
        }

        var ownerCounts = new Dictionary<int, int>();
        var uniqueTiles = new HashSet<int>();
        for (var index = 0; index < 360; index++)
        {
            token.ThrowIfCancellationRequested();
            var attribute = snapshot[AttributeOffset + index];
            if ((attribute & 0xF0) != 0)
            {
                throw new InvalidDataException("Unexpected THPS2 title flip or priority attribute");
            }

            var address = TileOffset(snapshot[MapOffset + index], attribute);
            var owner = owners[address];
            if (owner < 0 || owners.AsSpan(address, 16).ContainsAnyExcept(owner))
            {
                throw new InvalidDataException("THPS2 title tile lacks a complete source upload owner");
            }

            ownerCounts[owner] = ownerCounts.GetValueOrDefault(owner) + 1;
            uniqueTiles.Add(address);
        }

        if (uniqueTiles.Count != 360 || ownerCounts.GetValueOrDefault(90) != 128 ||
            ownerCounts.GetValueOrDefault(91) != 128 || ownerCounts.GetValueOrDefault(92) != 104)
        {
            throw new InvalidDataException("THPS2 title tile ownership differs from its source census");
        }

        transfers = transfers.Select(transfer => transfer with { ReferencedTileCount = ownerCounts[transfer.Index] })
            .ToArray();

        var chunks = Enumerable.Range(0, PaletteChunkCount).Select(index => new PaletteChunk(index,
                PaletteOffset + index * 32, 32, (index & 1) * 4, Hash(snapshot.AsSpan(PaletteOffset + index * 32, 32))))
            .ToArray();
        // The first two chunks begin on physical VBlank line153 while LY has
        // reset to0. Subsequent HBlanks update alternate halves for the next
        // line. Native pre-write PPU states and full framebuffers verify this
        // authored schedule; it does not emulate arbitrary PPU timing.
        var scanlines = Enumerable.Range(0, Height).Select(y => new Scanline(y,
            Math.Min(130, 2 * ((y + 1) / 2)), Math.Min(131, 2 * (y / 2) + 1))).ToArray();
        Verify(snapshot, 0x181B7, "12e4e4e40012");
        var paletteIndex = snapshot[0x181BC];
        var pointer = 0x10728 + paletteIndex * 2;
        var paletteAddress = U16(snapshot, pointer);
        var promptCount = snapshot[0x3637];
        if (promptCount != 9)
        {
            throw new InvalidDataException("THPS2 title prompt extent differs from its source count");
        }

        var prompt = new PromptSource(Region(snapshot, 0x3637, 1 + promptCount * 4, "count plus authored OBJ records"),
            promptCount, 8, 16, 0x90, 0x34, paletteIndex, pointer,
            Region(snapshot, ResolveRomOffset(4, paletteAddress, 64), 64, "OBJ palette18"), ReadTransfer(snapshot, 45),
            0x35F7, "sourceMetadataOnly; blinking OAM state and general sprite/animation support excluded");
        (string Role, int Offset, int Bytes)[] ranges =
        [
            ("literal-script-selection", 0x1807D, 6), ("complete-display-script", 0x1819A, 0x35),
            ("map-setup-wrapper", 0x356A, 15), ("map-setup", 0x64000, 0x5B),
            ("palette-streamer", 0x3579, 0x7E), ("prompt-updater", 0x35F7, 0x40)
        ];
        var evidence = ranges.Select(range => new SourceEvidence(range.Role, range.Offset,
            Convert.ToHexStringLower(snapshot.AsSpan(range.Offset, range.Bytes)))).ToArray();
        token.ThrowIfCancellationRequested();
        return new GbcThps2HighColorCatalog(snapshot, vram, transfers, chunks, scanlines, prompt, evidence);
    }

    public Image<Rgba32> RenderBackground(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var image = new Image<Rgba32>(Width, Height);
        try
        {
            // Decode each of the 360 independently owned tiles once. This is
            // ordinary planar 2bpp; only the source palette schedule is special.
            var decoded = new byte[360 * 64];
            for (var cell = 0; cell < 360; cell++)
            {
                GbcGraphics.DecodeTile(
                    _vram.AsSpan(TileOffset(_rom[MapOffset + cell], _rom[AttributeOffset + cell]), 16),
                    decoded.AsSpan(cell * 64, 64));
            }

            for (var y = 0; y < Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var line = Scanlines[y];
                for (var x = 0; x < Width; x++)
                {
                    var cell = y / 8 * 20 + x / 8;
                    var palette = _rom[AttributeOffset + cell] & 7;
                    var chunk = palette < 4 ? line.FirstHalfChunk : line.SecondHalfChunk;
                    var color = decoded[cell * 64 + y % 8 * 8 + x % 8];
                    var address = PaletteOffset + chunk * 32 + (palette & 3) * 8 + color * 2;
                    image[x, y] = GbcGraphics.DecodeColor(U16(_rom, address));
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

    public byte[] ReadTileIndices()
    {
        return Read(TileMapSource);
    }

    public byte[] ReadAttributes()
    {
        return Read(AttributeSource);
    }

    public byte[] ReadRowOffsets()
    {
        return Read(RowOffsetTable);
    }

    public byte[] ReadPaletteStream()
    {
        return Read(PaletteStreamSource);
    }

    public byte[] ReadTransferSource(int index)
    {
        var transfer = Transfers.FirstOrDefault(transfer => transfer.Index == index)
                       ?? throw new ArgumentOutOfRangeException(nameof(index),
                           "Transfer is not a title background owner");
        return _rom.AsSpan(transfer.RomOffset, transfer.Bytes).ToArray();
    }

    public byte[] ReadPromptObjectTable()
    {
        return Read(Prompt.ObjectTable);
    }

    public byte[] ReadPromptPalette()
    {
        return Read(Prompt.Palette);
    }

    public byte[] ReadPromptTransferSource()
    {
        return _rom.AsSpan(Prompt.Transfer.RomOffset, Prompt.Transfer.Bytes).ToArray();
    }

    private byte[] Read(SourceRegion region)
    {
        return _rom.AsSpan(region.RomOffset, region.Bytes).ToArray();
    }

    private static int TileOffset(byte tile, byte attribute)
    {
        return ((attribute >> 3) & 1) * 8192 + 4096 + unchecked((sbyte)tile) * 16;
    }

    private static SourceRegion Region(byte[] rom, int offset, int bytes, string role)
    {
        return new SourceRegion(role, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
    }

    private static Transfer ReadTransfer(byte[] rom, int index)
    {
        var offset = 0x1F1EC + index * 6;
        var descriptor = rom.AsSpan(offset, 6);
        var size = descriptor[0] * 16;
        var bank = (byte)(descriptor[1] & 127);
        var address = U16(descriptor, 2);
        var destination = U16(descriptor, 4);
        if (destination < 0x8000 || destination + size > 0x9800 || destination % 16 != 0)
        {
            throw new InvalidDataException("THPS2 title upload is outside native tile VRAM");
        }

        var start = ResolveRomOffset(bank, address, size);
        return new Transfer(index, offset, Convert.ToHexStringLower(descriptor), bank, address, start, size,
            descriptor[1] >> 7, destination, Hash(rom.AsSpan(start, size)), 0);
    }

    private static int ResolveRomOffset(byte bank, int address, int bytes)
    {
        if (bank is 0 or >= 128 || address < 0x4000 || bytes <= 0 || address > 0x8000 - bytes)
        {
            throw new InvalidDataException("THPS2 high-color source crosses its selected ROM bank");
        }

        return bank * 16384 + address - 0x4000;
    }

    private static void Verify(byte[] rom, int offset, string hex)
    {
        if (!rom.AsSpan(offset, hex.Length / 2).SequenceEqual(Convert.FromHexString(hex)))
        {
            throw new InvalidDataException("THPS2 high-color source consumer differs from its verified binding");
        }
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record SourceRegion(string Role, int RomOffset, int Bytes, string Sha256);

    public sealed record SourceEvidence(string Role, int RomOffset, string Hex);

    public sealed record Transfer(
        int Index,
        int DescriptorOffset,
        string DescriptorHex,
        byte Bank,
        ushort Address,
        int RomOffset,
        int Bytes,
        int VramBank,
        ushort VramAddress,
        string Sha256,
        int ReferencedTileCount);

    public sealed record PaletteChunk(int Index, int RomOffset, int Bytes, int FirstPaletteSlot, string Sha256);

    public sealed record Scanline(int Y, int FirstHalfChunk, int SecondHalfChunk);

    public sealed record PromptSource(
        SourceRegion ObjectTable,
        int SpriteCount,
        int SpriteWidth,
        int SpriteHeight,
        int BaseOamY,
        int BaseOamX,
        int PaletteIndex,
        int PalettePointerOffset,
        SourceRegion Palette,
        Transfer Transfer,
        int NativeUpdaterOffset,
        string Status);
}
