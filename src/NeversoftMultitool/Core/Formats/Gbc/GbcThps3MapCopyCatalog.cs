using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source-owned THPS3 descriptors and bounded original 34DA live-map copies.</summary>
public sealed partial class GbcThps3MapCopyCatalog
{
    public const string SupportedSha256 = GbcThps3LevelCatalog.SupportedSha256;
    public const int DescriptorCount = 20;
    internal const int ContextCount = DescriptorCount + 1;
    public const int GeneratedDescriptorCount = 53;
    public const int WramBytes = 32768;
    public const string CopyPolicy =
        "Original 34DA copies live visual words and collision indices in source order, including overlap, byte offset wrapping, zero dimensions as 256, and ordered WRAM bank selections. Source task bindings do not establish task timing or native reachability.";
    public const string InitialStatePolicy =
        "Source projection of six initial decoded map pages, width at C9AB and level selector at C9B3; remaining WRAM is zero. This is not a complete initialized game state.";
    public const string GeneratedPolicy =
        "53 source-derived descriptors at C9D2, produced by level-2 task 3:4222. The caller installs each descriptor before copying. Scheduler calls and descriptor preparation are separate from the copy action ledger.";

    private static readonly (int Address, int Selector, int Level)[] Definitions =
    [
        (0x4108, 0x40FC, 1), (0x436D, 0x4342, 4), (0x4381, 0x4348, 4),
        (0x4395, 0x434E, 4), (0x43A9, 0x4354, 4), (0x4534, 0x4503, 3),
        (0x4548, 0x4509, 3), (0x455C, 0x450F, 3), (0x4570, 0x4515, 3),
        (0x4584, 0x451B, 3), (0x46E0, 0x46A9, 0), (0x46F4, 0x46AF, 0),
        (0x4708, 0x46B5, 0), (0x471C, 0x46BB, 0), (0x4730, 0x46C1, 0),
        (0x4744, 0x46C7, 0), (0x489A, 0x487C, 7), (0x48A4, 0x4882, 7),
        (0x48AE, 0x4888, 7), (0x48B8, 0x488E, 7)
    ];

