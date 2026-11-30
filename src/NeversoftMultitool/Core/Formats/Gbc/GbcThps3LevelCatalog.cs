using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Initial gameplay backgrounds and raw collision/conditional-placement data
///     selected by the verified THPS3 CGB level loader at 000:2E68. Nine selectors
///     are bounded by the native menu at 001:5D46; descriptors are 40 bytes at 3610.
///     Dictionary extents are the prefixes required by authored logical map indices.
///     Explicit supplied maps can also be rendered within the same source bounds.
///     Map mutation, live sprites, object scripts and collision simulation are
///     outside this catalog. Source evidence: tools/research/gbc/THPS3-LEVELS.md.
/// </summary>
public sealed class GbcThps3LevelCatalog
{
    public const string SupportedSha256 = GbcThps3BitmapCatalog.SupportedSha256;
    public const int LevelCount = 9;
    public const int StreamCount = 8;

    public const string RasterPolicy =
        "Initial authored gameplay background; 16x16 metatiles, native flips, signed CGB tile addressing and RGB555 palette before live palette effects, object/HUD composition or map mutation";

    public const string CollisionPolicy =
        "Raw four-cell shape/plane dictionary and source-native diagnostic tiles; active-plane tests, special classes and movement behavior require the native collision consumers and are not a collision simulation";

    public const string DictionaryExtentPolicy =
        "Prefix through the maximum index referenced by the initial logical map; trailing unreferenced allocation remains unresolved";

    private const int DescriptorBase = 0x3610;
    private const int DescriptorBytes = 40;
    private const int CollisionMaskOffset = 0x3ab4;
    private const int CollisionMaskBytes = 62 * 16;
    private const int CollisionPaletteOffset = 0x35bd;
    private readonly byte[][] _collisionMaps;
    private readonly byte[][][] _decoded;
    private readonly byte[] _rom;
    private readonly ushort[][] _visualMaps;

    /// <summary>Serializes bounded first preparation without publishing a canceled or incomplete level snapshot.</summary>
    private readonly object _regionPreparationGate = new();

    /// <summary>Retains at most one sixteen-KiB VRAM plus sixty-four-byte palette snapshot for each fixed catalog level.</summary>
    private readonly byte[]?[] _regionMemory = new byte[LevelCount][];

