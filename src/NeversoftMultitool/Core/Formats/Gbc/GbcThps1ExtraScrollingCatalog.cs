using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Chunk = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Chunk;
using Evidence = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Evidence;
using Palette = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Palette;
using Source = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Source;
using Transfer = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Transfer;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Three source-owned backgrounds selected by 5:6F17 for C446 values 5, 6 and 7.</summary>
public sealed class GbcThps1ExtraScrollingCatalog
{
    public const string SupportedSha256 = GbcThps1LevelCatalog.SupportedSha256;
    public const int BackgroundCount = 3;
    public const string RasterPolicy =
        "Source-owned maps 6, 7 and 8 selected by 5:6F17; 512x512 authored backgrounds with signed CGB tile addressing and native full-bright palettes. Actors, HUD, fades, camera timing and collision remain external.";
    public const string PalettePolicy = GbcThps1LevelCatalog.PalettePolicy;
    public const string DictionaryExtentPolicy =
        "Required prefix through the largest authored metatile index; each prefix ends at the independently selected first chunk.";
    public const string NamePolicy =
        "Numeric map names preserve native C446 values 5..7 and scrolling map IDs 6..8; location-name bindings are not asserted.";

    private readonly byte[][] _attributes = new byte[BackgroundCount][];
    private readonly byte[][] _palettes = new byte[BackgroundCount][];
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly byte[][] _tiles = new byte[BackgroundCount][];
    private readonly byte[][] _vram = new byte[BackgroundCount][];

