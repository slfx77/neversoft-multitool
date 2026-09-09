using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Source-owned ordinary THPS2 CGB image layers. The static map table ends at
///     8:6A3D, before two separate scrolling tables. Live text, sprites, palette
///     fades and the cycle-timed high-color renderer are outside these layers.
/// </summary>
public sealed partial class GbcThps2ScreenCatalog
{
    public const string SupportedSha256 = "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3";
    public const int MapCount = 45;
    public const int TransferCount = 119;
    public const int PaletteCount = 42;
    public const int CompressedSelectorCount = 17;

    // Raster policy: Authored ordinary CGB image rectangle, signed tile addressing, ordered source-owned
    // uploads, explicit native attribute overrides and RGB555 palette before live fades or scene overlays;
    // scrolling and cycle-timed high-color images remain unsupported

    private const int RomBytes = 2097152;
    private const int MapTable = 0x228D5;
    private const int TransferTable = 0x1F1EC;
    private const int PaletteTable = 0x10728;
    private const int CompressedTable = 0x1F4B6;
    private readonly byte[][] _attributes;
    private readonly Dictionary<int, byte[]> _decoded;
    private readonly byte[] _rom;
    private readonly Dictionary<int, Screen> _screensByMap;
    private readonly byte[][] _tiles;

    private GbcThps2ScreenCatalog(byte[] rom, Map[] maps, byte[][] tiles, byte[][] attributes,
        Palette[] palettes, CompressedResource[] resources, Dictionary<int, byte[]> decoded, Screen[] screens)
    {
        _rom = rom;
        _tiles = tiles;
        _attributes = attributes;
        _decoded = decoded;
        Maps = Array.AsReadOnly(maps);
        Palettes = Array.AsReadOnly(palettes);
        CompressedResources = Array.AsReadOnly(resources);
        Screens = Array.AsReadOnly(screens);
        _screensByMap = screens.ToDictionary(screen => screen.MapIndex);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Map> Maps { get; }
    public IReadOnlyList<Palette> Palettes { get; }

    /// <summary>Only source-bound compressed selectors 0 and 3; not an inferred image catalog for all 17 selectors.</summary>
    public IReadOnlyList<CompressedResource> CompressedResources { get; }

    public IReadOnlyList<Screen> Screens { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length == RomBytes && Hash(rom) == SupportedSha256;
    }

    public static GbcThps2ScreenCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS2 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        var maps = new Map[MapCount];
        var tiles = new byte[MapCount][];
        var attributes = new byte[MapCount][];
        for (var index = 0; index < MapCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = MapTable + index * 8;
            var source = snapshot.AsSpan(offset, 8);
            var mapAddress = U16(source, 1);
            var blockAddress = U16(source, 4);
            var shape = source[7];
            tiles[index] = [];
            attributes[index] = [];
            if (mapAddress == 0 && blockAddress == 0)
            {
                maps[index] = new Map(index, offset, Convert.ToHexStringLower(source), source[0], source[3],
                    mapAddress, source[6], blockAddress, shape, 0, 0, 0, 0, null, 0, null, null, null, null, 0,
                    "nullDescriptor; no ROM rectangle or graphics ownership inferred");
                continue;
            }

            if (shape >= 6)
            {
                throw new InvalidDataException("THPS2 static map dimension selector is outside its table");
            }

            var dimensions = snapshot.AsSpan(0x22A9D + shape * 4, 4);
            int height = dimensions[0], width = dimensions[1], y = dimensions[2], x = dimensions[3];
            if (width == 0 || height == 0 || width % 2 != 0 || height % 2 != 0 || x + width > 32 || y + height > 32)
            {
                throw new InvalidDataException("THPS2 static map rectangle exceeds native tilemap bounds");
            }

            var blocks = width * height / 4;
            var mapOffset = ResolveRomOffset(source[3], mapAddress, blocks * 2);
            var blockOffset = ResolveRomOffset(source[6], blockAddress, 8);
            var mapBytes = snapshot.AsSpan(mapOffset, blocks * 2);
            tiles[index] = new byte[width * height];
            attributes[index] = new byte[width * height];
            var blockExtent = 0;
            for (var block = 0; block < blocks; block++)
            {
                var blockIndex = mapBytes[block] | (mapBytes[blocks + block] << 8);
                blockExtent = Math.Max(blockExtent, (blockIndex + 1) * 8);
                ResolveRomOffset(source[6], blockAddress, blockExtent);
                var data = snapshot.AsSpan(blockOffset + blockIndex * 8, 8);
                for (var corner = 0; corner < 4; corner++)
                {
                    var target = (block / (width / 2) * 2 + corner / 2) * width + block % (width / 2) * 2 + corner % 2;
                    attributes[index][target] = data[corner * 2];
                    tiles[index][target] = data[corner * 2 + 1];
                }
            }

            maps[index] = new Map(index, offset, Convert.ToHexStringLower(source), source[0], source[3],
                mapAddress, source[6], blockAddress, shape, width, height, x, y, mapOffset, blocks * 2,
                Hash(mapBytes), Hash(tiles[index]), Hash(attributes[index]), blockOffset, blockExtent,
                "romRectangle; graphics ownership unresolved");
        }

        var palettes = Enumerable.Range(0, PaletteCount).Select(index => ReadPaletteRecord(snapshot, index)).ToArray();
        var decoded = new Dictionary<int, byte[]>();
        CompressedResource[] resources = [ReadCompressed(snapshot, 0, decoded, token), ReadCompressed(snapshot, 3, decoded, token)];
        var screens = new List<Screen>();
        foreach (var binding in ReadOwnerBindings(snapshot).OrderBy(binding => binding.MapIndex))
        {
            token.ThrowIfCancellationRequested();
            var effective = EffectiveAttributes(attributes[binding.MapIndex], binding.AttributeOverride);
            var context = ReadContext(snapshot, tiles[binding.MapIndex], effective, binding, palettes, resources, decoded);
            screens.Add(new Screen(binding.MapIndex, $"screen_{binding.MapIndex:D2}", binding.MapCommand, binding.TransferCommand,
                binding.PaletteCommand, binding.Addend, binding.Destination, binding.Mode, binding.AttributeOverride,
                Hash(effective), binding.Layer,
                Array.AsReadOnly(context.Uploads.Select(upload => upload.Transfer).ToArray()),
                context.Uploads, context.ReferencedTransferIndices, context.Palette,
                Array.AsReadOnly<SelectorContext>([context])));
            maps[binding.MapIndex] = maps[binding.MapIndex] with
            {
                Status = "sourceBoundImageLayer; live scene overlays excluded"
            };
        }

        return new GbcThps2ScreenCatalog(snapshot, maps, tiles, attributes, palettes, resources, decoded,
            screens.ToArray());
    }