    private GbcThps3LevelCatalog(byte[] rom, byte[][][] decoded, ushort[][] visualMaps,
        byte[][] collisionMaps, Level[] levels)
    {
        _rom = rom;
        _decoded = decoded;
        _visualMaps = visualMaps;
        _collisionMaps = collisionMaps;
        Levels = Array.AsReadOnly(levels);
        CollisionMasks = ReadSource(rom, null, 0, CollisionMaskOffset, CollisionMaskBytes);
        CollisionDiagnosticPalette = ReadSource(rom, null, 0, CollisionPaletteOffset, 64);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Level> Levels { get; }
    public Source CollisionMasks { get; }
    public Source CollisionDiagnosticPalette { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps3BitmapCatalog.IsSupported(rom);
    }

    public static GbcThps3LevelCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        var names = ReadNames(snapshot);
        var levels = new Level[LevelCount];
        var decoded = new byte[LevelCount][][];
        var visualMaps = new ushort[LevelCount][];
        var collisionMaps = new byte[LevelCount][];
        string[] roles =
        [
            "tilesVram0", "tilesVram1", "visualMapLow0", "visualMapHigh0",
            "visualMapLow1", "visualMapHigh1", "collisionMap0", "collisionMap1"
        ];
        for (var index = 0; index < LevelCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var descriptor = DescriptorBase + index * DescriptorBytes;
            var tileCount = U16(snapshot, descriptor);
            var height = U16(snapshot, descriptor + 2);
            var width = U16(snapshot, descriptor + 4);
            if (tileCount is < 256 or > 384 || width == 0 || height == 0 || (long)width * height > 8192)
            {
                throw new InvalidDataException("Unexpected THPS3 GBC level dimensions or tile allocation");
            }

            var streams = new StreamSource[StreamCount];
            decoded[index] = new byte[StreamCount][];
            for (var slot = 0; slot < StreamCount; slot++)
            {
                var field = descriptor + 9 + slot * 3;
                var (bank, address) = ReadPointer(snapshot, field);
                var offset = bank * 16384 + address - 0x4000;
                var result = GbcThps3Compression.Decompress(snapshot.AsSpan(offset, 0x8000 - address), 4096, token);
                var expectedBytes = slot == 1 ? (tileCount - 256) * 16 : 4096;
                if (result.Data.Length != expectedBytes)
                {
                    throw new InvalidDataException("THPS3 GBC level stream does not match its native upload extent");
                }

                decoded[index][slot] = result.Data;
                streams[slot] = new StreamSource(slot, roles[slot], slot < 2 ? 7 : slot, 0xd000, field,
                    bank, address, offset, result.ConsumedBytes, result.Data.Length,
                    Hash(snapshot.AsSpan(offset, result.ConsumedBytes)), Hash(result.Data),
                    result.LiteralCount, result.ShortCopyCount, result.LongCopyCount, result.ExtendedCopyCount);
            }

            var cells = width * height;
            visualMaps[index] = new ushort[cells];
            collisionMaps[index] = new byte[cells];
            for (var cell = 0; cell < cells; cell++)
            {
                var part = cell / 4096;
                var position = cell % 4096;
                visualMaps[index][cell] = (ushort)(decoded[index][2 + part * 2][position]
                                                   | (decoded[index][3 + part * 2][position] << 8));
                collisionMaps[index][cell] = decoded[index][6 + part][position];
            }

            var visualDictionary = ReadDictionary(snapshot, descriptor + 33,
                visualMaps[index].Select(value => value & 0x7ff));
            var collisionDictionary = ReadDictionary(snapshot, descriptor + 36,
                collisionMaps[index].Select(value => (int)value));
            ValidateReferencedTiles(snapshot, visualDictionary, visualMaps[index].Select(value => value & 0x7ff),
                256, tileCount - 256);
            ValidateReferencedTiles(snapshot, collisionDictionary, collisionMaps[index].Select(value => (int)value), 62,
                0);
            var (paletteBank, paletteAddress) = ReadPointer(snapshot, descriptor + 6);
            var palette = ReadSource(snapshot, descriptor + 6, paletteBank, paletteAddress, 64);
            var name = names[index];
            levels[index] = new Level(index, name.Name, name.MenuIndex, name.MenuRecordOffset, name.Source,
                descriptor, Convert.ToHexStringLower(snapshot.AsSpan(descriptor, DescriptorBytes)),
                snapshot[descriptor + 39], tileCount, width, height, Array.AsReadOnly(streams),
                palette, visualDictionary, collisionDictionary, ReadSetup(snapshot, index));
        }

        return new GbcThps3LevelCatalog(snapshot, decoded, visualMaps, collisionMaps, levels);
    }

    public DecodedImage RenderBackground(int index, CancellationToken token = default)
    {
        return Render(index, false, token);
    }

