using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source-owned bank5 clip tables. See tools/research/gbc/THPS3-SPRITE-CLIPS.md.</summary>
public sealed class GbcThps3SpriteClipCatalog
{
    public enum SelectorKind
    {
        Orientation,
        SpeedBucket
    }

    public const string SupportedSha256 = GbcThps3SpriteCatalog.SupportedSha256;
    public const int SupportedRomBytes = 1048576;
    public const int ClipBank = 5;
    public const int ClipCount = 717;
    public const int FrameWordCount = 5000;

    public const string ExtentPolicy =
        "Source-owned selector masks, explicit descriptor fields and clip count bytes; no neighboring-pointer or plausible-pointer extent inference";

    public const string GroupPolicy =
        "Clip words contain no artwork group. Preserve the caller's object group; neither character ownership nor controller reachability is inferred";

    public const string TimingPolicy =
        "Explicit original calls and unsigned 8.8 state only; no frame duration, hardware clock or controller schedule inferred";

    private const int OwnedBankBytes = 0x3015;
    private readonly byte[] _bank5;
    private readonly Dictionary<ushort, Clip> _clips;
    private readonly Dictionary<ushort, SlopeRoot> _roots;
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<ushort, SelectorTable> _tables;

    private GbcThps3SpriteClipCatalog(byte[] rom, CancellationToken token)
    {
        _bank5 = rom.AsSpan(0x14000, OwnedBankBytes).ToArray();
        var clipOwners = new Dictionary<ushort, List<Owner>>();
        var tableOwners = new Dictionary<ushort, List<Owner>>();
        var tableKinds = new Dictionary<ushort, SelectorKind>();
        var rootOwners = new Dictionary<ushort, List<Owner>>();
        var descriptors = new List<PhaseDescriptor>();
        var callbackTables = new List<CallbackTable>();
        var speedOrientationTables = new List<SpeedOrientationTable>();

        foreach (var address in new ushort[] { 0x5602, 0x62A2 })
        {
            var rows = new List<CallbackRecord>();
            for (var index = 0;; index++)
            {
                token.ThrowIfCancellationRequested();
                if (index >= 64)
                {
                    throw new InvalidDataException("Unbounded THPS3 controller table");
                }

                var offset = 0x4000 + address + index * 8;
                var condition = U16(rom, offset);
                if (condition == 0)
                {
                    break;
                }

                rows.Add(new CallbackRecord(index, condition, Array.AsReadOnly(new[]
                    { U16(rom, offset + 2), U16(rom, offset + 4), U16(rom, offset + 6) })));
            }

            if (rows.Count != (address == 0x5602 ? 16 : 17))
            {
                throw new InvalidDataException("Unexpected controller table extent");
            }

            callbackTables.Add(new CallbackTable(At(rom, 2, address, rows.Count * 8 + 2), rows.AsReadOnly()));
        }

        int[] rootOperands =
        [
            0x40A0, 0x419D, 0x41C4, 0x4245, 0x4272, 0x4298, 0x42BD, 0x432D,
            0x4A7E, 0x4A9D, 0x4AB5, 0x4ACE, 0x4AEF, 0x4B07
        ];
        foreach (var pc in rootOperands)
        {
            var (address, owner) = Operand(pc, 0x21, "fixed384B slope-root operand");
            AddOwner(rootOwners, address, owner);
            for (var index = 0; index < 8; index++)
            {
                var pointer = At(rom, 5, address + index * 2, 2);
                AddTable(U16(rom, pointer.RomOffset), SelectorKind.Orientation,
                    new Owner("slope-root pointer", pointer, index));
            }
        }

        int[] directOperands =
        [
            0x42FB, 0x430C, 0x4569, 0x4595, 0x45D4, 0x4826, 0x4899, 0x4C52, 0x4C83,
            0x4C93, 0x4CC4, 0x4CDD, 0x4CFE, 0x4D16, 0x531C, 0x5335, 0x5350, 0x535E, 0x5368, 0x57ED,
            0x6048, 0x5498, 0x54AC, 0x54C0, 0x54D4, 0x54E8, 0x54FC, 0x5510, 0x553A, 0x553F, 0x5597,
            0x55A5, 0x55B3, 0x55C1, 0x55CF, 0x55DD, 0x55EB, 0x55F9
        ];
        foreach (var pc in directOperands)
        {
            AddOperandTable(pc, 0x11, "fixed388E or53F1 orientation operand");
        }

        AddOperandTable(0x604B, 0x21, "6051 alternative orientation selected by D7A7 bit2");
        int[] pairedOperands =
        [
            0x611D, 0x616A, 0x6181, 0x6198, 0x61AF, 0x61C6, 0x61DD, 0x61F4,
            0x620B, 0x621C, 0x622D, 0x623E, 0x624F, 0x6260, 0x6271, 0x6282, 0x6293
        ];
        foreach (var pc in pairedOperands)
        {
            AddOperandTable(pc, 0x11, "605E preserved DE orientation operand");
            AddOperandTable(pc + 3, 0x21, "605E preserved HL orientation operand");
        }

        int[] singlePhases = [0x54A1, 0x54B5, 0x54C9, 0x54DD, 0x54F1, 0x5505, 0x5519];
        int[] pairedPhases = [0x6176, 0x618D, 0x61A4, 0x61BB, 0x61D2, 0x61E9, 0x6200];
        foreach (var pc in singlePhases)
        {
            AddDescriptor(pc, 9);
        }

        foreach (var pc in pairedPhases)
        {
            AddDescriptor(pc, 15);
        }

        foreach (var pc in new[] { 0x63B5, 0x63C0, 0x63CB, 0x63DD, 0x63E8, 0x63F3, 0x6405, 0x6410, 0x641B })
        {
            var (address, owner) = Operand(pc, 0x11, "immediate row ->DB52/54/56 ->6486/64D6/6568 ->388E");
            var offset = 0x4000 + pc;
            if (rom[offset + 3] != 0x7B || rom[offset + 4] != 0xEA || rom[offset + 7] != 0x7A ||
                rom[offset + 8] != 0xEA || U16(rom, offset + 9) != U16(rom, offset + 5) + 1)
            {
                throw new InvalidDataException("Unexpected THPS3 RAM selector stores");
            }

            AddTable(address, SelectorKind.Orientation, owner with { RamAddress = U16(rom, offset + 5) });
        }

        foreach (var pc in new[] { 0x5AAC, 0x5AB5 })
        {
            var (address, owner) = Operand(pc, 0x11, "5AAC speed orientation operand;5AE7 clamps bucket0..4");
            var source = At(rom, 2, address, 8);
            var entries = new List<Pointer>();
            for (var index = 0; index < 4; index++)
            {
                var pointer = At(rom, 2, address + index * 2, 2);
                entries.Add(new Pointer(index, pointer, U16(rom, pointer.RomOffset)));
                AddTable(U16(rom, pointer.RomOffset), SelectorKind.SpeedBucket,
                    new Owner(owner.Role, pointer, index));
            }

            speedOrientationTables.Add(new SpeedOrientationTable(source, entries.AsReadOnly(), owner));
        }

        var (directClip, directOwner) = Operand(0x577D, 0x11, "direct37A9;5775 separately changes object group to4");
        AddOwner(clipOwners, directClip, directOwner);

        _clips = [];
        foreach (var (address, owners) in clipOwners.OrderBy(pair => pair.Key))
        {
            token.ThrowIfCancellationRequested();
            var count = rom[Offset(5, address, 1)];
            if (count == 0)
            {
                throw new InvalidDataException("Zero-length THPS3 clip");
            }

            var source = At(rom, 5, address, 1 + count * 2);
            var frames = Enumerable.Range(0, count).Select(index => new FrameWord(index,
                U16(rom, source.RomOffset + 1 + index * 2))).ToArray();
            _clips.Add(address, new Clip(source, (frames[^1].RawWord & 0x8000) != 0,
                Array.AsReadOnly(frames), owners.AsReadOnly()));
        }

        _tables = tableOwners.ToDictionary(pair => pair.Key, pair => new SelectorTable(tableKinds[pair.Key],
            At(rom, 5, pair.Key, tableKinds[pair.Key] == SelectorKind.Orientation ? 8 : 10),
            Pointers(pair.Key, tableKinds[pair.Key] == SelectorKind.Orientation ? 4 : 5), pair.Value.AsReadOnly()));
        _roots = rootOwners.ToDictionary(pair => pair.Key, pair => new SlopeRoot(At(rom, 5, pair.Key, 16),
            Pointers(pair.Key, 8),
            Array.AsReadOnly(pair.Key == 0x4628 ? new[] { 0, 1 } : Enumerable.Range(0, 8).ToArray()),
            pair.Value.AsReadOnly()));
        Clips = Array.AsReadOnly(_clips.Values.OrderBy(value => value.Address).ToArray());
        SelectorTables = Array.AsReadOnly(_tables.Values.OrderBy(value => value.Address).ToArray());
        Roots = Array.AsReadOnly(_roots.Values.OrderBy(value => value.Address).ToArray());
        PhaseDescriptors = descriptors.AsReadOnly();
        CallbackTables = callbackTables.AsReadOnly();
        SpeedOrientationTables = speedOrientationTables.AsReadOnly();
        Evidence = Array.AsReadOnly(new[]
        {
            new Owner("controller task entry", At(rom, 0, 0x260F, 10)),
            new Owner("task entry bank/address ownership", At(rom, 0, 0x1468, 0x3B)),
            new Owner("native initializer37A9", At(rom, 0, 0x37A9, 0x15)),
            new Owner("native step37BE", At(rom, 0, 0x37BE, 0x8D)),
            new Owner("native selectors384B/388E/38E3", At(rom, 0, 0x384B, 0xB8)),
            new Owner("root4628 controller gate and4000 fallback", At(rom, 2, 0x42B3, 0x10)),
            new Owner("callback table null/stride bound", At(rom, 2, 0x56F5, 0x2F)),
            new Owner("three-phase fields", At(rom, 2, 0x5407, 0x8C)),
            new Owner("paired-phase fields", At(rom, 2, 0x6080, 0x98)),
            new Owner("speed bucket clamp", At(rom, 2, 0x5AAC, 0x4A))
        });
        if (_roots.Count != 9 || _tables.Count != 179 || _clips.Count != ClipCount ||
            _clips.Values.Sum(value => value.FrameCount) != FrameWordCount ||
            _clips.Values.Sum(value => value.Source.Bytes) != 10717)
        {
            throw new InvalidDataException("THPS3 source clip census changed");
        }

        var coverage = new bool[OwnedBankBytes];
        foreach (var source in _roots.Values.Select(value => value.Source)
                     .Concat(_tables.Values.Select(value => value.Source))
                     .Concat(_clips.Values.Select(value => value.Source)))
        {
            for (var index = source.Address - 0x4000; index < source.Address - 0x4000 + source.Bytes; index++)
            {
                if ((uint)index >= coverage.Length || coverage[index])
                {
                    throw new InvalidDataException("Overlapping or unbounded THPS3 clip owners");
                }

                coverage[index] = true;
            }
        }

        if (coverage.Any(value => !value) || rom.AsSpan(0x17015, 0xFEB).ContainsAnyExcept((byte)255))
        {
            throw new InvalidDataException("THPS3 bank5 ownership boundary changed");
        }

        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(value => value.RomOffset).ThenBy(value => value.Bytes)
            .ToArray());
        token.ThrowIfCancellationRequested();