    public Image<Rgba32> Render(int mapIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var screen = GetScreen(mapIndex);
        var map = Maps[mapIndex];
        var vram = new byte[16384];
        foreach (var transfer in screen.Uploads.Select(static upload => upload.Transfer))
        {
            TransferBytes(_rom, _decoded, transfer)
                .CopyTo(vram.AsSpan(transfer.VramBank * 8192 + transfer.VramAddress - 0x8000));
        }

        var tiles = ReadTileIndices(mapIndex);
        for (var index = 0; index < tiles.Length; index++)
        {
            tiles[index] = unchecked((byte)(tiles[index] + screen.TileNumberAddend));
        }

        token.ThrowIfCancellationRequested();
        return GbcGraphics.RenderTilemap(vram, tiles, ReadEffectiveAttributes(mapIndex), ReadPalette(mapIndex),
            map.WidthTiles, map.HeightTiles, false);
    }

    public byte[] ReadTileIndices(int mapIndex)
    {
        return (byte[])_tiles[GetMap(mapIndex).Index].Clone();
    }

    public byte[] ReadAttributes(int mapIndex)
    {
        return (byte[])_attributes[GetMap(mapIndex).Index].Clone();
    }

    public byte[] ReadEffectiveAttributes(int mapIndex)
    {
        return EffectiveAttributes(_attributes[GetMap(mapIndex).Index], GetScreen(mapIndex).AttributeOverride);
    }

