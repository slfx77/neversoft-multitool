using System.Buffers.Binary;
using System.Security.Cryptography;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     The three group-0 terrain grids consumed by original 2E0D. Group-1 height
///     profiles and segments are separate formats. Values retain their native bits.
/// </summary>
public sealed class GbcThps2TerrainGrid
{
    public const int NativeControlBytes = 11;
    public const string SupportedSha256 = GbcThps2LevelCatalog.SupportedSha256;
    public const string CoordinatePolicy =
        "Horizontal C00A/C00B selects one of sixteen 256-pixel columns. Vertical C008/C009 uses only its low byte, wrapping every 256 pixels; rows are reversed. Each cell covers 8x8 input units. No rendered-background alignment or collision response is inferred.";

    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps2TerrainGrid(ReadOnlySpan<byte> rom)
    {
        Initializer = Add(rom, 0, 0x2DE8, 0x2E0D - 0x2DE8);
        Consumer = Add(rom, 0, 0x2E0D, 0x2E64 - 0x2E0D);
        Mapper = Add(rom, 0, 0x12C2, 11);
        GroupGate = Add(rom, 5, 0x74BB, 16);
        ControllerSamples = Add(rom, 5, 0x4048, 0x409B - 0x4048);
        var levels = new List<Level>();
        for (var global = 0; global < 7; global++)
        {
            if (rom[0x18BBB + global * 2] != 0)
            {
                continue;
            }

            var selector = rom[0x18BBC + global * 2];
            var root = Add(rom, 8, 0x6DF3 + selector * 3, 3);
            var rootBytes = _sources[root];
            var table = BinaryPrimitives.ReadUInt16LittleEndian(rootBytes);
            var tableBank = rootBytes[2];
            var columns = new List<Column>();
            for (var index = 0; index < 16; index++)
            {
                var pointer = Add(rom, tableBank, table + index * 3, 3);
                var data = _sources[pointer];
                columns.Add(new Column(index, pointer,
                    Add(rom, data[2], BinaryPrimitives.ReadUInt16LittleEndian(data), 2048)));
            }

            levels.Add(new Level(global, selector, Add(rom, 6, 0x4BBB + global * 2, 2), root,
                Add(rom, tableBank, table, 48), columns.AsReadOnly()));
        }

        Levels = levels.AsReadOnly();
    }

    public Source Initializer { get; }
    public Source Consumer { get; }
    public Source Mapper { get; }
    public Source GroupGate { get; }
    public Source ControllerSamples { get; }
    public IReadOnlyList<Level> Levels { get; }

