using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Five source-bound initial THPS1 CGB scrolling backgrounds. Outer row-major
///     grids select 256x256 chunks; split low/high metatile indices select four
///     attribute/tile pairs. Evidence: tools/research/gbc/THPS1-LEVELS.md.
/// </summary>
public sealed class GbcThps1LevelCatalog
{
    public const string SupportedSha256 = GbcThps1ScreenCatalog.SupportedSha256;
    public const int LevelCount = 5;

    public const string RasterPolicy =
        "Initial authored scrolling background, row-major chunk grid, signed CGB tile addressing and native full-bright fade/repack palette; sprites, HUD, dynamic palette effects, map changes, objects and collision remain outside this catalog";

    public const string PalettePolicy =
        "Raw ROM RGB555 retained separately; native full-bright 4:471A..4790 repack makes effectiveWord=rawWord|((rawWord>>8)&2), because SWAP/SLA at4770 also sets red bit1 from green bit4";

    public const string DictionaryExtentPolicy =
        "Required prefix through the largest metatile index in referenced authored chunks; unreferenced trailing allocation is not inferred";

    public const string NamePolicy =
        "Numeric names follow native C446 selectors0..4; location-name bindings are not asserted";

    private readonly byte[][] _attributes;
    private readonly byte[][] _palettes;
    private readonly byte[] _rom;
    private readonly byte[][] _tiles;

    /// <summary>Serializes bounded first preparation without publishing a canceled or incomplete level snapshot.</summary>
    private readonly object _regionPreparationGate = new();

    /// <summary>Retains at most one sixteen-KiB VRAM plus sixty-four-byte palette snapshot for each fixed catalog level.</summary>
    private readonly byte[]?[] _regionMemory = new byte[LevelCount][];

