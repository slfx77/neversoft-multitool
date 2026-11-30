using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     THPS1's source-bound static CGB backgrounds. The 58-entry metatile table ends
///     where the separate scrolling-map table begins (7:4522, selected by 0CAF).
///     Only script-proven graphics/palette owners are renderable. Dynamic text,
///     sprites and live palette fades remain properties of the running scene.
/// </summary>
public sealed partial class GbcThps1ScreenCatalog
{
    public const string SupportedSha256 = "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c";
    public const int MapCount = 58;
    public const int TransferCount = 137;
    public const int PaletteCount = 70;

    public const string RasterPolicy =
        "Authored static CGB background rectangle, signed tile addressing, source-bound transfer owners and RGB555 palette before live fades, text or sprite overlays; no pixels outside the authored rectangle";

    private const int RomBytes = 1048576;
    private const int MapTable = 0x1C352;
    private const int TransferTable = 0x1C01C;
    private const int PaletteTable = 0x107B5;
    private readonly byte[][] _attributes;
    private readonly byte[] _rom;
    private readonly Dictionary<int, Screen> _screensByMap;
    private readonly byte[][] _tiles;

    private GbcThps1ScreenCatalog(byte[] rom, Map[] maps, byte[][] tiles, byte[][] attributes, Screen[] screens)
    {
        _rom = rom;
        _tiles = tiles;
        _attributes = attributes;
        Maps = Array.AsReadOnly(maps);
        Screens = Array.AsReadOnly(screens);
        _screensByMap = screens.ToDictionary(screen => screen.MapIndex);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Map> Maps { get; }
    public IReadOnlyList<Screen> Screens { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return rom.Length == RomBytes && Hash(rom) == SupportedSha256;
    }

    public static GbcThps1ScreenCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS1 GBC cartridge extent");
        }

