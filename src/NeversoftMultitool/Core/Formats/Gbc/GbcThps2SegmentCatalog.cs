using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source-owned group-1 counted coordinate records and a bounded indexed path.</summary>
public sealed class GbcThps2SegmentCatalog
{
    public const string SupportedSha256 = GbcThps2LevelCatalog.SupportedSha256;
    public const string CoordinatePolicy =
        "Unsigned 16-bit inputs retain the original inclusive/exclusive comparisons and wrapped arithmetic. Searches return the first source-order match. These records do not model controller execution, collision response, timing or rendered alignment.";
    public const string PathExtentPolicy =
        "543-record prefix through original caller index 0x021E: first/last X anchors 11:63CF and 11:6E65 establish end-exclusive 11:6E69. No padding scan or post-read controller exit check authorizes additional indices.";

    private static readonly Definition[] Definitions =
    [
        new(FamilyKind.Interval4728, "interval4728", 11, 0x4728, 1, 4, [0x2EDD]),
        new(FamilyKind.Interval471C, "interval471c", 11, 0x471C, 1, 4, [0x2EF9]),
        new(FamilyKind.Interval4710, "interval4710", 11, 0x4710, 1, 4, [0x2F15]),
        new(FamilyKind.Interval46C8, "interval46c8", 11, 0x46C8, 1, 4, [0x2F31]),
        new(FamilyKind.ClassifiedIntervals, "classifiedIntervals", 5, 0x7093, 12, 4, [0x2F5E]),
        new(FamilyKind.DirectionalSegments, "directionalSegments", 11, 0x4734, 2, 6, [0x2FE0]),
        new(FamilyKind.SlopeSegments, "slopeSegments", 11, 0x46D4, 5, 6, [0x30A6, 0x31A2]),
        new(FamilyKind.AnchorZero, "anchorZero", 11, 0x474C, 1, 4, [0x323C]),
        new(FamilyKind.AnchorNonzero, "anchorNonzero", 11, 0x4758, 1, 4, [0x323C])
    ];
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<(FamilyKind Family, int GlobalLevel, int Slot), ListBinding> _bindings = [];

    private GbcThps2SegmentCatalog(byte[] rom, CancellationToken token)
    {
        Consumer = Add(rom, 0, 0x2EAC, 0x32A8 - 0x2EAC);
        Mapper = Add(rom, 0, 0x12C2, 11);
        SelectionTable = Add(rom, 6, 0x4BBB, 14);
        var owners = new Dictionary<(Source Source, int Stride), CountedList>();
        var families = new List<Family>();
        foreach (var definition in Definitions)
        {
            token.ThrowIfCancellationRequested();
            var bindings = new List<ListBinding>();
            var root = Add(rom, definition.Bank, definition.Address, 4 * definition.Slots * 3);
            for (var selector = 0; selector < 4; selector++)
            {
                for (var slot = 0; slot < definition.Slots; slot++)
                {
                    token.ThrowIfCancellationRequested();
                    var pointer = Add(rom, definition.Bank,
                        definition.Address + (selector * definition.Slots + slot) * 3, 3);
                    var far = _sources[pointer];
                    var address = U16(far, 1);
                    var countSource = Add(rom, far[0], address, 1);
                    var count = _sources[countSource][0];
                    var source = Add(rom, far[0], address, 1 + count * definition.Stride);
                    if (!owners.TryGetValue((source, definition.Stride), out var owner))
                    {
                        var pairs = new List<PairRecord>();
                        var triples = new List<TripleRecord>();
                        for (var index = 0; index < count; index++)
                        {
                            var record = Add(rom, far[0], address + 1 + index * definition.Stride, definition.Stride);
                            var bytes = _sources[record];
                            if (definition.Stride == 4)
                            {
                                pairs.Add(new PairRecord(index, record, U16(bytes, 0), U16(bytes, 2)));
                            }
                            else
                            {
                                triples.Add(new TripleRecord(index, record, U16(bytes, 0), U16(bytes, 2), U16(bytes, 4)));
                            }
                        }

                        owner = new CountedList(source, countSource, count, definition.Stride,
                            pairs.AsReadOnly(), triples.AsReadOnly());
                        owners.Add((source, definition.Stride), owner);
                    }

                    var binding = new ListBinding(definition.Kind, selector * 2, selector, slot, pointer, owner);
                    _bindings.Add((definition.Kind, selector * 2, slot), binding);
                    bindings.Add(binding);
                }
            }

            families.Add(new Family(definition.Kind, definition.Name, root, definition.Slots, definition.Stride,
                Array.AsReadOnly((ushort[])definition.Consumers.Clone()), bindings.AsReadOnly()));
        }

        Families = families.AsReadOnly();
        CountedLists = Array.AsReadOnly(owners.Values.ToArray());
        var levels = new List<Level>();
        for (var selector = 0; selector < 4; selector++)
        {
            var selection = Add(rom, 6, 0x4BBB + selector * 4, 2);
            if (_sources[selection][0] != 1 || _sources[selection][1] != selector)
            {
                throw new InvalidDataException("Unverified THPS2 segment stage binding");
            }

            levels.Add(new Level(selector * 2, selector, selection,
                Array.AsReadOnly(_bindings.Values.Where(value => value.Selector == selector).ToArray())));
        }

        Levels = levels.AsReadOnly();
        var pathSource = Add(rom, 11, 0x63CE, 543 * 5);
        var pathRecords = new List<PathRecord>();
        for (var index = 0; index < 543; index++)
        {
            token.ThrowIfCancellationRequested();
            var source = Add(rom, 11, 0x63CE + index * 5, 5);
            var bytes = _sources[source];
            pathRecords.Add(new PathRecord(index, source, bytes[0], U16(bytes, 1), U16(bytes, 3)));
        }

        IndexedPath = new PathData(4, 2, pathSource, Add(rom, 0, 0x3077, 47),
            Add(rom, 5, 0x5BF2, 0x40), Add(rom, 5, 0x7230, 0x39),
            Add(rom, 5, 0x7269, 0x12D), Add(rom, 5, 0x7396, 0x35), pathRecords.AsReadOnly());
        token.ThrowIfCancellationRequested();
    }

