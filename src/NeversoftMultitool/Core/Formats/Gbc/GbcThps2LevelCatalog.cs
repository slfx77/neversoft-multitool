using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Seven source-owned scrolling backgrounds selected by 006:4BBB in the
///     verified THPS2 cartridge. Native BC is vertical and DE horizontal; both
///     chunk grids and their 16x16 metatile cells are row-major. The two null
///     scrolling descriptors are retained separately. Source and native evidence:
///     tools/research/gbc/THPS2-LEVELS.md. The optional terrain diagnostic
///     uses the same cartridge snapshot and its own native coordinates.
/// </summary>
public sealed class GbcThps2LevelCatalog
{
    public const string SupportedSha256 = GbcThps2ScreenCatalog.SupportedSha256;
    public const int LevelCount = 7;

    public const string RasterPolicy =
        "Authored scrolling background; row-major chunk grid and 16x16 metatiles, native CGB flips and signed tile addressing, ordered ROM uploads and raw RGB555 palette. Native level startup copies that palette directly; live HUD, sprites, camera, fades and collision are excluded";

    public const string DictionaryExtentPolicy =
        "Referenced prefix through the maximum metatile index in the selected chunk records; trailing unreferenced allocation is unresolved";

    private readonly byte[][] _attributes;
    private readonly Lazy<GbcThps2HeightProfiles> _heightProfiles;
    private readonly byte[] _rom;
    private readonly Lazy<GbcThps2TerrainGrid> _terrainGrid;
    private readonly byte[][] _tiles;

    /// <summary>Serializes bounded first preparation without publishing a canceled or incomplete level snapshot.</summary>
    private readonly object _regionPreparationGate = new();

    /// <summary>Retains at most one sixteen-KiB VRAM plus sixty-four-byte palette snapshot for each fixed catalog level.</summary>
    private readonly byte[]?[] _regionMemory = new byte[LevelCount][];