    private GbcThps1ExtraScrollingCatalog(byte[] rom, CancellationToken token)
    {
        GbcCartridgeHeader.Read(rom);
        var backgrounds = new Background[BackgroundCount];
        for (var index = 0; index < BackgroundCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var nativeC446 = index + 5;
            var mapIndex = rom[0x16F89 + index];
            if (mapIndex != index + 6)
            {
                throw new InvalidDataException("THPS1 extra scrolling selector no longer identifies its map");
            }

            var descriptor = Add(7, 0x4522 + mapIndex * 8, 8);
            var raw = rom.AsSpan(descriptor.RomOffset, 8);
            if (raw[0] != 2 || raw[1] != 2)
            {
                throw new InvalidDataException("THPS1 extra scrolling map exceeds its proven 2x2 chunk domain");
            }

            var gridSource = Add(raw[4], U16(raw, 2), 4);
            var grid = rom.AsSpan(gridSource.RomOffset, 4);
            ReadOnlySpan<byte> expectedGrid = [0, 1, 2, 3];
            if (!grid.SequenceEqual(expectedGrid))
            {
                throw new InvalidDataException("THPS1 extra scrolling map has an unproved chunk selection");
            }

            var chunkRoot = Add(7, 0x45A1 + nativeC446 * 2, 2);
            var chunkTable = Add(7, U16(rom, chunkRoot.RomOffset), 12);
            var chunks = new Chunk[4];
            var maximum = 0;
            for (var chunkIndex = 0; chunkIndex < chunks.Length; chunkIndex++)
            {
                var pointer = Add(7, chunkTable.Address + chunkIndex * 3, 3);
                var pointerBytes = rom.AsSpan(pointer.RomOffset, 3);
                var data = Add(pointerBytes[2], U16(pointerBytes, 0), 512);
                var bytes = rom.AsSpan(data.RomOffset, 512);
                for (var cell = 0; cell < 256; cell++)
                {
                    maximum = Math.Max(maximum, bytes[cell] | bytes[cell + 256] << 8);
                }

                chunks[chunkIndex] = new Chunk(chunkIndex, pointer, Convert.ToHexStringLower(pointerBytes), data);
            }

            var dictionary = Add(raw[7], U16(raw, 5), checked((maximum + 1) * 8));
            if (dictionary.RomEndExclusive != chunks[0].Data.RomOffset)
            {
                throw new InvalidDataException("THPS1 extra scrolling dictionary differs from its independent bound");
            }

            _tiles[index] = new byte[4096];
            _attributes[index] = new byte[4096];
            for (var gridCell = 0; gridCell < 4; gridCell++)
            {
                token.ThrowIfCancellationRequested();
                var bytes = rom.AsSpan(chunks[grid[gridCell]].Data.RomOffset, 512);
                for (var cell = 0; cell < 256; cell++)
                {
                    var metatile = bytes[cell] | bytes[cell + 256] << 8;
                    for (var corner = 0; corner < 4; corner++)
                    {
                        var from = dictionary.RomOffset + metatile * 8 + corner * 2;
                        var target = (gridCell / 2 * 32 + cell / 16 * 2 + corner / 2) * 64 +
                                     gridCell % 2 * 32 + cell % 16 * 2 + corner % 2;
                        _attributes[index][target] = rom[from];
                        _tiles[index][target] = rom[from + 1];
                    }
                }
            }

            var transferRow = Add(5, 0x6F7A + index * 4, 4);
            var transfers = new List<Transfer>();
            _vram[index] = new byte[16384];
            var owners = Enumerable.Repeat(-1, 16384).ToArray();
            foreach (var transferIndex in rom.AsSpan(transferRow.RomOffset, 4))
            {
                if (transferIndex == 0)
                {
                    break;
                }

                var transfer = ReadTransfer(transferIndex);
                transfers.Add(transfer);
                var target = transfer.VramBank * 8192 + transfer.VramAddress - 0x8000;
                rom.AsSpan(transfer.Data.RomOffset, transfer.Data.Bytes).CopyTo(_vram[index].AsSpan(target));
                owners.AsSpan(target, transfer.Data.Bytes).Fill(transferIndex);
            }

            var referenced = new SortedSet<int>();
            for (var cell = 0; cell < 4096; cell++)
            {
                var address = ((_attributes[index][cell] & 8) != 0 ? 8192 : 0) +
                              4096 + unchecked((sbyte)_tiles[index][cell]) * 16;
                var owner = owners[address];
                if (owner < 0 || owners.AsSpan(address, 16).ContainsAnyExcept(owner))
                {
                    throw new InvalidDataException("THPS1 extra scrolling tile lacks a complete selected upload owner");
                }

                referenced.Add(owner);
            }

            var paletteId = rom[0x16F86 + index];
            if (paletteId >= GbcThps1ScreenCatalog.PaletteCount)
            {
                throw new InvalidDataException("THPS1 extra scrolling palette exceeds its source table");
            }

            var palettePointer = Add(4, 0x47B5 + paletteId * 2, 2);
            var rawPalette = Add(4, U16(rom, palettePointer.RomOffset), 64);
            _palettes[index] = new byte[64];
            for (var color = 0; color < 32; color++)
            {
                var word = U16(rom, rawPalette.RomOffset + color * 2);
                BinaryPrimitives.WriteUInt16LittleEndian(_palettes[index].AsSpan(color * 2, 2),
                    (ushort)(word | ((word >> 8) & 2)));
            }

            var palette = new Palette(paletteId, 0, palettePointer, rawPalette, Hash(_palettes[index]));
            var auxiliary = Add(7, 0x456A + nativeC446 * 3, 3);
            var evidence = new[]
            {
                Proof("literalC446Entry", 6, 0x5580, 5),
                Proof("threeChoiceSelector", 6, 0x5588, 0xAF),
                Proof("scriptSelector", 5, 0x6B56, 6),
                Proof("initialScript", 5, 0x6EBF, 0x33),
                Proof("transitionScript", 5, 0x6EF2, 0x25),
                Proof("threePhaseCallback", 5, 0x6F17, 0x63),
                Proof("selectedTransferIndices", 5, 0x6F7A + index * 4, 4),
                Proof("selectedPaletteIndex", 5, 0x6F86 + index, 1),
                Proof("selectedMapIndex", 5, 0x6F89 + index, 1),
                Proof("chunkTableSelector", 7, 0x45A1 + nativeC446 * 2, 2),
                Proof("auxiliaryRootSelector", 7, 0x456A + nativeC446 * 3, 3),
                Proof("mapSetup0AF8", 0, 0x0AF8, 0x4D),
                Proof("scrollingLoader0CA9", 0, 0x0CA9, 0x1D1),
                Proof("fullBrightPaletteRepack", 4, 0x4770, 5)
            };
            backgrounds[index] = new Background(index, nativeC446, mapIndex, $"scrolling_map_{mapIndex:D2}",
                descriptor, Convert.ToHexStringLower(raw), gridSource, chunkTable, dictionary,
                Array.AsReadOnly(chunks), transfers.AsReadOnly(), Array.AsReadOnly(referenced.ToArray()), palette,
                auxiliary, Array.AsReadOnly(evidence), Hash(_tiles[index]), Hash(_attributes[index]));
        }

        token.ThrowIfCancellationRequested();
        Backgrounds = Array.AsReadOnly(backgrounds);
        return;

        Source Add(byte bank, int address, int bytes)
        {
            var start = bank == 0 ? 0 : 0x4000;
            var end = bank == 0 ? 0x4000 : 0x8000;
            if (bank >= 64 || bytes <= 0 || address < start || address > end - bytes)
            {
                throw new InvalidDataException("THPS1 extra scrolling source crosses its cartridge bank");
            }

            var offset = bank * 16384 + address - start;
            var source = new Source(bank, (ushort)address, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
            _sources.TryAdd(source, rom.AsSpan(offset, bytes).ToArray());
            return source;
        }

        Evidence Proof(string role, byte bank, int address, int bytes)
        {
            var source = Add(bank, address, bytes);
            return new Evidence(role, source, Convert.ToHexStringLower(rom.AsSpan(source.RomOffset, bytes)));
        }

        Transfer ReadTransfer(int index)
        {
            if ((uint)index >= GbcThps1ScreenCatalog.TransferCount)
            {
                throw new InvalidDataException("THPS1 extra scrolling transfer exceeds its source table");
            }

            var descriptor = Add(7, 0x401C + index * 6, 6);
            var bytes = rom.AsSpan(descriptor.RomOffset, 6);
            var size = bytes[0] * 16;
            var destination = U16(bytes, 4);
            if (size == 0 || destination < 0x8000 || destination > 0x9800 - size || destination % 16 != 0)
            {
                throw new InvalidDataException("THPS1 extra scrolling upload crosses native tile memory");
            }

            return new Transfer(index, descriptor, Convert.ToHexStringLower(bytes),
                Add((byte)(bytes[1] & 127), U16(bytes, 2), size), bytes[1] >> 7, destination);
        }
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Background> Backgrounds { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps1ScreenCatalog.IsSupported(rom);
    }

    public static GbcThps1ExtraScrollingCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS1 extra scrolling cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS1 extra scrolling cartridge identity");
        }

        return new GbcThps1ExtraScrollingCatalog(snapshot, token);
    }