        return TryLoad(rom, token) ?? throw new InvalidDataException("Unverified THPS1 GBC cartridge identity");
    }

    internal static GbcThps1ScreenCatalog? TryLoad(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            return null;
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            return null;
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
                    mapAddress, source[6], blockAddress, shape, 0, 0, 0, 0, null, 0, null, null, null,
                    "nullDescriptor; no ROM rectangle or graphics ownership inferred");
                continue;
            }

            if (shape > 3)
            {
                throw new InvalidDataException("THPS1 static map dimension selector is outside its table");
            }

            var dimensions = snapshot.AsSpan(0x1C591 + shape * 4, 4);
            int height = dimensions[0], width = dimensions[1], y = dimensions[2], x = dimensions[3];
            if (width == 0 || height == 0 || width % 2 != 0 || height % 2 != 0 || x + width > 32 || y + height > 32)
            {
                throw new InvalidDataException("THPS1 static map rectangle exceeds native tilemap bounds");
            }

            var blocks = width * height / 4;
            var mapOffset = ResolveRomOffset(source[3], mapAddress, blocks * 2);
            var blockOffset = ResolveRomOffset(source[6], blockAddress, 8);
            var mapBytes = snapshot.AsSpan(mapOffset, blocks * 2);
            tiles[index] = new byte[width * height];
            attributes[index] = new byte[width * height];
            for (var block = 0; block < blocks; block++)
            {
                var blockIndex = mapBytes[block] | (mapBytes[blocks + block] << 8);
                var address = blockAddress + blockIndex * 8;
                if (address > 0x8000 - 8)
                {
                    throw new InvalidDataException("THPS1 metatile crosses its ROM bank");
                }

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
                Hash(mapBytes), Hash(tiles[index]), Hash(attributes[index]),
                "romRectangle; graphics ownership unresolved");
        }

        var screens = new List<Screen>();
        foreach (var group in ReadOwnerBindings(snapshot).GroupBy(binding => binding.MapIndex).OrderBy(group => group.Key))
        {
            token.ThrowIfCancellationRequested();
            var bindings = group.ToArray();
            var contexts = bindings
                .Select(binding => ReadContext(snapshot, tiles[binding.MapIndex], attributes[binding.MapIndex], binding))
                .ToArray();
            // Some paths include additional sprite transfers. Preserve all source
            // contexts and prove the palette plus every referenced tile is equal
            // before representing them as one authored background.
            if (contexts.Any(context => context.ReferencedContentSha256 != contexts[0].ReferencedContentSha256))
            {
                throw new InvalidDataException(
                    "THPS1 map has materially different source contexts; explicit variants are required");
            }

            var primary = bindings[0];
            var context = contexts[0];
            screens.Add(new Screen(group.Key, $"screen_{group.Key:D2}", primary.MapCommand, primary.TransferCommand,
                primary.PaletteCommand, primary.Addend, primary.Destination, context.Transfers,
                context.ReferencedTransferIndices, context.Palette, Array.AsReadOnly(contexts)));
            maps[group.Key] = maps[group.Key] with { Status = "sourceBoundBackground; live scene overlays excluded" };
        }

        return new GbcThps1ScreenCatalog(snapshot, maps, tiles, attributes, screens.ToArray());
    }

    public DecodedImage Render(int mapIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var screen = GetScreen(mapIndex);
        var map = Maps[mapIndex];
        var vram = new byte[16384];
        foreach (var transfer in screen.Transfers)
        {
            _rom.AsSpan(transfer.RomOffset, transfer.Bytes)
                .CopyTo(vram.AsSpan(transfer.VramBank * 8192 + transfer.VramAddress - 0x8000));
        }

        var tiles = ReadTileIndices(mapIndex);
        for (var index = 0; index < tiles.Length; index++)
        {
            tiles[index] = unchecked((byte)(tiles[index] + screen.TileNumberAddend));
        }

        token.ThrowIfCancellationRequested();
        return GbcGraphics.RenderTilemap(vram, tiles, _attributes[mapIndex],
            _rom.AsSpan(screen.Palette.RomOffset, 64), map.WidthTiles, map.HeightTiles, false);
    }

    public byte[] ReadTileIndices(int mapIndex)
    {
        return (byte[])_tiles[GetMap(mapIndex).Index].Clone();
    }

    public byte[] ReadAttributes(int mapIndex)
    {
        return (byte[])_attributes[GetMap(mapIndex).Index].Clone();
    }

    public byte[] ReadMapDescriptor(int mapIndex)
    {
        return _rom.AsSpan(GetMap(mapIndex).DescriptorOffset, 8).ToArray();
    }

    public byte[] ReadPalette(int mapIndex)
    {
        return _rom.AsSpan(GetScreen(mapIndex).Palette.RomOffset, 64).ToArray();
    }

    public byte[] ReadTransferSource(int mapIndex, int transferIndex)
    {
        var source = GetScreen(mapIndex).Transfers.FirstOrDefault(transfer => transfer.Index == transferIndex)
                     ?? throw new ArgumentOutOfRangeException(nameof(transferIndex));
        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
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
            : throw new InvalidDataException("THPS1 map has no source-proven graphics and palette owner");
    }

    private static Transfer ReadTransfer(byte[] rom, int index)
    {
        if (index is < 0 or >= TransferCount)
        {
            throw new InvalidDataException("THPS1 transfer selector exceeds source table");
        }

        var offset = TransferTable + index * 6;
        var source = rom.AsSpan(offset, 6);
        var size = source[0] * 16;
        var bank = (byte)(source[1] & 127);
        var address = U16(source, 2);
        var destination = U16(source, 4);
        if (size == 0 || destination < 0x8000 || destination + size > 0x9800 || destination % 16 != 0)
        {
            throw new InvalidDataException("THPS1 background transfer is outside the native tile range");
        }

        var start = ResolveRomOffset(bank, address, size);
        return new Transfer(index, offset, Convert.ToHexStringLower(source), bank, address, start, size,
            source[1] >> 7, destination, Hash(rom.AsSpan(start, size)));
    }

    private static int ResolveRomOffset(byte bank, int address, int bytes)
    {
        if (bank is 0 or >= 64 || address < 0x4000 || bytes <= 0 || address > 0x8000 - bytes)
        {
            throw new InvalidDataException("THPS1 source range crosses its selected ROM bank");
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
        byte FillTile,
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
        string Status);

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
        string Sha256);

    public sealed record Palette(int Index, int PointerOffset, ushort Address, int RomOffset, string Sha256);

    public sealed record SourceEvidence(string Role, int RomOffset, string Hex);

    public sealed record SelectorContext(
        string Kind,
        int? ScriptRootOffset,
        int? OuterSelector,
        int? InnerSelector,
        IReadOnlyList<SourceEvidence> Evidence,
        IReadOnlyList<Transfer> Transfers,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        string ReferencedContentSha256);

    public sealed record Screen(
        int MapIndex,
        string Name,
        int? MapCommandOffset,
        int? TransferCommandOffset,
        int? PaletteCommandOffset,
        byte TileNumberAddend,
        byte DestinationSelector,
        IReadOnlyList<Transfer> Transfers,
        IReadOnlyList<int> ReferencedTransferIndices,
        Palette Palette,
        IReadOnlyList<SelectorContext> SelectorContexts);
}