        (ushort Address, Owner Owner) Operand(int pc, byte opcode, string role)
        {
            token.ThrowIfCancellationRequested();
            var source = At(rom, 2, pc, 3);
            if (rom[source.RomOffset] != opcode)
            {
                throw new InvalidDataException("Unexpected THPS3 selector operand");
            }

            return (U16(rom, source.RomOffset + 1), new Owner(role, source));
        }

        void AddOperandTable(int pc, byte opcode, string role)
        {
            var (address, owner) = Operand(pc, opcode, role);
            AddTable(address, SelectorKind.Orientation, owner);
        }

        void AddTable(ushort address, SelectorKind kind, Owner owner)
        {
            if (tableKinds.TryGetValue(address, out var old) && old != kind)
            {
                throw new InvalidDataException("Conflicting THPS3 selector kinds");
            }

            tableKinds[address] = kind;
            AddOwner(tableOwners, address, owner);
            for (var index = 0; index < (kind == SelectorKind.Orientation ? 4 : 5); index++)
            {
                var pointer = At(rom, 5, address + index * 2, 2);
                AddOwner(clipOwners, U16(rom, pointer.RomOffset), new Owner("selector clip pointer", pointer, index));
            }
        }

        IReadOnlyList<Pointer> Pointers(ushort address, int count)
        {
            return Array.AsReadOnly(Enumerable.Range(0, count)
                .Select(index =>
                {
                    var source = At(rom, 5, address + index * 2, 2);
                    return new Pointer(index, source, U16(rom, source.RomOffset));
                }).ToArray());
        }