    public static GbcThps2TerrainGrid Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152)
        {
            throw new InvalidDataException("Unverified THPS2 terrain cartridge extent");
        }

        var owned = rom.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(owned)) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS2 terrain cartridge identity");
        }

        return new GbcThps2TerrainGrid(owned);
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not owned by this terrain catalog", nameof(source));
    }

    /// <summary>Builds grid metadata from the level catalog's already verified cartridge snapshot.</summary>
    internal static GbcThps2TerrainGrid FromVerifiedCartridge(ReadOnlySpan<byte> rom) => new(rom);

    /// <summary>Renders one pixel per native lookup cell in increasing input Y and X order.</summary>
    internal DecodedImage RenderDiagnostic(int globalLevel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(globalLevel);
        const int cellsPerColumn = 32;
        const int height = 32;
        const int unitsPerCell = 8;
        var width = level.Columns.Count * cellsPerColumn;
        var pixels = new byte[width * height * 4];
        foreach (var column in level.Columns)
        {
            var bytes = _sources[column.Data];
            var firstColumn = column.Index * cellsPerColumn;
            for (var row = 0; row < height; row++)
            {
                token.ThrowIfCancellationRequested();
                for (var cell = 0; cell < cellsPerColumn; cell++)
                {
                    var offset = WordOffset(cell * unitsPerCell, row * unitsPerCell);
                    var pixel = (row * width + firstColumn + cell) * 4;
                    GbcTerrainDiagnosticColor.Write(pixels.AsSpan(pixel, 4), bytes[offset], bytes[offset + 1]);
                }
            }
        }
        return new DecodedImage(width, height, pixels);
    }

    public Sample Query(int globalLevel, ushort horizontal, ushort vertical, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(globalLevel);
        if (horizontal >= 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(horizontal), "Horizontal input must select an owned column");
        }

        var column = level.Columns[horizontal >> 8];
        var offset = WordOffset(horizontal, vertical);
        return new Sample(level.GlobalLevel, level.Selector, horizontal, vertical, column, offset,
            BinaryPrimitives.ReadUInt16LittleEndian(_sources[column.Data].AsSpan(offset, 2)));
    }

    private Level GetLevel(int globalLevel) => Levels.FirstOrDefault(value => value.GlobalLevel == globalLevel)
        ?? throw new ArgumentOutOfRangeException(nameof(globalLevel), "Grid levels are global IDs 1, 3 and 5");

    private static int WordOffset(int horizontal, int vertical) =>
        (248 - (vertical & 248)) * 8 + ((horizontal & 248) >> 2);

    /// <summary>
    ///     Executes the native state projection of 2E0D: C008..C00B, C021,
    ///     C5F8..C5FC, FFFA. The separately supplied actual bank may differ from
    ///     the shadow; the original restores both to the incoming shadow.
    /// </summary>
    public CallResult QueryNative(ReadOnlySpan<byte> nativeControl, byte actualRomBank,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (nativeControl.Length != NativeControlBytes)
        {
            throw new ArgumentException("Terrain state requires eleven native control bytes", nameof(nativeControl));
        }

        var state = nativeControl.ToArray();
        if (actualRomBank >= 128 || state[4] >= 128)
        {
            throw new ArgumentOutOfRangeException(nameof(actualRomBank), "ROM banks must be within the verified cartridge");
        }

        var level = Levels.FirstOrDefault(value => _sources[value.Root].AsSpan().SequenceEqual(state.AsSpan(5, 3)))
            ?? throw new InvalidDataException("Unregistered THPS2 terrain root");
        var sample = Query(level.GlobalLevel, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(2, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(state), token);
        var shadow = state[4];
        state[10] = shadow;
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(8, 2), sample.Word);
        var writes = new List<NativeWrite> { new(0x2E10, 0xFFFA, shadow) };
        SelectBank(_sources[level.Root][2]);
        SelectBank((byte)sample.Column.Data.Bank);
        writes.Add(new NativeWrite(0x2E59, 0xC5FB, state[8]));
        writes.Add(new NativeWrite(0x2E5D, 0xC5FC, state[9]));
        SelectBank(shadow);
        token.ThrowIfCancellationRequested();
        return new CallResult(new Snapshot(state, shadow), sample, writes.AsReadOnly());

        void SelectBank(byte bank)
        {
            writes.Add(new NativeWrite(0x12C2, 0xC021, bank));
            writes.Add(new NativeWrite(0x12C5, 0x2000, bank));
            writes.Add(new NativeWrite(0x12C9, 0x3000, 0));
        }
    }

    private Source Add(ReadOnlySpan<byte> rom, int bank, int address, int count)
    {
        var offset = bank == 0 ? address : bank * 16384 + address - 0x4000;
        var data = rom.Slice(offset, count).ToArray();
        var source = new Source(bank, (ushort)address, offset, count,
            Convert.ToHexStringLower(SHA256.HashData(data)));
        _sources[source] = data;
        return source;
    }

    public sealed record Source(int Bank, ushort Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Column(int Index, Source Pointer, Source Data);
    public sealed record Level(int GlobalLevel, int Selector, Source Selection, Source Root,
        Source ColumnTable, IReadOnlyList<Column> Columns);
    public sealed record Sample(int GlobalLevel, int Selector, ushort Horizontal, ushort Vertical,
        Column Column, int ByteOffset, ushort Word)
    {
        public ushort SourceAddress => (ushort)(Column.Data.Address + ByteOffset);
        public int SourceRomOffset => Column.Data.RomOffset + ByteOffset;
    }

    public sealed record NativeWrite(ushort InstructionAddress, ushort Address, byte Value);
    public sealed record CallResult(Snapshot State, Sample Sample, IReadOnlyList<NativeWrite> OrderedWrites);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes, byte bank)
        {
            _bytes = (byte[])bytes.Clone();
            NativeControl = Array.AsReadOnly(_bytes);
            RomBank = bank;
        }

        public IReadOnlyList<byte> NativeControl { get; }
        public byte RomBank { get; }
        public byte[] CopyNativeControl() => (byte[])_bytes.Clone();
    }
}