    public Source Consumer { get; }
    public Source Mapper { get; }
    public Source SelectionTable { get; }
    public IReadOnlyList<Level> Levels { get; }
    public IReadOnlyList<Family> Families { get; }
    public IReadOnlyList<CountedList> CountedLists { get; }
    public PathData IndexedPath { get; }

    public static GbcThps2SegmentCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152)
        {
            throw new InvalidDataException("Unverified THPS2 segment cartridge extent");
        }

        var owned = rom.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(owned)) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS2 segment cartridge identity");
        }

        return new GbcThps2SegmentCatalog(owned, token);
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not owned by this segment catalog", nameof(source));
    }

    public PairMatch? FindInterval(FamilyKind family, int globalLevel, ushort x, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (family is not (FamilyKind.Interval4728 or FamilyKind.Interval471C or FamilyKind.Interval4710 or FamilyKind.Interval46C8))
        {
            throw new ArgumentOutOfRangeException(nameof(family), "Select one of the four simple interval families");
        }

        var binding = GetBinding(family, globalLevel, 0);
        var record = FindPair(binding.Data, x);
        return record is null ? null : new PairMatch(binding, record);
    }

    public ClassifiedMatch? Classify(int globalLevel, ushort x, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ValidateLevel(globalLevel);
        for (var slot = 0; slot < 12; slot++)
        {
            var binding = GetBinding(FamilyKind.ClassifiedIntervals, globalLevel, slot);
            var record = FindPair(binding.Data, x);
            if (record is not null)
            {
                return new ClassifiedMatch(binding, record);
            }
        }

        return null;
    }

    public TripleMatch? FindDirectional(int globalLevel, bool reverse, ushort x, ushort y,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var binding = GetBinding(FamilyKind.DirectionalSegments, globalLevel, reverse ? 1 : 0);
        foreach (var record in binding.Data.Triples)
        {
            var edge = record.ThirdWord;
            var near = reverse
                ? edge < x && edge >= ((x - 8) & 0xFFFF)
                : edge >= x && edge < ((x + 8) & 0xFFFF);
            if (record.FirstWord < y && y <= record.SecondWord && near)
            {
                return new TripleMatch(binding, record);
            }
        }

        return null;
    }

    public SlopeMatch? FindSlope(int globalLevel, ushort x, ushort y, CancellationToken token = default) =>
        FindSlopeCore(globalLevel, x, y, token);

    public SlopeMatch? FindSlopeInterval(int globalLevel, ushort x, CancellationToken token = default) =>
        FindSlopeCore(globalLevel, x, null, token);

    public AnchorMatch? FindAnchor(int globalLevel, bool nonzeroDirection, ushort x, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var binding = GetBinding(nonzeroDirection ? FamilyKind.AnchorNonzero : FamilyKind.AnchorZero, globalLevel, 0);
        foreach (var record in binding.Data.Pairs)
        {
            var difference = (ushort)((x - record.FirstWord) & 0xFFFF);
            if (nonzeroDirection ? difference >= 0xFFFD : difference <= 3)
            {
                return new AnchorMatch(binding, record, difference);
            }
        }

        return null;
    }

    public PathRecord ReadIndexedPath(int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return (uint)index < IndexedPath.Records.Count
            ? IndexedPath.Records[index]
            : throw new ArgumentOutOfRangeException(nameof(index), "Only indexed path records 0..542 are owned");
    }

    private SlopeMatch? FindSlopeCore(int globalLevel, ushort x, ushort? y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateLevel(globalLevel);
        for (var slot = 0; slot < 5; slot++)
        {
            var binding = GetBinding(FamilyKind.SlopeSegments, globalLevel, slot);
            foreach (var record in binding.Data.Triples)
            {
                var first = slot == 4 ? (x + 8) & 0xFFFF : x;
                var last = slot == 4 ? (x - 16) & 0xFFFF : x;
                if (record.FirstWord >= first || record.SecondWord < last)
                {
                    continue;
                }

                if (y is null)
                {
                    return new SlopeMatch(binding, record, null);
                }

                var distance = (first - record.FirstWord) & 0xFFFF;
                if (slot == 4)
                {
                    distance = 0;
                }
                else if (slot >= 2)
                {
                    distance = ((distance < 0x8000 ? distance : distance - 0x10000) >> 1) & 0xFFFF;
                }

                var ordinate = (ushort)((record.ThirdWord + distance * ((slot & 1) != 0 ? 1 : -1)) & 0xFFFF);
                var difference = (ordinate - y.Value) & 0xFFFF;
                if (difference <= 3 || difference >= 0xFFFC)
                {
                    return new SlopeMatch(binding, record, ordinate);
                }
            }
        }

        return null;
    }

    private static PairRecord? FindPair(CountedList owner, ushort x) =>
        owner.Pairs.FirstOrDefault(record => record.FirstWord <= x && x <= record.SecondWord);

    private ListBinding GetBinding(FamilyKind family, int globalLevel, int slot)
    {
        ValidateLevel(globalLevel);
        return _bindings[(family, globalLevel, slot)];
    }

    private static void ValidateLevel(int globalLevel)
    {
        if (globalLevel is not (0 or 2 or 4 or 6))
        {
            throw new ArgumentOutOfRangeException(nameof(globalLevel), "Segment levels are global IDs 0, 2, 4 and 6");
        }
    }

    private Source Add(byte[] rom, int bank, int address, int count)
    {
        var start = bank == 0 ? 0 : 0x4000;
        var end = bank == 0 ? 0x4000 : 0x8000;
        if (bank is < 0 or >= 128 || count <= 0 || address < start || address > end - count)
        {
            throw new InvalidDataException("Segment source crosses its physical ROM bank");
        }

        var offset = bank * 16384 + address - start;
        var bytes = rom.AsSpan(offset, count).ToArray();
        var source = new Source(bank, (ushort)address, offset, count, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        _sources.TryAdd(source, bytes);
        return source;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private sealed record Definition(FamilyKind Kind, string Name, int Bank, int Address, int Slots, int Stride, ushort[] Consumers);
    public enum FamilyKind { Interval4728, Interval471C, Interval4710, Interval46C8, ClassifiedIntervals, DirectionalSegments, SlopeSegments, AnchorZero, AnchorNonzero }
    public sealed record Source(int Bank, ushort Address, int RomOffset, int Bytes, string Sha256);
    public sealed record PairRecord(int Index, Source Source, ushort FirstWord, ushort SecondWord);
    public sealed record TripleRecord(int Index, Source Source, ushort FirstWord, ushort SecondWord, ushort ThirdWord);
    public sealed record PathRecord(int Index, Source Source, byte SelectorByte, ushort FirstWord, ushort SecondWord);
    public sealed record CountedList(Source Source, Source CountSource, int Count, int RecordBytes,
        IReadOnlyList<PairRecord> Pairs, IReadOnlyList<TripleRecord> Triples);
    public sealed record ListBinding(FamilyKind Family, int GlobalLevel, int Selector, int Slot, Source Pointer, CountedList Data);
    public sealed record Family(FamilyKind Kind, string Name, Source Root, int SlotsPerLevel, int RecordBytes,
        IReadOnlyList<ushort> ConsumerEntries, IReadOnlyList<ListBinding> Bindings);
    public sealed record Level(int GlobalLevel, int Selector, Source Selection, IReadOnlyList<ListBinding> Lists);
    public sealed record PathData(int GlobalLevel, int Selector, Source Source, Source Consumer, Source Gate,
        Source Anchors, Source Caller, Source ExitGate, IReadOnlyList<PathRecord> Records)
    {
        public int RecordCount => Records.Count;
        public int RecordBytes => 5;
        public string ExtentPolicy => PathExtentPolicy;
    }
    public sealed record PairMatch(ListBinding Binding, PairRecord Record);
    public sealed record ClassifiedMatch(ListBinding Binding, PairRecord Record)
    {
        public int NativeClassCode => Binding.Slot + 1;
    }
    public sealed record TripleMatch(ListBinding Binding, TripleRecord Record);
    public sealed record SlopeMatch(ListBinding Binding, TripleRecord Record, ushort? Ordinate)
    {
        public int NativeSlotCode => Binding.Slot == 4 ? 0 : Binding.Slot + 1;
    }
    public sealed record AnchorMatch(ListBinding Binding, PairRecord Record, ushort Difference);
}
