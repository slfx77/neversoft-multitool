using System.Buffers.Binary;
using Source = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Source;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Explicit original THPS1 ring/world terrain calls. Research proof uses original instructions;
///     retained snapshots are inputs, with zero observed native lookup boundaries.
/// </summary>
public static class GbcThps1TerrainLookup
{
    public const int NativeControlBytes = 31;
    public const int RingBytes = 1024;
    public const string StatePolicy =
        "Thirty native bytes in NativeAddresses order, followed by the actual ROM bank. Queries preserve distinct ring/world border exits, C32C bypass, bank shadow restoration and ordered writes. Caller-owned rings are mapped WRAM inputs; source-owned world maps reject unbacked addresses without clamping.";

    public static IReadOnlyList<ushort> NativeAddresses { get; } = Array.AsReadOnly(new ushort[]
    {
        0xC008, 0xC009, 0xC021, 0xC1DB, 0xC1DC, 0xC1DD, 0xC1DE, 0xC1DF,
        0xC1E0, 0xC1E1, 0xC1E2, 0xC1E3, 0xC1E4, 0xC1E5, 0xC1F7, 0xC1FD,
        0xC1FE, 0xC32C, 0xC405, 0xC406, 0xC40D, 0xC40E, 0xC446, 0xC448,
        0xC449, 0xFFFA, 0xFFFB, 0xFFFC, 0xFFFD, 0xFFFE
    });

    private static readonly Dictionary<ushort, int> Indices = NativeAddresses
        .Select((address, index) => (address, index)).ToDictionary(value => value.address, value => value.index);

    public static QueryResult QueryRing(GbcThps1TerrainCatalog catalog, ReadOnlySpan<byte> nativeControl,
        ReadOnlySpan<byte> tiles, ReadOnlySpan<byte> attributes, byte objectX, byte objectY,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        if (tiles.Length != RingBytes || attributes.Length != RingBytes)
        {
            throw new ArgumentException("A ring lookup requires 1,024 current tile bytes and 1,024 current attribute bytes");
        }

        var work = new Work(catalog, nativeControl, bounds, token);
        var state = work.State;
        var x = (state[15] + objectX - 8) & 248;
        if (state[16] != 0 && x == 0)
        {
            work.Write(0x3225, 0xC448, 0);
            work.Write(0x322A, 0xC449, 16);
            return work.Finish(QueryOutcome.RingRightBorder);
        }

        var y = (state[14] + objectY - 16) & 248;
        var offset = y * 4 + x / 8;
        work.Write(0x3281, 0xFFFA, (byte)x);
        work.Write(0x32AF, 0xC008, (byte)offset);
        work.Write(0x32B3, 0xC009, (byte)(offset >> 8));
        var tile = work.ReadRing(0x3231, (ushort)(0xD000 + offset), tiles[offset]);
        work.Write(0x3232, 0xFFFB, tile);
        var attribute = work.ReadRing(0x3238, (ushort)(0xD400 + offset), attributes[offset]);
        work.Classify(tile, attribute);
        return work.Finish(QueryOutcome.Classified, ringOffset: offset);
    }