    private readonly GbcThps3LevelCatalog _levels;
    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps3MapCopyCatalog(byte[] rom, CancellationToken token)
    {
        _levels = GbcThps3LevelCatalog.Load(rom, token);
        var evidence = new List<Evidence>
        {
            new("copyAndCoordinates", Add(rom, 0, 0x34DA, 0x72)),
            new("mapIndexHelpers", Add(rom, 0, 0x33F9, 0x85)),
            new("coordinateAddDE", Add(rom, 0, 0x28, 5)),
            new("coordinateAddBC", Add(rom, 0, 0x38, 5)),
            new("multiplyHelpers", Add(rom, 0, 0x1177, 0x53)),
            new("multiplySquareTable", Add(rom, 0, 0x200, 512)),
            new("triggerGateAndPlayerLookup", Add(rom, 3, 0x4916, 0x62)),
            new("primaryTaskSelection", Add(rom, 0, 0x2B59, 0x23)),
            new("indexedTaskSelector", Add(rom, 0, 0x2BB8, 0x12)),
            new("taskAllocator", Add(rom, 0, 0x1468, 0x3B)),
            new("primaryTaskTable", Add(rom, 0, 0x2C16, 27)),
            new("secondaryTaskTable", Add(rom, 0, 0x2C31, 27))
        };
        var bindings = new Dictionary<int, TaskBinding>();
        foreach (var (level, entry, end) in new (int, int, int)[]
                 {
                     (0, 0x4630, 0x46D6), (1, 0x40B0, 0x4108), (2, 0x41AC, 0x4265),
                     (3, 0x4486, 0x452A), (4, 0x42CB, 0x4363), (7, 0x47C8, 0x489A)
                 })
        {
            var pointer = Add(rom, 0, 0x2C16 + level * 3, 3);
            var raw = _sources[pointer];
            if (raw[0] != 3 || U16(raw, 1) != entry)
            {
                throw new InvalidDataException("THPS3 copy task ownership changed");
            }

            bindings.Add(level, new TaskBinding(level, "primary", 2, pointer,
                (ushort)entry, Add(rom, 3, entry, end - entry)));
        }

        var descriptors = new Descriptor[DescriptorCount];
        for (var index = 0; index < descriptors.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var definition = Definitions[index];
            var source = Add(rom, 3, definition.Address, 10);
            var selector = Add(rom, 3, definition.Selector, 6);
            var call = _sources[selector];
            if (call[0] != 0x21 || U16(call, 1) != definition.Address ||
                call[3] is not (0xCD or 0xC3) || U16(call, 4) != 0x34DA)
            {
                throw new InvalidDataException("THPS3 copy descriptor selector changed");
            }

            TriggerAlias? alias = null;
            if (index is >= 1 and <= 15)
            {
                var (helper, conditional) = definition.Level switch
                {
                    4 => (0x42F2, 0x4309),
                    3 => (0x44B3, 0x44CA),
                    _ => (0x4663, 0x467A)
                };
                var parent = Add(rom, 3, definition.Address - 10, 20);
                alias = new TriggerAlias(parent, _sources[parent][0],
                    Add(rom, 3, definition.Address - 9, 9), 10,
                    Add(rom, 3, helper, conditional + 3 - helper), Add(rom, 3, conditional, 3));
            }

            descriptors[index] = new Descriptor(index, definition.Level,
                Parse(_sources[source]), source, selector, bindings[definition.Level], alias);
        }

        Descriptors = Array.AsReadOnly(descriptors);
        var producer = Add(rom, 3, 0x4222, 0x43);
        GeneratedProgram = new GeneratedProgramSource(2, 0xC9D2, GeneratedDescriptorCount,
            producer, Add(rom, 3, 0x420E, 10), Add(rom, 3, 0x424E, 3),
            Add(rom, 3, 0x4255, 3), 0x4258, bindings[2]);
        evidence.Add(new Evidence("dynamicDescriptorProducer", producer));
        var generated = new GeneratedDescriptor[GeneratedDescriptorCount];
        for (var ordinal = 0; ordinal < generated.Length; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            var raw = new byte[10];
            raw[0] = 1;
            raw[1] = 16;
            var x = (ushort)(0x340 - ordinal * 16);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(2), x);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), 0x320);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(6), x);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(8), 0x220);
            generated[ordinal] = new GeneratedDescriptor(ordinal, 2, 0xC9D2, Parse(raw), producer);
        }

        GeneratedDescriptors = Array.AsReadOnly(generated);
        SourceEvidence = evidence.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(value => value.RomOffset)
            .ThenBy(value => value.Bytes).ToArray());
        token.ThrowIfCancellationRequested();
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Descriptor> Descriptors { get; }
    public IReadOnlyList<GeneratedDescriptor> GeneratedDescriptors { get; }
    public GeneratedProgramSource GeneratedProgram { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public IReadOnlyList<Source> Sources { get; }
    internal GbcThps3LevelCatalog LevelCatalog => _levels;

    public static GbcThps3MapCopyCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS3 map-copy cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS3 map-copy cartridge identity");
        }

        return new GbcThps3MapCopyCatalog(snapshot, token);
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw)
            ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not registered by this map-copy catalog", nameof(source));
    }

    public byte[] CreateInitialWram(int level, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, GbcThps3LevelCatalog.LevelCount);
        var output = new byte[WramBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0x9AB), (ushort)_levels.Levels[level].WidthMetatiles);
        output[0x9B3] = (byte)level;
        for (var bank = 2; bank < 8; bank++)
        {
            token.ThrowIfCancellationRequested();
            _levels.ReadDecodedStream(level, bank).CopyTo(output, bank * 4096);
        }

        return output;
    }

    public static ushort[] ReadVisualMap(ReadOnlySpan<byte> wram, int width, int height)
    {
        var cells = ValidateProjection(wram, width, height);
        var output = new ushort[cells];
        for (var index = 0; index < cells; index++)
        {
            var at = (2 + index / 4096 * 2) * 4096 + index % 4096;
            output[index] = (ushort)(wram[at] | wram[at + 4096] << 8);
        }

        return output;
    }

    public static byte[] ReadCollisionMap(ReadOnlySpan<byte> wram, int width, int height)
    {
        return wram.Slice(0x6000, ValidateProjection(wram, width, height)).ToArray();
    }

    private static int ValidateProjection(ReadOnlySpan<byte> wram, int width, int height)
    {
        if (wram.Length != WramBytes)
        {
            throw new ArgumentException("Requires exactly 32768 WRAM bytes", nameof(wram));
        }

        if (width <= 0 || height <= 0 || (long)width * height > 8192)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Logical map dimensions must cover 1..8192 cells");
        }

        return width * height;
    }

    private Source Add(byte[] rom, int bank, int address, int count)
    {
        if (bank is < 0 or >= 64 || count <= 0 || address < (bank == 0 ? 0 : 0x4000) ||
            address + count > (bank == 0 ? 0x4000 : 0x8000))
        {
            throw new InvalidDataException("Map-copy source leaves its cartridge bank");
        }

        var offset = bank == 0 ? address : bank * 16384 + address - 0x4000;
        var raw = rom.AsSpan(offset, count).ToArray();
        var source = new Source(bank, address, offset, count, Hash(raw));
        _sources.TryAdd(source, raw);
        return source;
    }

    private static CopyDescriptor Parse(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 10)
        {
            throw new ArgumentException("Map-copy descriptor requires exactly ten bytes", nameof(raw));
        }

        return new CopyDescriptor(raw[0], raw[1], U16(raw, 2), U16(raw, 4), U16(raw, 6), U16(raw, 8),
            Convert.ToHexStringLower(raw));
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256)
    {
        public int RomEndExclusive => RomOffset + Bytes;
    }

    public sealed record Evidence(string Role, Source Source);

    public sealed record TaskBinding(int LevelIndex, string Kind, int TaskParameterB, Source Pointer,
        ushort Entry, Source Code);

    public sealed record TriggerAlias(Source Source, byte Mask, Source Gate, int DescriptorOffsetWithinRecord,
        Source Helper, Source ConditionalCopyCall);

    public sealed record CopyDescriptor(byte WidthByte, byte HeightByte, ushort SourceX, ushort SourceY,
        ushort DestinationX, ushort DestinationY, string RawHex)
    {
        public int Columns => WidthByte == 0 ? 256 : WidthByte;
        public int Rows => HeightByte == 0 ? 256 : HeightByte;
    }

    public sealed record Descriptor(int Index, int LevelIndex, CopyDescriptor Copy, Source Source,
        Source Selector, TaskBinding TaskBinding, TriggerAlias? TriggerAlias)
    {
        public string RawHex => Copy.RawHex;
        public byte WidthByte => Copy.WidthByte;
        public byte HeightByte => Copy.HeightByte;
        public ushort SourceX => Copy.SourceX;
        public ushort SourceY => Copy.SourceY;
        public ushort DestinationX => Copy.DestinationX;
        public ushort DestinationY => Copy.DestinationY;
    }

    public sealed record GeneratedDescriptor(int Ordinal, int LevelIndex, ushort DescriptorAddress,
        CopyDescriptor Copy, Source ProducerSource)
    {
        public string RawHex => Copy.RawHex;
    }

    public sealed record GeneratedProgramSource(int LevelIndex, ushort DescriptorAddress, int Count,
        Source Producer, Source TaskCreation, Source CopyCall, Source SchedulerCall,
        ushort SchedulerResumeAddress, TaskBinding TaskBinding);
}
