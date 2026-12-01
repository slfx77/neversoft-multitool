using System.Buffers.Binary;
using System.Security.Cryptography;
using Source = NeversoftMultitool.Core.Formats.Gbc.GbcThps1LevelCatalog.Source;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Five original bank-7 tile classification tables and their authored world-map owners.</summary>
public sealed class GbcThps1TerrainCatalog
{
    public const string SupportedSha256 = GbcThps1LevelCatalog.SupportedSha256;
    public const string Policy =
        "Original 3215/32B7 tile classification through bank 7:543C. Raw class words remain distinct from C32C high-byte suppression. World queries require authored map ownership; current-ring queries take explicit mutable ring bytes. Collision response and movement remain external.";

    private const int TablePointersOffset = 0x1D43C;
    private const int ClassesPerTable = 512;
    internal const int ClassTableByteCount = ClassesPerTable * sizeof(ushort);

    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps1TerrainCatalog(byte[] rom, CancellationToken token)
    {
        var maps = GbcThps1LevelCatalog.Load(rom, token);
        Maps = maps.Levels;
        RootTable = Add(TablePointersOffset, 10);
        RingConsumer = Add(0x3215, 0x32B7 - 0x3215);
        WorldConsumer = Add(0x32B7, 0x33BE - 0x32B7);
        var tables = new List<Table>();
        for (var level = 0; level < 5; level++)
        {
            token.ThrowIfCancellationRequested();
            var pointer = Add(TablePointerOffset(level), sizeof(ushort));
            var records = new List<ClassRecord>();
            var table = Add(ClassTableOffset(rom, level), ClassTableByteCount);
            for (var index = 0; index < ClassesPerTable; index++)
            {
                var source = Add(table.RomOffset + index * 2, 2);
                records.Add(new ClassRecord(level, index, source, rom[source.RomOffset], rom[source.RomOffset + 1]));
            }

            tables.Add(new Table(level, pointer, table, records.AsReadOnly()));
            var map = Maps[level];
            Register(map.Descriptor);
            Register(map.Grid);
            Register(map.ChunkPointerTable);
            Register(map.MetatileDictionary);
            foreach (var chunk in map.Chunks)
            {
                Register(chunk.Pointer);
                Register(chunk.Data);
            }
        }

        Tables = tables.AsReadOnly();
        token.ThrowIfCancellationRequested();
        return;

        Source Add(int offset, int bytes)
        {
            var bank = (byte)(offset / 16384);
            var address = (ushort)(offset % 16384 + (bank == 0 ? 0 : 0x4000));
            var source = new Source(bank, address, offset, bytes,
                Convert.ToHexStringLower(SHA256.HashData(rom.AsSpan(offset, bytes))));
            Register(source);
            return source;
        }

        void Register(Source source)
        {
            _sources.TryAdd(source, rom.AsSpan(source.RomOffset, source.Bytes).ToArray());
        }
    }

    public Source RootTable { get; }
    public Source RingConsumer { get; }
    public Source WorldConsumer { get; }
    public IReadOnlyList<Table> Tables { get; }
    public IReadOnlyList<GbcThps1LevelCatalog.Level> Maps { get; }

    public static GbcThps1TerrainCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS1 cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(snapshot)) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS1 cartridge identity");
        }

        return new GbcThps1TerrainCatalog(snapshot, token);
    }

    public Classification Classify(int levelIndex, byte tile, byte attribute, byte highByteOverride = 0)
    {
        if ((uint)levelIndex >= Tables.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(levelIndex));
        }

        var record = Tables[levelIndex].Records[ClassIndex(tile, attribute)];
        return new Classification(record, record.Low, highByteOverride == 0 ? record.High : (byte)0);
    }

    private static int TablePointerOffset(int levelIndex) => TablePointersOffset + levelIndex * sizeof(ushort);

    internal static int ClassTableOffset(ReadOnlySpan<byte> verifiedRom, int levelIndex) =>
        0x1C000 + BinaryPrimitives.ReadUInt16LittleEndian(verifiedRom[TablePointerOffset(levelIndex)..]) - 0x4000;

    internal static int ClassIndex(byte tile, byte attribute) => tile + ((attribute & 8) == 0 ? 0 : 256);

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not owned by this terrain catalog", nameof(source));
    }

    internal byte ReadByte(Source source, int offset)
    {
        if (!_sources.TryGetValue(source, out var bytes) || (uint)offset >= bytes.Length)
        {
            throw new InvalidDataException("Terrain source read is outside its registered owner");
        }

        return bytes[offset];
    }

    public sealed record ClassRecord(int LevelIndex, int Index, Source Source, byte Low, byte High)
    {
        public ushort RawWord => (ushort)(Low | High << 8);
    }

    public sealed record Table(int LevelIndex, Source Pointer, Source Source, IReadOnlyList<ClassRecord> Records);

    public sealed record Classification(ClassRecord Record, byte Low, byte High)
    {
        public ushort EffectiveWord => (ushort)(Low | High << 8);
    }
}