        void AddDescriptor(int pc, int bytes)
        {
            var (address, owner) = Operand(pc, 0x21,
                bytes == 9 ? "5407 phase descriptor operand" : "6080 paired phase descriptor operand");
            var source = At(rom, 2, address, bytes);
            var fields = new List<Pointer>();
            for (var field = 3; field < bytes; field += 2)
            {
                var pointer = At(rom, 2, address + field, 2);
                var target = U16(rom, pointer.RomOffset);
                fields.Add(new Pointer(field, pointer, target));
                AddTable(target, SelectorKind.Orientation, new Owner("phase descriptor field", pointer, Field: field));
            }

            descriptors.Add(new PhaseDescriptor(source, rom[source.RomOffset], U16(rom, source.RomOffset + 1),
                fields.AsReadOnly(), owner));
        }
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Clip> Clips { get; }
    public IReadOnlyList<SelectorTable> SelectorTables { get; }
    public IReadOnlyList<SlopeRoot> Roots { get; }
    public IReadOnlyList<PhaseDescriptor> PhaseDescriptors { get; }
    public IReadOnlyList<CallbackTable> CallbackTables { get; }
    public IReadOnlyList<SpeedOrientationTable> SpeedOrientationTables { get; }
    public IReadOnlyList<Owner> Evidence { get; }
    public IReadOnlyList<Source> Sources { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps3SpriteCatalog.IsSupported(rom);
    }