    private GbcThps1LevelCatalog(byte[] rom, Level[] levels, byte[][] tiles, byte[][] attributes, byte[][] palettes)
    {
        _rom = rom;
        Levels = Array.AsReadOnly(levels);
        _tiles = tiles;
        _attributes = attributes;
        _palettes = palettes;
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Level> Levels { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps1ScreenCatalog.IsSupported(rom);
    }

    public static GbcThps1LevelCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS1 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS1 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        Require(snapshot, 0x200a, "fa46c4fe0428123cea46c4");
        Require(snapshot, 0x10770, "cb37cb27b1");
        var levels = new Level[LevelCount];
        var tiles = new byte[LevelCount][];
        var attributes = new byte[LevelCount][];
        var palettes = new byte[LevelCount][];
        for (var index = 0; index < LevelCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var mapIndex = snapshot[0x220c + index];
            if (mapIndex != index + 1)
            {
                throw new InvalidDataException("THPS1 level selector no longer identifies its scrolling map");
            }

            var descriptor = Range(snapshot, 7, 0x4522 + mapIndex * 8, 8);
            var raw = snapshot.AsSpan(descriptor.RomOffset, 8);
            int height = raw[0], width = raw[1];
            if (width is < 1 or > 32 || height is < 1 or > 64 || width * height * 1024 > 262144)
            {
                throw new InvalidDataException("THPS1 scrolling grid exceeds its authored rendering bound");
            }

            var gridSource = Range(snapshot, raw[4], U16(raw, 2), width * height);
            var grid = snapshot.AsSpan(gridSource.RomOffset, gridSource.Bytes);
            var chunkIds = grid.ToArray().Distinct().Order().ToArray();
            var chunkTableSelector = 0x1c5a1 + index * 2;
            var table = Range(snapshot, 7, U16(snapshot, chunkTableSelector), (chunkIds[^1] + 1) * 3);
            var chunks = new List<Chunk>();
            var chunkData = new Dictionary<int, byte[]>();
            var maximumMetatile = 0;
            foreach (var chunkId in chunkIds)
            {
                token.ThrowIfCancellationRequested();
                var pointer = Range(snapshot, 7, table.Address + chunkId * 3, 3);
                var pointerBytes = snapshot.AsSpan(pointer.RomOffset, 3);
                var data = Range(snapshot, pointerBytes[2], U16(pointerBytes, 0), 512);
                var bytes = snapshot.AsSpan(data.RomOffset, 512).ToArray();
                for (var cell = 0; cell < 256; cell++)
                {
                    maximumMetatile = Math.Max(maximumMetatile, bytes[cell] | (bytes[cell + 256] << 8));
                }

                chunkData.Add(chunkId, bytes);
                chunks.Add(new Chunk(chunkId, pointer, Convert.ToHexStringLower(pointerBytes), data));
            }

            var dictionary = Range(snapshot, raw[7], U16(raw, 5), checked((maximumMetatile + 1) * 8));
            var widthTiles = width * 32;
            tiles[index] = new byte[widthTiles * height * 32];
            attributes[index] = new byte[tiles[index].Length];
            for (var cy = 0; cy < height; cy++)
            {
                token.ThrowIfCancellationRequested();
                for (var cx = 0; cx < width; cx++)
                {
                    var bytes = chunkData[grid[cy * width + cx]];
                    for (var cell = 0; cell < 256; cell++)
                    {
                        var metatile = bytes[cell] | (bytes[cell + 256] << 8);
                        for (var corner = 0; corner < 4; corner++)
                        {
                            var source = dictionary.RomOffset + metatile * 8 + corner * 2;
                            var target = (cy * 32 + cell / 16 * 2 + corner / 2) * widthTiles + cx * 32 + cell % 16 * 2 +
                                         corner % 2;
                            attributes[index][target] = snapshot[source];
                            tiles[index][target] = snapshot[source + 1];
                        }
                    }
                }
            }

            int[] common = [4, 5, 15, 16];
            var transferIds = common.Concat(snapshot.AsSpan(0x21f8 + index * 4, 4).ToArray()
                .Where(value => value != 0).Select(value => (int)value)).Append(6).ToArray();
            var transfers = transferIds.Select(value => ReadTransfer(snapshot, value)).ToArray();
            var owners = Enumerable.Repeat(-1, 16384).ToArray();
            foreach (var transfer in transfers)
            {
                owners.AsSpan(transfer.VramBank * 8192 + transfer.VramAddress - 0x8000, transfer.Data.Bytes)
                    .Fill(transfer.Index);
            }

            var referenced = new SortedSet<int>();
            for (var cell = 0; cell < tiles[index].Length; cell++)
            {
                var address = ((attributes[index][cell] & 8) != 0 ? 8192 : 0) + 4096 +
                              unchecked((sbyte)tiles[index][cell]) * 16;
                var owner = owners[address];
                if (owner < 0 || owners.AsSpan(address, 16).ContainsAnyExcept(owner))
                {
                    throw new InvalidDataException("THPS1 level tile has no complete source-selected upload owner");
                }

                referenced.Add(owner);
            }

            var paletteId = snapshot[0x2211 + index * 2];
            var paletteFlag = snapshot[0x2212 + index * 2];
            if (paletteId >= GbcThps1ScreenCatalog.PaletteCount || (paletteFlag & 0x80) != 0)
            {
                throw new InvalidDataException("THPS1 level requires an unverified palette path");
            }

            var palettePointer = Range(snapshot, 4, 0x47b5 + paletteId * 2, 2);
            var rawPalette = Range(snapshot, 4, U16(snapshot, palettePointer.RomOffset), 64);
            palettes[index] = new byte[64];
            for (var color = 0; color < 32; color++)
            {
                var word = U16(snapshot, rawPalette.RomOffset + color * 2);
                BinaryPrimitives.WriteUInt16LittleEndian(palettes[index].AsSpan(color * 2, 2),
                    (ushort)(word | ((word >> 8) & 2)));
            }

            var palette = new Palette(paletteId, paletteFlag, palettePointer, rawPalette, Hash(palettes[index]));
            var scriptPointer = Range(snapshot, 0, 0x2234 + index * 2, 2);
            var script = Range(snapshot, 0, U16(snapshot, scriptPointer.RomOffset), 28);
            if (script.Address != 0x223e + index * 28)
            {
                throw new InvalidDataException("THPS1 setup script extent differs");
            }

            Require(snapshot, script.RomOffset, "24be2124d721");
            Require(snapshot, script.RomEndExclusive - 4, "24ca2200");
            var evidence = new[]
            {
                Proof(snapshot, "levelProgressionStopsAt4", 0, 0x200a, 11),
                Proof(snapshot, "scriptSelector211B", 0, 0x211b, 15),
                Proof(snapshot, "mapSelector213C", 0, 0x213c, 18),
                Proof(snapshot, "selectedMapIndex", 0, 0x220c + index, 1),
                Proof(snapshot, "commonTransferCallback", 0, 0x21be, 25),
                Proof(snapshot, "levelTransferCallback", 0, 0x21d7, 33),
                Proof(snapshot, "selectedTransferIndices", 0, 0x21f8 + index * 4, 4),
                Proof(snapshot, "selectedPalettePair", 0, 0x2211 + index * 2, 2),
                Proof(snapshot, "paletteSelector2158", 0, 0x2158, 19),
                Proof(snapshot, "chunkTableSelector", 7, 0x45a1 + index * 2, 2),
                Proof(snapshot, "postSetupUiTransfer", 0, 0x22d3, 10),
                Proof(snapshot, "fullBrightPaletteRepack", 4, 0x4770, 5)
            };
            levels[index] = new Level(index, $"Level {index + 1}", mapIndex, width, height, descriptor,
                Convert.ToHexStringLower(raw), gridSource, table, dictionary, chunks.AsReadOnly(),
                Array.AsReadOnly(transfers), Array.AsReadOnly(referenced.ToArray()), palette, scriptPointer,
                script, Array.AsReadOnly(evidence), Hash(tiles[index]), Hash(attributes[index]));
        }

        return new GbcThps1LevelCatalog(snapshot, levels, tiles, attributes, palettes);
    }