    private GbcThps2LevelCatalog(byte[] rom, Level[] levels, byte[][] tiles, byte[][] attributes,
        SelectorTable[] tables, NullDescriptor[] nullDescriptors)
    {
        _rom = rom;
        _heightProfiles = new(() => GbcThps2HeightProfiles.FromVerifiedCartridge(rom));
        _terrainGrid = new(() => GbcThps2TerrainGrid.FromVerifiedCartridge(rom));
        _tiles = tiles;
        _attributes = attributes;
        Levels = Array.AsReadOnly(levels);
        SelectorTables = Array.AsReadOnly(tables);
        NullDescriptors = Array.AsReadOnly(nullDescriptors);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Level> Levels { get; }
    public IReadOnlyList<SelectorTable> SelectorTables { get; }
    public IReadOnlyList<NullDescriptor> NullDescriptors { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps2ScreenCatalog.IsSupported(rom);
    }

    public static GbcThps2LevelCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152)
        {
            throw new InvalidDataException("Unsupported THPS2 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        SelectorTable[] tables =
        [
            Table(snapshot, "globalLevelToGroupAndStage", 0x18bbb, 2, 7),
            Table(snapshot, "stageToMapIndex", 0x1def, 1, 4),
            Table(snapshot, "group0ScrollingDescriptors", 0x22a3d, 8, 4),
            Table(snapshot, "group1ScrollingDescriptors", 0x22a5d, 8, 5),
            Table(snapshot, "group0ChunkFarTables", 0x22ab5, 2, 3),
            Table(snapshot, "group1ChunkFarTables", 0x22abb, 2, 4),
            Table(snapshot, "group0Transfers", 0x1dd3, 4, 3),
            Table(snapshot, "group1Transfers", 0x1ddf, 4, 4),
            Table(snapshot, "group0PalettePairs", 0x1dfa, 2, 3),
            Table(snapshot, "group1PalettePairs", 0x1e00, 2, 4)
        ];
        NullDescriptor[] nullDescriptors = [Null(snapshot, 0, 0x22a3d), Null(snapshot, 1, 0x22a5d)];
        var levels = new Level[LevelCount];
        var tiles = new byte[LevelCount][];
        var attributes = new byte[LevelCount][];
        for (var index = 0; index < LevelCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var pair = 0x18bbb + index * 2;
            var group = snapshot[pair];
            var selector = snapshot[pair + 1];
            if (group > 1 || selector >= (group == 0 ? 3 : 4))
            {
                throw new InvalidDataException("THPS2 level selector is outside its source tables");
            }

            var mapIndex = snapshot[0x1def + selector];
            if (mapIndex != selector + 1)
            {
                throw new InvalidDataException("Unexpected THPS2 scrolling map selector");
            }

            var descriptor = (group == 0 ? 0x22a3d : 0x22a5d) + mapIndex * 8;
            var raw = snapshot.AsSpan(descriptor, 8);
            int height = raw[0], width = raw[1];
            if (height != 2 || width is not (10 or 12 or 14 or 16 or 18))
            {
                throw new InvalidDataException("Unexpected THPS2 scrolling background dimensions");
            }

            var grid = ReadRegion(snapshot, raw[4], U16(raw, 2), width * height);
            var gridData = snapshot.AsSpan(grid.RomOffset, grid.Bytes);
            var chunkCount = gridData.ToArray().Max() + 1;
            var pointerOffset = (group == 0 ? 0x22ab5 : 0x22abb) + selector * 2;
            var far = ReadRegion(snapshot, 8, U16(snapshot, pointerOffset), chunkCount * 3);
            var chunks = new Chunk[chunkCount];
            var referencedMetatiles = new SortedSet<int>();
            for (var chunk = 0; chunk < chunkCount; chunk++)
            {
                token.ThrowIfCancellationRequested();
                var pointer = far.RomOffset + chunk * 3;
                var source = ReadRegion(snapshot, snapshot[pointer + 2], U16(snapshot, pointer), 512);
                var indices = new ushort[256];
                for (var cell = 0; cell < 256; cell++)
                {
                    indices[cell] = (ushort)(snapshot[source.RomOffset + cell] |
                                             (snapshot[source.RomOffset + 256 + cell] << 8));
                    referencedMetatiles.Add(indices[cell]);
                }

                chunks[chunk] = new Chunk(chunk, pointer, Convert.ToHexStringLower(snapshot.AsSpan(pointer, 3)),
                    source, Array.AsReadOnly(indices));
            }

            var prefixRecords = referencedMetatiles.Max + 1;
            var dictionarySource = ReadRegion(snapshot, raw[7], U16(raw, 5), checked(prefixRecords * 8));
            var dictionary = new DictionarySource(dictionarySource, prefixRecords,
                Array.AsReadOnly(referencedMetatiles.ToArray()),
                Array.AsReadOnly(Enumerable.Range(0, prefixRecords).Except(referencedMetatiles).ToArray()));
            var widthTiles = width * 32;
            tiles[index] = new byte[widthTiles * height * 32];
            attributes[index] = new byte[tiles[index].Length];
            for (var chunkY = 0; chunkY < height; chunkY++)
            {
                for (var chunkX = 0; chunkX < width; chunkX++)
                {
                    var chunk = chunks[gridData[chunkY * width + chunkX]];
                    for (var cell = 0; cell < 256; cell++)
                    {
                        var metatile = dictionarySource.RomOffset + chunk.MetatileIndices[cell] * 8;
                        for (var corner = 0; corner < 4; corner++)
                        {
                            var x = chunkX * 32 + cell % 16 * 2 + corner % 2;
                            var y = chunkY * 32 + cell / 16 * 2 + corner / 2;
                            attributes[index][y * widthTiles + x] = snapshot[metatile + corner * 2];
                            tiles[index][y * widthTiles + x] = snapshot[metatile + corner * 2 + 1];
                        }
                    }
                }
            }

            var transferRow = (group == 0 ? 0x1dd3 : 0x1ddf) + selector * 4;
            var transferIndices = snapshot.AsSpan(transferRow, 4).ToArray().Where(value => value != 0)
                .Select(value => (int)value).Append(9).ToArray();
            var uploads = transferIndices.Select((value, order) => ReadUpload(snapshot, order, value)).ToArray();
            var referencedTransfers = ValidateTileOwners(tiles[index], attributes[index], uploads);
            var paletteSelector = (group == 0 ? 0x1dfa : 0x1e00) + selector * 2;
            int paletteIndex = snapshot[paletteSelector], objectPaletteIndex = snapshot[paletteSelector + 1];
            if (paletteIndex is < 3 or >= 42 || objectPaletteIndex != 2)
            {
                throw new InvalidDataException("Unexpected THPS2 scrolling palette selector");
            }

            var palettePointer = 0x10728 + paletteIndex * 2;
            var palette = new PaletteOwner(paletteIndex, paletteSelector, palettePointer,
                ReadRegion(snapshot, 4, U16(snapshot, palettePointer), 64), objectPaletteIndex);
            SourceEvidence[] evidence =
            [
                Excerpt(snapshot, pair, 2, "global-level-to-mode-and-stage"),
                Excerpt(snapshot, 0x18a9e, 30, "level-selector-consumer"),
                Excerpt(snapshot, 0x18be2, 13, "global-selector-domain0..6"),
                Excerpt(snapshot, transferRow, 4, "selected-transfer-row"),
                Excerpt(snapshot, 0x1c45, 0x30, "transfer-row-consumer-plus-common9"),
                Excerpt(snapshot, 0x1cb0, 18, "native-map-submit"),
                Excerpt(snapshot, paletteSelector, 2, "selected-palette-pair"),
                Excerpt(snapshot, 0x1ccc, 30, "palette-pair-consumer"),
                Excerpt(snapshot, pointerOffset, 2, "selected-chunk-far-table"),
                Excerpt(snapshot, 0x10428, 16, "direct-palette-copy-submit"),
                Excerpt(snapshot, 0x10663, 5, "direct-palette-copy-branch"),
                Excerpt(snapshot, 0x106fa, 25, "direct-palette-copy-consumer")
            ];
            levels[index] = new Level(index, $"level_{index:D2}", group, selector, mapIndex, descriptor,
                Convert.ToHexStringLower(raw), width, height, grid, pointerOffset, far,
                Array.AsReadOnly(chunks), dictionary, Array.AsReadOnly(uploads),
                Array.AsReadOnly(referencedTransfers), palette, Hash(tiles[index]), Hash(attributes[index]),
                Array.AsReadOnly(evidence));
        }

        return new GbcThps2LevelCatalog(snapshot, levels, tiles, attributes, tables, nullDescriptors);
    }

    internal DecodedImage RenderTerrainDiagnostic(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return GetLevel(index).Group == 0
            ? _terrainGrid.Value.RenderDiagnostic(index, token)
            : _heightProfiles.Value.RenderDiagnostic(index, token);
    }

    public DecodedImage RenderBackground(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(index);
        var vram = new byte[16384];
        foreach (var upload in level.Uploads)
        {
            token.ThrowIfCancellationRequested();
            _rom.AsSpan(upload.Source.RomOffset, upload.Source.Bytes).CopyTo(
                vram.AsSpan(upload.VramBank * 8192 + upload.VramAddress - 0x8000));
        }

        return GbcGraphics.RenderTilemap(vram, _tiles[index], _attributes[index],
            _rom.AsSpan(level.Palette.Source.RomOffset, 64), level.WidthTiles, level.HeightTiles, false);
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
            foreach (var upload in level.Uploads)
            {
                token.ThrowIfCancellationRequested();
                _rom.AsSpan(upload.Source.RomOffset, upload.Source.Bytes)
                    .CopyTo(prepared.AsSpan(upload.VramBank * 8192 + upload.VramAddress - 0x8000));
            }
            _rom.AsSpan(level.Palette.Source.RomOffset, 64).CopyTo(prepared.AsSpan(16384, 64));
            token.ThrowIfCancellationRequested();
            _regionMemory[level.Index] = prepared;
            return prepared;
        }
    }