    internal DecodedImage RenderBackgroundTileState(int levelIndex, int stateIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var replacement = GbcThps3TileStates.Payload(_rom, levelIndex, stateIndex);
        return RenderMaps(levelIndex, false, _visualMaps[levelIndex], [], token, replacement);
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
        => RenderBackgroundRegion(levelIndex, left, top, width, height, destination, token, []);

    internal void RenderBackgroundTileStateRegion(int levelIndex, int stateIndex, int left, int top, int width,
        int height, Memory<byte> destination, CancellationToken token)
        => RenderBackgroundRegion(levelIndex, left, top, width, height, destination, token,
            GbcThps3TileStates.Payload(_rom, levelIndex, stateIndex));

    private void RenderBackgroundRegion(int levelIndex, int left, int top, int width, int height,
        Memory<byte> destination, CancellationToken token, ReadOnlySpan<byte> replacement)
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
                var mapIndex = row / 2 * level.WidthMetatiles + column / 2;
                var value = _visualMaps[levelIndex][mapIndex];
                var record = value & 0x7ff;
                var flipX = (value & 0x2000) != 0;
                var flipY = (value & 0x4000) != 0;
                var corner = (row & 1) * 2 + (column & 1);
                var sourceCorner = corner ^ (flipX ? 1 : 0) ^ (flipY ? 2 : 0);
                var source = level.VisualDictionary.Source.RomOffset + record * 8 + sourceCorner * 2;
                var tile = _rom[source];
                var attributes = (byte)(_rom[source + 1] ^ (flipX ? 32 : 0) ^ (flipY ? 64 : 0));
                var offset = ((attributes & 8) != 0 ? 8192 : 0)
                             + 4096 + unchecked((sbyte)tile) * 16;
                var replacementOffset = offset - GbcThps3TileStates.Destination;
                var tileBytes = (uint)replacementOffset < replacement.Length
                    ? replacement.Slice(replacementOffset, 16)
                    : prepared.AsSpan(offset, 16);
                GbcGraphics.DecodeCell(tileBytes,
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
            for (var bank = 0; bank < 2; bank++)
            {
                var tiles = _decoded[level.Index][bank].AsSpan();
                for (var tile = 0; tile < tiles.Length / 16; tile++)
                {
                    token.ThrowIfCancellationRequested();
                    var offset = bank * 8192 + (tile < 128 ? 4096 + tile * 16 : 2048 + (tile - 128) * 16);
                    tiles.Slice(tile * 16, 16).CopyTo(prepared.AsSpan(offset, 16));
                }
            }
            _rom.AsSpan(level.Palette.RomOffset, 64).CopyTo(prepared.AsSpan(16384, 64));
            token.ThrowIfCancellationRequested();
            _regionMemory[level.Index] = prepared;
            return prepared;
        }
    }

    /// <summary>Matches the representation selected by native diagnostic mode 3554; not a collision simulation.</summary>
    public DecodedImage RenderCollisionDiagnostic(int index, CancellationToken token = default)
    {
        return Render(index, true, token);
    }

    /// <summary>Renders supplied logical map words using this level's owned dictionary, tiles and authored palette.</summary>
    public DecodedImage RenderBackgroundFromMap(int index, ReadOnlySpan<ushort> visualMap,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(index);
        if (visualMap.Length != level.WidthMetatiles * level.HeightMetatiles)
            throw new ArgumentException("Visual map must contain this level's complete logical extent", nameof(visualMap));
        var owned = visualMap.ToArray();
        ValidateMapReferences(level.VisualDictionary, owned.Select(value => value & 0x7FF),
            256, level.TileCount - 256, token);
        return RenderMaps(index, false, owned, [], token);
    }

    /// <summary>Renders supplied logical collision indices with the original diagnostic tiles and palette.</summary>
    public DecodedImage RenderCollisionDiagnosticFromMap(int index, ReadOnlySpan<byte> collisionMap,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(index);
        if (collisionMap.Length != level.WidthMetatiles * level.HeightMetatiles)
            throw new ArgumentException("Collision map must contain this level's complete logical extent", nameof(collisionMap));
        var owned = collisionMap.ToArray();
        ValidateMapReferences(level.CollisionDictionary, owned.Select(value => (int)value), 62, 0, token);
        return RenderMaps(index, true, [], owned, token);
    }