    public DecodedImage RenderBackground(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(index);
        var vram = new byte[16384];
        foreach (var transfer in level.Transfers)
        {
            _rom.AsSpan(transfer.Data.RomOffset, transfer.Data.Bytes)
                .CopyTo(vram.AsSpan(transfer.VramBank * 8192 + transfer.VramAddress - 0x8000));
        }

        return GbcGraphics.RenderTilemap(vram, _tiles[index], _attributes[index], _palettes[index],
            level.WidthTiles, level.HeightTiles, false);
    }

    internal DecodedImage RenderTerrainDiagnostic(int index, CancellationToken token)
    {
        return GbcThps1TerrainDiagnostic.Render(GetLevel(index), _tiles[index], _attributes[index], _rom, token);
    }

    /// <summary>Decodes only hardware cells intersecting a borrowed packed RGBA region, without creating a whole-image raster.</summary>
    /// <param name="levelIndex">The existing immutable catalog level index.</param>
    /// <param name="left">The nonnegative source-space left edge of the requested region.</param>
    /// <param name="top">The nonnegative source-space top edge of the requested region.</param>
    /// <param name="width">The positive requested pixel width, also the packed destination row stride.</param>
    /// <param name="height">The positive requested pixel height.</param>
    /// <param name="destination">Exactly width times height times four caller-owned RGBA bytes, borrowed only during this call.</param>
    /// <param name="token">Cancels preparation, initialization and each decoded cell or copied row.</param>
    /// <exception cref="ArgumentOutOfRangeException">The level, coordinates, dimensions or representable far edges are invalid.</exception>
    /// <exception cref="ArgumentException">The destination does not match the exact representable packed byte count.</exception>
    /// <exception cref="OperationCanceledException">Rendering is canceled; the caller must discard partial destination pixels.</exception>
    /// <remarks>Every requested pixel is initialized. Pixels to the right or below the authored image remain transparent
    /// black, including a completely outside request. VRAM and palette preparation are retained at most once per
    /// catalog level; tile pixels are never cached here. Inputs stay immutable and no destination ownership transfers.</remarks>
    public void RenderBackgroundRegion(int levelIndex, int left, int top, int width, int height,
        Memory<byte> destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(levelIndex);
        var region = GbcRegionRaster.Initialize(left, top, width, height, destination, token);
        if (left >= level.PixelWidth || top >= level.PixelHeight)
        {
            return;
        }
        var prepared = GetRegionMemory(level, token);
        var output = destination.Span;
        Span<byte> cell = stackalloc byte[64 * 4];
        var lastColumn = (Math.Min(region.Right, level.PixelWidth) - 1) / 8;
        var lastRow = (Math.Min(region.Bottom, level.PixelHeight) - 1) / 8;
        for (var row = top / 8; row <= lastRow; row++)
        {
            token.ThrowIfCancellationRequested();
            for (var column = left / 8; column <= lastColumn; column++)
            {
                token.ThrowIfCancellationRequested();
                var index = row * level.WidthTiles + column;
                var tile = _tiles[levelIndex][index];
                var attributes = _attributes[levelIndex][index];
                var offset = ((attributes & 8) != 0 ? 8192 : 0)
                             + 4096 + unchecked((sbyte)tile) * 16;
                GbcGraphics.DecodeCell(prepared.AsSpan(offset, 16),
                    prepared.AsSpan(16384 + (attributes & 7) * 8, 8), cell,
                    (attributes & 32) != 0, (attributes & 64) != 0, false, token);
                GbcRegionRaster.CopyCell(cell, column * 8, row * 8, region, output, token);
            }
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Publishes one immutable VRAM and palette snapshot per level after cancellable bounded preparation.</summary>
    /// <param name="level">The original catalog-owned level whose index addresses the fixed-size cache.</param>
    /// <param name="token">Cancels before locking and between original transfers or decoded tiles.</param>
    /// <returns>A private sixteen-KiB VRAM snapshot followed by exactly sixty-four palette bytes.</returns>
    /// <exception cref="OperationCanceledException">Preparation is canceled before the new snapshot is published.</exception>
    private byte[] GetRegionMemory(Level level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_regionPreparationGate)
        {
            token.ThrowIfCancellationRequested();
            if (_regionMemory[level.Index] is { } existing)
            {
                return existing;
            }
            var prepared = new byte[16384 + 64];
            foreach (var transfer in level.Transfers)
            {
                token.ThrowIfCancellationRequested();
                _rom.AsSpan(transfer.Data.RomOffset, transfer.Data.Bytes)
                    .CopyTo(prepared.AsSpan(transfer.VramBank * 8192 + transfer.VramAddress - 0x8000));
            }
            _palettes[level.Index].CopyTo(prepared, 16384);
            token.ThrowIfCancellationRequested();
            _regionMemory[level.Index] = prepared;
            return prepared;
        }
    }

    public byte[] ReadDescriptor(int index)
    {
        return Read(GetLevel(index).Descriptor);
    }

    public byte[] ReadGrid(int index)
    {
        return Read(GetLevel(index).Grid);
    }

    public byte[] ReadChunkPointerTable(int index)
    {
        return Read(GetLevel(index).ChunkPointerTable);
    }

    public byte[] ReadChunk(int index, int chunkIndex)
    {
        return Read(GetLevel(index).Chunks.FirstOrDefault(chunk => chunk.Index == chunkIndex)?.Data
                    ?? throw new ArgumentOutOfRangeException(nameof(chunkIndex)));
    }

    public byte[] ReadMetatileDictionary(int index)
    {
        return Read(GetLevel(index).MetatileDictionary);
    }

    public byte[] ReadTileIndices(int index)
    {
        return (byte[])_tiles[GetLevel(index).Index].Clone();
    }

    public byte[] ReadAttributes(int index)
    {
        return (byte[])_attributes[GetLevel(index).Index].Clone();
    }

    public byte[] ReadRawPalette(int index)
    {
        return Read(GetLevel(index).Palette.RawSource);
    }

    public byte[] ReadEffectivePalette(int index)
    {
        return (byte[])_palettes[GetLevel(index).Index].Clone();
    }

    public byte[] ReadTransferSource(int index, int transferIndex)
    {
        return Read(GetLevel(index).Transfers.FirstOrDefault(transfer => transfer.Index == transferIndex)?.Data
                    ?? throw new ArgumentOutOfRangeException(nameof(transferIndex)));
    }

    public byte[] ReadScript(int index)
    {
        return Read(GetLevel(index).Script);
    }

    private Level GetLevel(int index)
    {
        return (uint)index < LevelCount ? Levels[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private byte[] Read(Source source)
    {
        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private static Transfer ReadTransfer(byte[] rom, int index)
    {
        if ((uint)index >= GbcThps1ScreenCatalog.TransferCount)
        {
            throw new InvalidDataException("THPS1 transfer index exceeds its source table");
        }

        var descriptor = Range(rom, 7, 0x401c + index * 6, 6);
        var bytes = rom.AsSpan(descriptor.RomOffset, 6);
        var size = bytes[0] * 16;
        var destination = U16(bytes, 4);
        if (size == 0 || destination < 0x8000 || destination > 0x9800 - size || destination % 16 != 0)
        {
            throw new InvalidDataException("THPS1 upload crosses the native tile-data range");
        }

        return new Transfer(index, descriptor, Convert.ToHexStringLower(bytes),
            Range(rom, (byte)(bytes[1] & 127), U16(bytes, 2), size), bytes[1] >> 7, destination);
    }

    private static Source Range(byte[] rom, byte bank, int address, int bytes)
    {
        var start = bank == 0 ? 0 : 0x4000;
        var end = bank == 0 ? 0x4000 : 0x8000;
        if (bank >= 64 || bytes <= 0 || address < start || address > end - bytes)
        {
            throw new InvalidDataException("THPS1 source range crosses its cartridge bank");
        }

        var offset = bank * 16384 + address - start;
        return new Source(bank, (ushort)address, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
    }

    private static Evidence Proof(byte[] rom, string role, byte bank, int address, int size)
    {
        var source = Range(rom, bank, address, size);
        return new Evidence(role, source, Convert.ToHexStringLower(rom.AsSpan(source.RomOffset, size)));
    }

    private static void Require(byte[] rom, int offset, string hex)
    {
        var expected = Convert.FromHexString(hex);
        if (!rom.AsSpan(offset, expected.Length).SequenceEqual(expected))
        {
            throw new InvalidDataException("THPS1 source selector evidence differs");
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

    public sealed record Source(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256)
    {
        public int RomEndExclusive => RomOffset + Bytes;
    }

    public sealed record Evidence(string Role, Source Source, string Hex);

    public sealed record Chunk(int Index, Source Pointer, string PointerHex, Source Data);

    public sealed record Transfer(
        int Index,
        Source Descriptor,
        string DescriptorHex,
        Source Data,
        int VramBank,
        ushort VramAddress);

    public sealed record Palette(
        int Index,
        byte NativeSelectorByte,
        Source Pointer,
        Source RawSource,
        string EffectiveSha256)
    {
        public int Colors => 32;
        public string EffectivePolicy => PalettePolicy;
    }

    public sealed record Level(
        int Index,
        string Name,
        int MapIndex,
        int WidthChunks,
        int HeightChunks,
        Source Descriptor,
        string DescriptorHex,
        Source Grid,
        Source ChunkPointerTable,
        Source MetatileDictionary,
        IReadOnlyList<Chunk> Chunks,
        IReadOnlyList<Transfer> Transfers,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        Source ScriptPointer,
        Source Script,
        IReadOnlyList<Evidence> SelectorEvidence,
        string TileIndicesSha256,
        string AttributesSha256)
    {
        public int PixelWidth => WidthChunks * 256;
        public int PixelHeight => HeightChunks * 256;
        public int WidthTiles => WidthChunks * 32;
        public int HeightTiles => HeightChunks * 32;
        public string GridOrder => "y*width+x; native BC is vertical and DE horizontal";
        public string MetatileExtentPolicy => DictionaryExtentPolicy;
    }
}