    public static QueryResult QueryWorld(GbcThps1TerrainCatalog catalog, ReadOnlySpan<byte> nativeControl,
        byte sample, ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        var work = new Work(catalog, nativeControl, bounds, token);
        var state = work.State;
        var (dx, dy, writeX, writeY) = sample switch
        {
            0 => (8, 24, 0x32C0, 0x32CC),
            1 => (16, 16, 0x32DC, 0x32E8),
            2 => (0, 16, 0x32F6, 0x3302),
            3 => (8, 16, 0x3312, 0x331E),
            _ => (0, 24, 0x3329, 0x3335)
        };
        var x = unchecked((ushort)(Word(state, 20) - dx));
        var y = unchecked((ushort)(Word(state, 18) - dy));
        work.Write((ushort)writeX, 0xFFFD, (byte)x);
        work.Write((ushort)writeY, 0xFFFC, (byte)y);
        if (x >> 8 is not (0 or 1))
        {
            work.Write(0x3348, 0xC448, 0);
            work.Write(0x334D, 0xC449, 16);
            return work.Finish(QueryOutcome.WorldHorizontalBorder, mapX: x, mapY: y);
        }

        var level = work.Level();
        var map = catalog.Maps[level];
        var descriptor = catalog.ReadSource(map.Descriptor);
        if (!state.AsSpan(3, 8).SequenceEqual(descriptor) || Word(state, 12) != map.ChunkPointerTable.Address)
        {
            throw new InvalidDataException("Live THPS1 map bindings differ from the selected authored level");
        }

        // Original source has no vertical check. Bound ownership here instead of clamping or borrowing following ROM.
        if (y >= map.PixelHeight)
        {
            throw new InvalidDataException($"Unbacked THPS1 world lookup at X={x}, Y={y}");
        }

        work.Write(0x3354, 0xFFFE, state[2]);
        work.SelectBank(state[7]);
        var gridIndex = ((y >> 8) * 2 + (x >> 8)) & 255;
        var chunkIndex = work.ReadRom(0x335F, map.Grid, gridIndex);
        var chunk = map.Chunks.FirstOrDefault(value => value.Index == chunkIndex)
            ?? throw new InvalidDataException("Terrain grid selects an unowned chunk");
        if ((chunkIndex * 3 & 255) != chunk.Pointer.Address - map.ChunkPointerTable.Address)
        {
            throw new InvalidDataException("Wrapped THPS1 chunk selector lacks a registered owner");
        }

        work.SelectBank(7);
        var chunkLow = work.ReadRom(0x3370, chunk.Pointer, 0);
        var chunkHigh = work.ReadRom(0x3372, chunk.Pointer, 1);
        var chunkBank = work.ReadRom(0x3374, chunk.Pointer, 2);
        if ((chunkLow | chunkHigh << 8) != chunk.Data.Address || chunkBank != chunk.Data.Bank)
        {
            throw new InvalidDataException("Terrain chunk pointer differs from its registered owner");
        }

        work.SelectBank(chunkBank);
        var cell = (y & 240) | ((x & 240) >> 4);
        var metatile = work.ReadRom(0x3386, chunk.Data, cell) |
                       work.ReadRom(0x3388, chunk.Data, cell + 256) << 8;
        var pair = (metatile * 8 + 1 & 65535) + ((y & 8) != 0 ? 4 : 0) + ((x & 8) != 0 ? 2 : 0);
        work.SelectBank(map.MetatileDictionary.Bank);
        var tile = work.ReadRom(0x33B3, map.MetatileDictionary, pair);
        work.Write(0x33B4, 0xFFFB, tile);
        var attribute = work.ReadRom(0x33B6, map.MetatileDictionary, pair - 1);
        work.SelectBank(state[29]);
        work.Classify(tile, attribute);
        return work.Finish(QueryOutcome.Classified, mapX: x, mapY: y,
            world: new WorldLocation(gridIndex, chunkIndex, cell, metatile,
                (ushort)(map.MetatileDictionary.Address + pair - 1)));
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));

    public enum QueryOutcome { Classified, RingRightBorder, WorldHorizontalBorder }
    public enum ReadStorage { Rom, MappedWram }
    public sealed record ExecutionBounds(int MaxReads = 12, int MaxNativeWrites = 32);
    public sealed record NativeWrite(ushort InstructionAddress, ushort Address, byte Value);
    public sealed record ReadVisit(ushort InstructionAddress, ReadStorage Storage, byte? RomBank,
        ushort Address, byte Value, Source? Owner, int? OwnerOffset);
    public sealed record WorldLocation(int GridIndex, int ChunkIndex, int ChunkCell, int MetatileIndex, ushort PairAddress);
    public sealed record QueryResult(Snapshot State, QueryOutcome Outcome, int? RingOffset, ushort? MapX, ushort? MapY,
        WorldLocation? World, GbcThps1TerrainCatalog.Classification? Classification,
        IReadOnlyList<NativeWrite> NativeWrites, IReadOnlyList<ReadVisit> Reads);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;
        internal Snapshot(byte[] bytes)
        {
            _bytes = (byte[])bytes.Clone();
            NativeControl = Array.AsReadOnly(_bytes);
        }
        public IReadOnlyList<byte> NativeControl { get; }
        public byte RomBank => _bytes[30];
        public ushort ResultWord => Word(_bytes, 23);
        public byte[] CopyNativeControl() => (byte[])_bytes.Clone();
        public byte ReadNative(ushort address) => Indices.TryGetValue(address, out var index)
            ? _bytes[index] : throw new ArgumentOutOfRangeException(nameof(address));
    }

    private sealed class Work
    {
        private readonly GbcThps1TerrainCatalog _catalog;
        private readonly ExecutionBounds _bounds;
        private readonly CancellationToken _token;
        private readonly List<NativeWrite> _writes = [];
        private readonly List<ReadVisit> _reads = [];
        private GbcThps1TerrainCatalog.Classification? _classification;

        internal Work(GbcThps1TerrainCatalog catalog, ReadOnlySpan<byte> control,
            ExecutionBounds? bounds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(catalog);
            token.ThrowIfCancellationRequested();
            if (control.Length != NativeControlBytes)
                throw new ArgumentException("THPS1 terrain control requires 31 bytes", nameof(control));
            _bounds = bounds ?? new ExecutionBounds();
            if (_bounds.MaxReads is < 1 or > 12 || _bounds.MaxNativeWrites is < 1 or > 32)
                throw new ArgumentOutOfRangeException(nameof(bounds));
            if (control[30] >= 64) throw new InvalidDataException("Unbacked incoming THPS1 ROM bank");
            _catalog = catalog;
            _token = token;
            State = control.ToArray();
        }

        internal byte[] State { get; }
        internal int Level() => State[22] < 5 ? State[22] : throw new InvalidDataException("Unregistered THPS1 terrain level");

        internal void Write(ushort pc, ushort address, byte value)
        {
            _token.ThrowIfCancellationRequested();
            if (_writes.Count >= _bounds.MaxNativeWrites)
                throw new InvalidDataException("THPS1 terrain native-write budget exceeded");
            _writes.Add(new NativeWrite(pc, address, value));
            State[address == 0x2100 ? 30 : Indices[address]] = value;
        }

        internal void SelectBank(byte bank)
        {
            if (bank >= 64) throw new InvalidDataException("Terrain call would restore an unbacked ROM bank");
            Write(8, 0xC021, bank);
            Write(11, 0x2100, bank);
        }

        internal byte ReadRing(ushort pc, ushort address, byte value)
        {
            Read(new ReadVisit(pc, ReadStorage.MappedWram, null, address, value, null, null));
            return value;
        }

        internal byte ReadRom(ushort pc, Source source, int offset)
        {
            var value = _catalog.ReadByte(source, offset);
            if (source.Bank != State[30]) throw new InvalidDataException("Terrain read owner differs from the selected ROM bank");
            Read(new ReadVisit(pc, ReadStorage.Rom, source.Bank, (ushort)(source.Address + offset), value, source, offset));
            return value;
        }

        private void Read(ReadVisit visit)
        {
            _token.ThrowIfCancellationRequested();
            if (_reads.Count >= _bounds.MaxReads) throw new InvalidDataException("THPS1 terrain read budget exceeded");
            _reads.Add(visit);
        }

        internal void Classify(byte tile, byte attribute)
        {
            var level = Level();
            _classification = _catalog.Classify(level, tile, attribute, State[17]);
            var table = _catalog.Tables[level];
            Write(0x3244, 0xFFFA, State[2]);
            SelectBank(7);
            ReadRom(0x324D, table.Pointer, 0);
            ReadRom(0x324F, table.Pointer, 1);
            var source = _classification.Record.Source;
            Write(0x3265, 0xC448, ReadRom(0x3264, source, 0));
            Write(0x3269, 0xC449, ReadRom(0x3268, source, 1));
            SelectBank(State[25]);
            if (State[17] != 0) Write(0x3275, 0xC449, 0);
        }

        internal QueryResult Finish(QueryOutcome outcome, int? ringOffset = null, ushort? mapX = null,
            ushort? mapY = null, WorldLocation? world = null)
        {
            _token.ThrowIfCancellationRequested();
            return new QueryResult(new Snapshot(State), outcome, ringOffset, mapX, mapY, world, _classification,
                _writes.AsReadOnly(), _reads.AsReadOnly());
        }
    }
}