    private void ValidateMapReferences(DictionarySource dictionary, IEnumerable<int> references,
        int bank0Tiles, int bank1Tiles, CancellationToken token)
    {
        var distinct = new HashSet<int>();
        foreach (var record in references)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)record >= dictionary.ReferencedPrefixRecords)
                throw new InvalidDataException("Supplied map references a record outside the owned dictionary prefix");
            distinct.Add(record);
        }
        ValidateReferencedTiles(_rom, dictionary, distinct, bank0Tiles, bank1Tiles);
    }

    private DecodedImage Render(int index, bool collision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        GetLevel(index);
        return RenderMaps(index, collision, _visualMaps[index], _collisionMaps[index], token);
    }

    private DecodedImage RenderMaps(int index, bool collision, ReadOnlySpan<ushort> visualMap,
        ReadOnlySpan<byte> collisionMap, CancellationToken token, ReadOnlySpan<byte> replacement = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(index);
        var vram = new byte[16384];
        for (var bank = 0; bank < (collision ? 1 : 2); bank++)
        {
            var tiles = collision
                ? _rom.AsSpan(CollisionMaskOffset, CollisionMaskBytes)
                : _decoded[index][bank].AsSpan();
            for (var tile = 0; tile < tiles.Length / 16; tile++)
            {
                var offset = bank * 8192 + (tile < 128 ? 4096 + tile * 16 : 2048 + (tile - 128) * 16);
                tiles.Slice(tile * 16, 16).CopyTo(vram.AsSpan(offset, 16));
            }
        }

        replacement.CopyTo(vram.AsSpan(GbcThps3TileStates.Destination));
        var widthTiles = level.WidthMetatiles * 2;
        var heightTiles = level.HeightMetatiles * 2;
        var map = new byte[widthTiles * heightTiles];
        var attributes = new byte[map.Length];
        var dictionary = (collision ? level.CollisionDictionary : level.VisualDictionary).Source;
        for (var cell = 0; cell < level.WidthMetatiles * level.HeightMetatiles; cell++)
        {
            if (cell % level.WidthMetatiles == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var value = collision ? collisionMap[cell] : visualMap[cell];
            var record = collision ? value : value & 0x7ff;
            var flipX = !collision && (value & 0x2000) != 0;
            var flipY = !collision && (value & 0x4000) != 0;
            var origin = cell / level.WidthMetatiles * 2 * widthTiles + cell % level.WidthMetatiles * 2;
            for (var corner = 0; corner < 4; corner++)
            {
                // Native 33B1/338C reorder quadrants and toggle each tile's flip.
                var sourceCorner = corner ^ (flipX ? 1 : 0) ^ (flipY ? 2 : 0);
                var source = dictionary.RomOffset + record * 8 + sourceCorner * 2;
                var destination = origin + corner / 2 * widthTiles + corner % 2;
                map[destination] = _rom[source];
                attributes[destination] = (byte)(_rom[source + 1] ^ (flipX ? 32 : 0) ^ (flipY ? 64 : 0));
            }
        }

        var palette = collision ? CollisionDiagnosticPalette : level.Palette;
        return GbcGraphics.RenderTilemap(vram, map, attributes, _rom.AsSpan(palette.RomOffset, palette.Bytes),
            widthTiles, heightTiles, false);
    }

    public byte[] ReadDecodedStream(int index, int slot)
    {
        GetStream(index, slot);
        return (byte[])_decoded[index][slot].Clone();
    }

    public byte[] ReadStoredStream(int index, int slot)
    {
        var stream = GetStream(index, slot);
        return _rom.AsSpan(stream.RomOffset, stream.StoredBytes).ToArray();
    }

    /// <summary>Logical row-major u16 map; retains native index/flip/unused high bits. Decoded streams also retain padding.</summary>
    public ushort[] ReadVisualMap(int index)
    {
        GetLevel(index);
        return (ushort[])_visualMaps[index].Clone();
    }

    public byte[] ReadCollisionMap(int index)
    {
        GetLevel(index);
        return (byte[])_collisionMaps[index].Clone();
    }

    public byte[] ReadVisualDictionary(int index)
    {
        return Read(GetLevel(index).VisualDictionary.Source);
    }

    public byte[] ReadCollisionDictionary(int index)
    {
        return Read(GetLevel(index).CollisionDictionary.Source);
    }

    public byte[] ReadPalette(int index)
    {
        return Read(GetLevel(index).Palette);
    }

    public byte[] ReadCollisionMasks()
    {
        return Read(CollisionMasks);
    }

    public byte[] ReadCollisionDiagnosticPalette()
    {
        return Read(CollisionDiagnosticPalette);
    }

    public byte[] ReadDescriptor(int index)
    {
        return _rom.AsSpan(GetLevel(index).DescriptorOffset, DescriptorBytes).ToArray();
    }

    public byte[] ReadSetup(int index)
    {
        var setup = GetLevel(index).Setup;
        return _rom.AsSpan(setup.RomOffset, setup.Bytes).ToArray();
    }

    private byte[] Read(Source source)
    {
        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private Level GetLevel(int index)
    {
        return index is >= 0 and < LevelCount
            ? Levels[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private StreamSource GetStream(int index, int slot)
    {
        return slot is >= 0 and < StreamCount
            ? GetLevel(index).Streams[slot]
            : throw new ArgumentOutOfRangeException(nameof(slot));
    }

    private static DictionarySource ReadDictionary(byte[] rom, int field, IEnumerable<int> indices)
    {
        var referenced = indices.ToHashSet();
        var count = referenced.Max() + 1;
        var (bank, address) = ReadPointer(rom, field);
        var source = ReadSource(rom, field, bank, address, checked(count * 8));
        return new DictionarySource(source, count, referenced.Count,
            Array.AsReadOnly(Enumerable.Range(0, count).Where(value => !referenced.Contains(value)).ToArray()));
    }

    private static void ValidateReferencedTiles(byte[] rom, DictionarySource dictionary,
        IEnumerable<int> references, int bank0Tiles, int bank1Tiles)
    {
        foreach (var index in references.Distinct())
        {
            for (var corner = 0; corner < 4; corner++)
            {
                var offset = dictionary.Source.RomOffset + index * 8 + corner * 2;
                var count = (rom[offset + 1] & 8) == 0 ? bank0Tiles : bank1Tiles;
                if (rom[offset] >= count)
                {
                    throw new InvalidDataException(
                        "THPS3 GBC level dictionary requires tile data not uploaded by this loader");
                }
            }
        }
    }

    private static Setup ReadSetup(byte[] rom, int index)
    {
        var pointer = 0x2c4c + index * 2;
        var offset = U16(rom, pointer);
        if (offset < 0x2c5e || offset > 0x2e68 - 34 || rom[offset] != index)
        {
            throw new InvalidDataException("THPS3 GBC setup pointer is outside the authored region");
        }

        var cursor = offset + 33;
        var records = new List<Placement>();
        while (cursor < 0x2e68 && rom[cursor] != 255)
        {
            if (cursor + 6 > 0x2e68)
            {
                throw new InvalidDataException("THPS3 GBC placement crosses its source region");
            }

            records.Add(new Placement(cursor, Convert.ToHexStringLower(rom.AsSpan(cursor, 6)), rom[cursor],
                rom[cursor + 1],
                U16(rom, cursor + 2), U16(rom, cursor + 4)));
            cursor += 6;
        }

        if (cursor >= 0x2e68)
        {
            throw new InvalidDataException("THPS3 GBC placements have no source terminator");
        }

        return new Setup(pointer, offset, cursor + 1 - offset, Convert.ToHexStringLower(rom.AsSpan(offset, 33)),
            U16(rom, offset + 1), U16(rom, offset + 3), records.AsReadOnly(), cursor);
    }

    private static (string Name, int MenuIndex, int MenuRecordOffset, Source Source)[] ReadNames(byte[] rom)
    {
        var names = new (string Name, int MenuIndex, int MenuRecordOffset, Source Source)[LevelCount];
        var seen = new HashSet<int>();
        for (var menu = 0; menu < LevelCount; menu++)
        {
            var offset = 0x7709 + menu * 18;
            var index = rom[offset];
            if (index >= LevelCount || !seen.Add(index))
            {
                throw new InvalidDataException("Invalid THPS3 GBC menu selector");
            }

            var address = U16(rom, offset + 1);
            if (address is < 0x4000 or >= 0x8000)
            {
                throw new InvalidDataException("Invalid THPS3 GBC level name pointer");
            }

            var available = Math.Min(64, 0x8000 - address);
            var bytes = rom.AsSpan(address, available);
            var size = bytes.IndexOf((byte)0);
            if (size <= 0 || bytes[..size].ContainsAnyExceptInRange((byte)32, (byte)126))
            {
                throw new InvalidDataException("THPS3 GBC level name is not bounded ASCII");
            }

            names[index] = (Encoding.ASCII.GetString(bytes[..size]), menu, offset,
                ReadSource(rom, offset + 1, 1, address, size + 1));
        }

        return names;
    }

    private static Source ReadSource(byte[] rom, int? field, byte bank, int address, int size)
    {
        var start = bank == 0 ? 0 : 0x4000;
        var end = bank == 0 ? 0x4000 : 0x8000;
        if (bank >= rom.Length / 16384 || size < 0 || address < start || address > end - size)
        {
            throw new InvalidDataException("THPS3 GBC source crosses its cartridge bank");
        }

        var offset = bank * 16384 + address - start;
        return new Source(field, bank, (ushort)address, offset, size, Hash(rom.AsSpan(offset, size)));
    }

    private static (byte Bank, ushort Address) ReadPointer(byte[] rom, int field)
    {
        var bank = rom[field];
        var address = U16(rom, field + 1);
        if (bank == 0 || bank >= rom.Length / 16384 || address is < 0x4000 or >= 0x8000)
        {
            throw new InvalidDataException("THPS3 GBC level pointer is outside its selected ROM bank");
        }

        return (bank, address);
    }

    private static ushort U16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record Source(
        int? DescriptorOffset,
        byte Bank,
        ushort Address,
        int RomOffset,
        int Bytes,
        string Sha256)
    {
        public int RomEndExclusive => RomOffset + Bytes;
    }

    public sealed record StreamSource(
        int Slot,
        string Role,
        int WramBank,
        int WramAddress,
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
        int ExtendedCopyCount)
    {
        public int RomEndExclusive => RomOffset + StoredBytes;
    }

    public sealed record DictionarySource(
        Source Source,
        int ReferencedPrefixRecords,
        int ReferencedDistinctRecords,
        IReadOnlyList<int> UnreferencedIndicesWithinPrefix)
    {
        public int RecordBytes => 8;
        public string ExtentEvidence => DictionaryExtentPolicy;
    }

    public sealed record Placement(
        int RomOffset,
        string RawHex,
        byte SelectorByte,
        byte VariantByte,
        ushort XStored,
        ushort YStored);

    public sealed record Setup(
        int PointerTableOffset,
        int RomOffset,
        int Bytes,
        string Header33Hex,
        ushort SpawnXStored,
        ushort SpawnYStoredBeforeAdd13,
        IReadOnlyList<Placement> Placements,
        int TerminatorOffset)
    {
        public string Applicability =>
            "Six-byte records consumed by 2B3E/2BCA only when D4B7 is nonzero; other level object scripts remain unresolved";
    }

    public sealed record Level(
        int Index,
        string Name,
        int MenuIndex,
        int MenuRecordOffset,
        Source NameSource,
        int DescriptorOffset,
        string DescriptorHex,
        byte UnconsumedByte39,
        int TileCount,
        int WidthMetatiles,
        int HeightMetatiles,
        IReadOnlyList<StreamSource> Streams,
        Source Palette,
        DictionarySource VisualDictionary,
        DictionarySource CollisionDictionary,
        Setup Setup)
    {
        public int PixelWidth => WidthMetatiles * 16;
        public int PixelHeight => HeightMetatiles * 16;
    }
}