    public byte[] ReadMapDescriptor(int mapIndex)
    {
        return _rom.AsSpan(GetMap(mapIndex).DescriptorOffset, 8).ToArray();
    }

    public byte[] ReadMapSource(int mapIndex)
    {
        var map = GetMap(mapIndex);
        return map.MapRomOffset is { } offset ? _rom.AsSpan(offset, map.MapBytes).ToArray() : [];
    }

    /// <summary>Prefix through the highest referenced metatile; not an inferred complete resource extent.</summary>
    public byte[] ReadMetatileSource(int mapIndex)
    {
        var map = GetMap(mapIndex);
        return map.MetatileRomOffset is { } offset ? _rom.AsSpan(offset, map.MetatileBytes).ToArray() : [];
    }

    public byte[] ReadPalette(int mapIndex)
    {
        return ReadPaletteSource(GetScreen(mapIndex).Palette.Index);
    }

    public byte[] ReadPaletteSource(int paletteIndex)
    {
        if (paletteIndex is < 0 or >= PaletteCount)
        {
            throw new ArgumentOutOfRangeException(nameof(paletteIndex));
        }

        var offset = Palettes[paletteIndex].RomOffset ??
                     throw new InvalidDataException("THPS2 palette is supplied by runtime memory");
        return _rom.AsSpan(offset, 64).ToArray();
    }

    /// <summary>Exact uploaded bytes, decoded for WRAM-backed transfers. Use ReadCompressedSource for encoded ROM bytes.</summary>
    public byte[] ReadTransferSource(int mapIndex, int transferIndex)
    {
        var transfer = GetScreen(mapIndex).Transfers.FirstOrDefault(item => item.Index == transferIndex)
                       ?? throw new ArgumentOutOfRangeException(nameof(transferIndex));
        return TransferBytes(_rom, _decoded, transfer).ToArray();
    }

    /// <summary>Exact bytes for one upload in its native order, including repeated descriptor uses if later cataloged.</summary>
    public byte[] ReadUploadSource(int mapIndex, int uploadOrder)
    {
        var uploads = GetScreen(mapIndex).Uploads;
        if ((uint)uploadOrder >= (uint)uploads.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(uploadOrder));
        }