    public static GbcThps3SpriteClipCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != SupportedRomBytes)
        {
            throw new InvalidDataException("Unsupported THPS3 cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        return new GbcThps3SpriteClipCatalog(snapshot, token);
    }

    public Clip GetClip(ushort address)
    {
        return _clips.TryGetValue(address, out var clip)
            ? clip
            : throw new ArgumentOutOfRangeException(nameof(address), "Unregistered bank5 clip address");
    }

    public SelectorTable GetSelectorTable(ushort address)
    {
        return _tables.TryGetValue(address, out var table)
            ? table
            : throw new ArgumentOutOfRangeException(nameof(address), "Unregistered bank5 selector table");
    }

    public SlopeRoot GetRoot(ushort address)
    {
        return _roots.TryGetValue(address, out var root)
            ? root
            : throw new ArgumentOutOfRangeException(nameof(address), "Unregistered bank5 slope root");
    }

    public byte[] ReadClipSource(ushort address)
    {
        return ReadSource(GetClip(address).Source);
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not registered in this catalog", nameof(source));
    }

    internal byte ReadBank5Byte(int address)
    {
        return address is >= 0x4000 and < 0x7015
            ? _bank5[address - 0x4000]
            : throw new InvalidDataException("Read outside the registered THPS3 clip source domain");
    }

    private Source At(byte[] rom, int bank, int address, int bytes)
    {
        var offset = Offset(bank, address, bytes);
        var source = new Source((byte)bank, (ushort)address, offset, bytes,
            Convert.ToHexStringLower(SHA256.HashData(rom.AsSpan(offset, bytes))));
        _sources.TryAdd(source, rom.AsSpan(offset, bytes).ToArray());
        return source;
    }

    private static int Offset(int bank, int address, int bytes)
    {
        if (bank is < 0 or >= 64 || bytes < 1 || address < (bank == 0 ? 0 : 0x4000) ||
            address + bytes > (bank == 0 ? 0x4000 : 0x8000))
        {
            throw new InvalidDataException("Invalid THPS3 source extent");
        }

        return bank == 0 ? address : bank * 0x4000 + address - 0x4000;
    }

    private static ushort U16(byte[] bytes, int at)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at, 2));
    }

    private static void AddOwner(Dictionary<ushort, List<Owner>> owners, ushort address, Owner owner)
    {
        if (!owners.TryGetValue(address, out var list))
        {
            list = [];
            owners.Add(address, list);
        }

        if (!list.Contains(owner))
        {
            list.Add(owner);
        }
    }

    public sealed record Source(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256);

    public sealed record Owner(
        string Role,
        Source Source,
        int? Index = null,
        int? Field = null,
        ushort? RamAddress = null);

    public sealed record Pointer(int Index, Source Source, ushort Address);

    public sealed record FrameWord(int Index, ushort RawWord)
    {
        public int SourceFrameIndex => RawWord & 0xFFF;
        public byte Orientation => (byte)((RawWord >> 8) & 0x60);
        public bool UninterpretedBit12 => (RawWord & 0x1000) != 0;
    }

    public sealed record Clip(Source Source, bool Loop, IReadOnlyList<FrameWord> Frames, IReadOnlyList<Owner> Owners)
    {
        public ushort Address => Source.Address;
        public int FrameCount => Frames.Count;
        public string GroupScope => GroupPolicy;
    }

    public sealed record SelectorTable(
        SelectorKind Kind,
        Source Source,
        IReadOnlyList<Pointer> Pointers,
        IReadOnlyList<Owner> Owners)
    {
        public ushort Address => Source.Address;
    }

    public sealed record SlopeRoot(
        Source Source,
        IReadOnlyList<Pointer> Pointers,
        IReadOnlyList<int> ControllerSlopeSelectors,
        IReadOnlyList<Owner> Owners)
    {
        public ushort Address => Source.Address;

        public string ControllerPolicy =>
            "Fixed384B masks all eight source positions; controller42B3 restricts root4628 to slopes0/1 and otherwise selects4000. This gate is metadata, not a restriction invented for384B";
    }

    public sealed record PhaseDescriptor(
        Source Source,
        byte TrickSelector,
        ushort Rate,
        IReadOnlyList<Pointer> Fields,
        Owner Owner);

    public sealed record CallbackRecord(int Index, ushort ConditionAddress, IReadOnlyList<ushort> Callbacks);

    public sealed record CallbackTable(Source Source, IReadOnlyList<CallbackRecord> Records);

    public sealed record SpeedOrientationTable(Source Source, IReadOnlyList<Pointer> Pointers, Owner Owner);
}