    public byte[] ReadDescriptor(int index)
    {
        return _rom.AsSpan(GetLevel(index).DescriptorOffset, 8).ToArray();
    }

    public byte[] ReadTileIndices(int index)
    {
        GetLevel(index);
        return (byte[])_tiles[index].Clone();
    }

    public byte[] ReadAttributes(int index)
    {
        GetLevel(index);
        return (byte[])_attributes[index].Clone();
    }

    public byte[] ReadChunkGrid(int index)
    {
        return ReadSource(GetLevel(index).Grid);
    }

    public byte[] ReadChunkFarPointers(int index)
    {
        return ReadSource(GetLevel(index).ChunkFarPointers);
    }

    public byte[] ReadMetatilePrefix(int index)
    {
        return ReadSource(GetLevel(index).MetatileDictionary.Source);
    }

    public byte[] ReadPalette(int index)
    {
        return ReadSource(GetLevel(index).Palette.Source);
    }

    public byte[] ReadChunk(int index, int chunkIndex)
    {
        var chunks = GetLevel(index).Chunks;
        if ((uint)chunkIndex >= (uint)chunks.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkIndex));
        }

        return ReadSource(chunks[chunkIndex].Source);
    }

    /// <summary>Order is the upload order within this level, including final common transfer9.</summary>
    public byte[] ReadTransferSource(int index, int order)
    {
        var uploads = GetLevel(index).Uploads;
        if ((uint)order >= (uint)uploads.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(order));
        }

        return ReadSource(uploads[order].Source);
    }

    public byte[] ReadSource(Source source)
    {
        var actual = ReadRegion(_rom, source.Bank, source.Address, source.Bytes);
        if (actual != source)
        {
            throw new ArgumentException("Source metadata does not match this cartridge", nameof(source));
        }

        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private Level GetLevel(int index)
    {
        if ((uint)index >= LevelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return Levels[index];
    }

    private static SelectorTable Table(byte[] rom, string role, int offset, int stride, int count)
    {
        return new SelectorTable(role, RegionAt(rom, offset, stride * count), stride, count);
    }

    private static NullDescriptor Null(byte[] rom, int group, int offset)
    {
        var hex = Convert.ToHexStringLower(rom.AsSpan(offset, 8));
        if (hex != "0101000001000001")
        {
            throw new InvalidDataException("Unexpected THPS2 null scrolling descriptor");
        }

        return new NullDescriptor(group, 0, RegionAt(rom, offset, 8), hex);
    }

    private static SourceEvidence Excerpt(byte[] rom, int offset, int size, string role)
    {
        return new SourceEvidence(role, offset, Convert.ToHexStringLower(rom.AsSpan(offset, size)),
            Hash(rom.AsSpan(offset, size)));
    }

    private static Source RegionAt(byte[] rom, int offset, int size)
    {
        return ReadRegion(rom, (byte)(offset / 16384), (ushort)(offset < 16384 ? offset : offset % 16384 + 0x4000),
            size);
    }

    private static Source ReadRegion(byte[] rom, byte bank, ushort address, int size)
    {
        if (bank >= 128 || size <= 0 || (bank == 0
                ? address >= 0x4000 || address + (long)size > 0x4000
                : address < 0x4000 || address + (long)size > 0x8000))
        {
            throw new InvalidDataException("THPS2 source exceeds its ROM bank bounds");
        }

        var offset = bank == 0 ? address : bank * 16384 + address - 0x4000;
        return new Source(bank, address, offset, size, Hash(rom.AsSpan(offset, size)));
    }

    private static Upload ReadUpload(byte[] rom, int order, int index)
    {
        if ((uint)index >= 119)
        {
            throw new InvalidDataException("THPS2 transfer selector exceeds its table");
        }

        var descriptor = 0x1f1ec + index * 6;
        var raw = rom.AsSpan(descriptor, 6);
        var size = raw[0] * 16;
        var destination = U16(raw, 4);
        if (destination < 0x8000 || destination + size > 0x9800)
        {
            throw new InvalidDataException("THPS2 level graphics upload exceeds the tile allocation");
        }

        var source = ReadRegion(rom, (byte)(raw[1] & 127), U16(raw, 2), size);
        if (source.Bank == 0)
        {
            throw new InvalidDataException("THPS2 level transfer has an unexpected source bank");
        }

        return new Upload(order, index, descriptor, Convert.ToHexStringLower(raw), source, raw[1] >> 7, destination);
    }

    private static int[] ValidateTileOwners(byte[] tiles, byte[] attributes, Upload[] uploads)
    {
        var owners = Enumerable.Repeat(-1, 16384).ToArray();
        foreach (var upload in uploads)
        {
            Array.Fill(owners, upload.TransferIndex, upload.VramBank * 8192 + upload.VramAddress - 0x8000,
                upload.Source.Bytes);
        }

        var referenced = new SortedSet<int>();
        for (var cell = 0; cell < tiles.Length; cell++)
        {
            var at = ((attributes[cell] & 8) != 0 ? 8192 : 0) + 4096 + unchecked((sbyte)tiles[cell]) * 16;
            var owner = owners[at];
            if (owner < 0)
            {
                throw new InvalidDataException("THPS2 scrolling tile has no source owner");
            }

            for (var part = 1; part < 16; part++)
            {
                if (owners[at + part] != owner)
                {
                    throw new InvalidDataException("THPS2 scrolling tile has incomplete source ownership");
                }
            }

            referenced.Add(owner);
        }

        return referenced.ToArray();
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

    public sealed record SourceEvidence(string Role, int RomOffset, string Hex, string Sha256);

    public sealed record SelectorTable(string Role, Source Source, int RecordBytes, int RecordCount);

    public sealed record NullDescriptor(int Group, int MapIndex, Source Source, string Hex)
    {
        public string Status => "nullDescriptor; no source background inferred";
    }

    public sealed record Chunk(
        int Index,
        int PointerOffset,
        string PointerHex,
        Source Source,
        IReadOnlyList<ushort> MetatileIndices);

    public sealed record DictionarySource(
        Source Source,
        int ReferencedPrefixRecords,
        IReadOnlyList<int> ReferencedIndices,
        IReadOnlyList<int> UnreferencedIndicesWithinPrefix)
    {
        public int RecordBytes => 8;
        public string ExtentEvidence => DictionaryExtentPolicy;
    }

    public sealed record Upload(
        int Order,
        int TransferIndex,
        int DescriptorOffset,
        string DescriptorHex,
        Source Source,
        int VramBank,
        ushort VramAddress);

    public sealed record PaletteOwner(
        int Index,
        int SelectorOffset,
        int PointerOffset,
        Source Source,
        int ObjectPaletteIndex)
    {
        public string ObjectPalettePolicy =>
            "Selector2 refers to runtime C136, composed from character and clothing sources at 1CEA..1D34; no static object palette ownership inferred";

        public string ColorPolicy =>
            "Raw source palette copied by C=81 at 004:4642 ->46FA; separate fade repacking is not applied";
    }

    public sealed record Level(
        int Index,
        string Name,
        int Group,
        int StageSelector,
        int MapIndex,
        int DescriptorOffset,
        string DescriptorHex,
        int WidthChunks,
        int HeightChunks,
        Source Grid,
        int ChunkPointerOffset,
        Source ChunkFarPointers,
        IReadOnlyList<Chunk> Chunks,
        DictionarySource MetatileDictionary,
        IReadOnlyList<Upload> Uploads,
        IReadOnlyList<int> ReferencedTransferIndices,
        PaletteOwner Palette,
        string TilesSha256,
        string AttributesSha256,
        IReadOnlyList<SourceEvidence> Evidence)
    {
        public int WidthTiles => WidthChunks * 32;
        public int HeightTiles => HeightChunks * 32;
        public int PixelWidth => WidthTiles * 8;
        public int PixelHeight => HeightTiles * 8;
        public byte MapMode => 1;
        public byte DestinationSelector => 0;
        public byte TileNumberAddend => 0;
    }
}