        return TransferBytes(_rom, _decoded, uploads[uploadOrder].Transfer).ToArray();
    }

    public byte[] ReadCompressedSource(int selector)
    {
        var resource = GetCompressed(selector);
        return _rom.AsSpan(resource.RomOffset, resource.StoredBytes).ToArray();
    }

    public byte[] ReadCompressedDecoded(int selector)
    {
        return (byte[])_decoded[GetCompressed(selector).Index].Clone();
    }

    private Map GetMap(int index)
    {
        return index is >= 0 and < MapCount ? Maps[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private Screen GetScreen(int mapIndex)
    {
        GetMap(mapIndex);
        return _screensByMap.TryGetValue(mapIndex, out var screen)
            ? screen
            : throw new InvalidDataException("THPS2 map has no source-proven graphics and palette owner");
    }

    private CompressedResource GetCompressed(int selector)
    {
        return CompressedResources.FirstOrDefault(item => item.Index == selector)
               ?? throw new ArgumentOutOfRangeException(nameof(selector),
                   "Compressed selector has no bound ordinary image upload");
    }

    private static byte[] EffectiveAttributes(byte[] original, byte? value)
    {
        var result = (byte[])original.Clone();
        if (value is { } attribute)
        {
            Array.Fill(result, attribute);
        }

        return result;
    }

    private static ReadOnlySpan<byte> TransferBytes(byte[] rom, Dictionary<int, byte[]> decoded, Transfer transfer)
    {
        return transfer.CompressionSelector is { } selector
            ? decoded[selector].AsSpan(0, transfer.Bytes)
            : rom.AsSpan(transfer.RomOffset ?? throw new InvalidDataException("Missing ROM upload source"),
                transfer.Bytes);
    }

    private static Palette ReadPaletteRecord(byte[] rom, int index)
    {
        var offset = PaletteTable + index * 2;
        var address = U16(rom, offset);
        if (index == 2 && address == 0xC136)
        {
            return new Palette(index, offset, address, null, null);
        }

        var source = ResolveRomOffset(4, address, 64);
        return new Palette(index, offset, address, source, Hash(rom.AsSpan(source, 64)));
    }

    private static CompressedResource ReadCompressed(byte[] rom, int index, Dictionary<int, byte[]> decoded,
        CancellationToken token)
    {
        var offset = CompressedTable + index * 4;
        var source = rom.AsSpan(offset, 4);
        var requested = source[0] * 16;
        var address = U16(source, 2);
        var start = ResolveRomOffset(source[1], address, 2);
        var result = GbcThps2Compression.Decompress(rom.AsSpan(start, 0x8000 - address), requested, token);
        decoded.Add(index, result.Data);
        return new CompressedResource(index, offset, Convert.ToHexStringLower(source), source[1], address, start,
            result.ConsumedBytes, requested, result.Data.Length, result.HeaderValue, result.FinalTokenExtraBytes,
            Hash(rom.AsSpan(start, result.ConsumedBytes)), Hash(result.Data));
    }

    private static int ResolveRomOffset(byte bank, int address, int bytes)
    {
        if (bank is 0 or >= 128 || address < 0x4000 || bytes <= 0 || address > 0x8000 - bytes)
        {
            throw new InvalidDataException("THPS2 source range crosses its selected ROM bank");
        }

        return bank * 16384 + address - 0x4000;
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record Map(
        int Index,
        int DescriptorOffset,
        string DescriptorHex,
        byte UnusedPrefix,
        byte MapBank,
        ushort MapAddress,
        byte MetatileBank,
        ushort MetatileAddress,
        byte DimensionIndex,
        int WidthTiles,
        int HeightTiles,
        int XTiles,
        int YTiles,
        int? MapRomOffset,
        int MapBytes,
        string? MapSha256,
        string? TilesSha256,
        string? AttributesSha256,
        int? MetatileRomOffset,
        int MetatileBytes,
        string Status);

    public sealed record Transfer(
        int Index,
        int DescriptorOffset,
        string DescriptorHex,
        byte Bank,
        ushort Address,
        int? RomOffset,
        int Bytes,
        int VramBank,
        ushort VramAddress,
        string SourceKind,
        int? CompressionSelector,
        string Sha256);

    public sealed record Palette(int Index, int PointerOffset, ushort Address, int? RomOffset, string? Sha256);

    public sealed record CompressedResource(
        int Index,
        int DescriptorOffset,
        string DescriptorHex,
        byte Bank,
        ushort Address,
        int RomOffset,
        int StoredBytes,
        int RequestedBytes,
        int DecodedBytes,
        ushort HeaderValue,
        int FinalTokenExtraBytes,
        string StoredSha256,
        string DecodedSha256);

    public sealed record Upload(
        int Order,
        int? CommandOffset,
        int? CompressionCommandOffset,
        Transfer Transfer,
        CompressedResource? CompressedResource);

    public sealed record SourceEvidence(string Role, int RomOffset, string Hex);

    public sealed record SelectorContext(
        string Kind,
        int ScriptRootOffset,
        int? Selector,
        IReadOnlyList<int> TransferCommandOffsets,
        IReadOnlyList<SourceEvidence> Evidence,
        IReadOnlyList<Upload> Uploads,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        string ReferencedContentSha256);

    public sealed record Screen(
        int MapIndex,
        string Name,
        int? MapCommandOffset,
        int? TransferCommandOffset,
        int PaletteCommandOffset,
        byte TileNumberAddend,
        byte DestinationSelector,
        byte MapMode,
        byte? AttributeOverride,
        string EffectiveAttributesSha256,
        string Layer,
        IReadOnlyList<Transfer> Transfers,
        IReadOnlyList<Upload> Uploads,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        IReadOnlyList<SelectorContext> SelectorContexts);
}