    public Image<Rgba32> RenderBackground(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var background = GetBackground(index);
        var image = GbcGraphics.RenderTilemap(_vram[index], _tiles[index], _attributes[index], _palettes[index],
            background.WidthTiles, background.HeightTiles, false);
        try
        {
            token.ThrowIfCancellationRequested();
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not owned by this extra scrolling catalog", nameof(source));
    }

    public byte[] ReadTileIndices(int index)
    {
        return (byte[])_tiles[GetBackground(index).Index].Clone();
    }

    public byte[] ReadAttributes(int index)
    {
        return (byte[])_attributes[GetBackground(index).Index].Clone();
    }

    public byte[] ReadVram(int index)
    {
        return (byte[])_vram[GetBackground(index).Index].Clone();
    }

    public byte[] ReadRawPalette(int index)
    {
        return ReadSource(GetBackground(index).Palette.RawSource);
    }

    public byte[] ReadEffectivePalette(int index)
    {
        return (byte[])_palettes[GetBackground(index).Index].Clone();
    }

    private Background GetBackground(int index)
    {
        return (uint)index < BackgroundCount
            ? Backgrounds[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record Background(
        int Index,
        int NativeC446,
        int MapIndex,
        string Name,
        Source Descriptor,
        string DescriptorHex,
        Source Grid,
        Source ChunkPointerTable,
        Source MetatileDictionary,
        IReadOnlyList<Chunk> Chunks,
        IReadOnlyList<Transfer> Transfers,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        Source AuxiliaryRoot,
        IReadOnlyList<Evidence> SelectorEvidence,
        string TileIndicesSha256,
        string AttributesSha256)
    {
        public int PixelWidth => 512;
        public int PixelHeight => 512;
        public int WidthChunks => 2;
        public int HeightChunks => 2;
        public int WidthTiles => 64;
        public int HeightTiles => 64;
        public string GridOrder => "y*width+x; native BC is vertical and DE horizontal";
        public string MetatileExtentPolicy => DictionaryExtentPolicy;
    }
}
