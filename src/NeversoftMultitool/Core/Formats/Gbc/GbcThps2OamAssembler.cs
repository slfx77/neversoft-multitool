using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Bounded original THPS2 object/camera assembly into the current mapped WRAM OAM shadow.</summary>
public sealed class GbcThps2OamAssembler
{
    public const int NativeWramBytes = 8192;
    public const int NativeHramBytes = 5;
    public const int NativeContractBytes = 1113;
    public const string StatePolicy =
        "Explicit fixed C000..CFFF and current mapped D000..DFFF, FFFA..FFFE, and WRAM bank1..7. Twenty primary and four secondary 39-byte objects; source ROM templates and caller-owned C402 runtime template. CPU stack, ROM-bank wrapper and clock remain external";
    public const string AssemblyPolicy =
        "Original bank8:4000 batch or40A6 draw helper. Camera status bit7 mutates selected coordinates before visible bit6 assembly; only primary slot7 gets screen shake. Secondary group resets cursor to DE00 while retaining capacity. Tail clearing writes only Y=F0 from the actual cursor; untouched bytes and ownership remain stale. Graphics uploads and hardware OAM submission remain separate";

    private static readonly int[] ContractAddresses =
    [
        0xC007, 0xC014, 0xC015, 0xC016, 0xC017, 0xC025, 0xC026, 0xC027,
        0xC191, 0xC197, 0xC467, 0xC468,
        .. Enumerable.Range(0xC800, 936), .. Enumerable.Range(0xDE00, 160),
        0xFFFA, 0xFFFB, 0xFFFC, 0xFFFD, 0xFFFE
    ];
    private readonly GbcThps2SpriteCatalog _catalog;
    private readonly Dictionary<ushort, byte[]> _templates;
    private MutableState _state;
    private ulong _ordinal;

    private GbcThps2OamAssembler(GbcThps2SpriteCatalog catalog, MutableState state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _templates = catalog.Templates.ToDictionary(frame => frame.Address, frame => catalog.ReadSource(frame.Source));
        _state = state;
        _ordinal = ordinal;
    }

    public static IReadOnlyList<int> NativeAddresses { get; } = Array.AsReadOnly(ContractAddresses);

    public static GbcThps2OamAssembler Restore(GbcThps2SpriteCatalog catalog,
        ReadOnlySpan<byte> nativeWram, ReadOnlySpan<byte> nativeHram, byte wramBank = 1, ulong operationOrdinal = 0)
    {
        return new GbcThps2OamAssembler(catalog, CopyNative(nativeWram, nativeHram, wramBank), operationOrdinal);
    }

    public static GbcThps2OamAssembler Restore(GbcThps2SpriteCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GbcThps2OamAssembler(catalog, snapshot.CopyState(), snapshot.OperationOrdinal);
    }

    public void RestoreNativeState(ReadOnlySpan<byte> nativeWram, ReadOnlySpan<byte> nativeHram,
        byte wramBank = 1, ulong operationOrdinal = 0)
    {
        var replacement = CopyNative(nativeWram, nativeHram, wramBank);
        _state = replacement;
        _ordinal = operationOrdinal;
    }

    public Snapshot CaptureState() => new(_state, _ordinal);

    public OperationResult AdvanceCall(ushort initialCursor = 0xDE00, ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        return Execute(false, 0xC800, initialCursor, bounds, token);
    }

    /// <summary>Original40A6 only: supplied coordinates already reflect any caller's camera step.</summary>
    public OperationResult DrawObject(ushort objectAddress, ushort cursor = 0xDE00,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        if (objectAddress < 0xC800 || objectAddress >= 0xCBA8 || (objectAddress - 0xC800) % 39 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(objectAddress));
        }

        return Execute(true, objectAddress, cursor, bounds, token);
    }

    private OperationResult Execute(bool objectOnly, ushort address, ushort cursor,
        ExecutionBounds? requestedBounds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bounds = requestedBounds ?? new ExecutionBounds();
        if (bounds.MaximumPieces is < 1 or > 6120 || bounds.MaximumWrites is < 1 or > 8192)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedBounds));
        }

        var ordinal = checked(_ordinal + 1);
        var work = new Work(this, _state.Clone(), bounds, token, cursor);
        if (objectOnly)
        {
            if (work.Read(0xFFFA) is < 1 or > 40)
            {
                throw new InvalidDataException("A direct THPS2 draw helper requires1..40 remaining OAM entries");
            }

            work.Draw(address);
        }
        else
        {
            work.Batch();
        }

        token.ThrowIfCancellationRequested();
        _state = work.State;
        _ordinal = ordinal;
        return new OperationResult(CaptureState(), (ushort)work.Cursor, work.Writes.AsReadOnly(),
            work.Objects.AsReadOnly(), work.Pieces.AsReadOnly(), work.Emitted.AsReadOnly());
    }

    private static MutableState CopyNative(ReadOnlySpan<byte> wram, ReadOnlySpan<byte> hram, byte bank)
    {
        if (wram.Length != NativeWramBytes || hram.Length != NativeHramBytes || bank is < 1 or > 7)
        {
            throw new ArgumentException("THPS2 OAM state requires8192 mapped WRAM bytes, five HRAM bytes and WRAM bank1..7");
        }

        return new MutableState { Wram = wram.ToArray(), Hram = hram.ToArray(), WramBank = bank };
    }

    public sealed record ExecutionBounds(int MaximumPieces = 6120, int MaximumWrites = 8192);
    public sealed record ByteWrite(ushort InstructionAddress, ushort Address, byte Value);
    public sealed record PieceOwner(ushort ObjectAddress, int Kind, int FrameIndex, ushort FrameAddress,
        int PieceIndex, ushort PieceAddress, GbcThps2SpriteCatalog.Source PointerSource, bool RuntimeTemplate);
    public sealed record EmittedPiece(int OamIndex, PieceOwner Owner);
    public sealed record OperationResult(Snapshot State, ushort PieceCursor, IReadOnlyList<ByteWrite> OrderedWrites,
        IReadOnlyList<ushort> ObjectVisits, IReadOnlyList<ushort> PieceVisits, IReadOnlyList<EmittedPiece> EmittedPieces);

    public sealed class Snapshot
    {
        private readonly MutableState _state;
        internal Snapshot(MutableState state, ulong ordinal)
        {
            _state = state.Clone();
            NativeWram = Array.AsReadOnly(_state.Wram);
            NativeHram = Array.AsReadOnly(_state.Hram);
            OamOwners = Array.AsReadOnly(_state.Owners);
            WramBank = state.WramBank;
            OperationOrdinal = ordinal;
        }

        public IReadOnlyList<byte> NativeWram { get; }
        public IReadOnlyList<byte> NativeHram { get; }
        public IReadOnlyList<PieceOwner?> OamOwners { get; }
        public byte WramBank { get; }
        public ulong OperationOrdinal { get; }
        public byte RemainingPieces => _state.Hram[0];
        public byte[] CopyWram() => (byte[])_state.Wram.Clone();
        public byte[] CopyHram() => (byte[])_state.Hram.Clone();
        public byte[] CopyOam() => _state.Wram.AsSpan(0x1E00, 160).ToArray();
        public byte[] CopyNativeContract() => ContractAddresses.Select(address => address >= 0xFFFA
            ? _state.Hram[address - 0xFFFA] : _state.Wram[address - 0xC000]).ToArray();
        public string NativeContractSha256 => Convert.ToHexStringLower(SHA256.HashData(CopyNativeContract()));
        internal MutableState CopyState() => _state.Clone();
    }

    internal sealed class MutableState
    {
        internal byte[] Wram = [];
        internal byte[] Hram = [];
        internal byte WramBank;
        internal PieceOwner?[] Owners = new PieceOwner?[40];
        internal MutableState Clone() => new()
        {
            Wram = (byte[])Wram.Clone(), Hram = (byte[])Hram.Clone(), WramBank = WramBank,
            Owners = (PieceOwner?[])Owners.Clone()
        };
    }

    private sealed class Work(GbcThps2OamAssembler owner, MutableState state, ExecutionBounds bounds,
        CancellationToken token, ushort cursor)
    {
        internal readonly MutableState State = state;
        internal readonly List<ByteWrite> Writes = [];
        internal readonly List<ushort> Objects = [];
        internal readonly List<ushort> Pieces = [];
        internal readonly List<EmittedPiece> Emitted = [];
        internal int Cursor = cursor;

        internal byte Read(int address) => address >= 0xFFFA
            ? State.Hram[address - 0xFFFA] : State.Wram[address - 0xC000];
        private ushort Word(int address) => BinaryPrimitives.ReadUInt16LittleEndian(State.Wram.AsSpan(address - 0xC000, 2));

        private void Put(ushort pc, int address, int value)
        {
            token.ThrowIfCancellationRequested();
            if (Writes.Count >= bounds.MaximumWrites)
            {
                throw new InvalidDataException("THPS2 assembly exceeds its ordered write bound");
            }

            var data = (byte)value;
            if (address >= 0xFFFA)
            {
                State.Hram[address - 0xFFFA] = data;
            }
            else
            {
                State.Wram[address - 0xC000] = data;
            }

            Writes.Add(new ByteWrite(pc, (ushort)address, data));
        }

        private void Camera(int address)
        {
            var flags = Read(address + 1);
            if ((flags & 2) != 0)
            {
                var value = Word(address + 8) + (sbyte)Read(0xC191);
                Put(0x4088, address + 8, value);
                Put(0x408B, address + 9, value >> 8);
            }

            if ((flags & 1) != 0)
            {
                var value = Word(address + 13) + (sbyte)Read(0xC197);
                Put(0x409F, address + 13, value);
                Put(0x40A2, address + 14, value >> 8);
            }
        }

        internal void Draw(ushort address)
        {
            token.ThrowIfCancellationRequested();
            Objects.Add(address);
            var flags = Read(address + 1) & 0xF0;
            Put(0x40B2, 0xFFFE, Read(address + 2));
            var y = (ushort)(Word(address + 8) - ((flags & 64) != 0 ? 16 : 0));
            var x = (ushort)(Word(address + 13) - ((flags & 32) != 0 ? 8 : 0));
            Put((ushort)((flags & 64) != 0 ? 0x40C4 : 0x40CF), 0xC014, y);
            Put((ushort)((flags & 64) != 0 ? 0x40CA : 0x40D3), 0xC015, y >> 8);
            Put((ushort)((flags & 32) != 0 ? 0x40E0 : 0x40EB), 0xC016, x);
            Put((ushort)((flags & 32) != 0 ? 0x40E6 : 0x40EF), 0xC017, x >> 8);
            Put(0x40F5, 0xFFFD, Read(address + 17));
            if (Read(0xC007) != 0)
            {
                if (Read(0xC467) != 0)
                {
                    var value = Word(0xC014) + (sbyte)Read(0xC467);
                    Put(0x410F, 0xC014, value);
                    Put(0x4116, 0xC015, value >> 8);
                }

                if (Read(0xC468) != 0)
                {
                    var value = Word(0xC016) + (sbyte)Read(0xC468);
                    Put(0x412B, 0xC016, value);
                    Put(0x4132, 0xC017, value >> 8);
                }
            }

            var kind = Read(address) & 31;
            var frameIndex = (Read(address + 3) + Read(address + 4)) & 127;
            if (kind >= owner._catalog.TemplateTables.Count ||
                frameIndex >= owner._catalog.TemplateTables[kind].References.Count)
            {
                throw new InvalidDataException("THPS2 frame selector is outside its source-owned pointer table");
            }

            var reference = owner._catalog.TemplateTables[kind].References[frameIndex];
            var runtime = reference.Template is null;
            if (runtime && reference.Address != 0xC402)
            {
                throw new InvalidDataException("Unowned THPS2 runtime template");
            }

            var data = runtime ? null : owner._templates[reference.Address];
            var count = runtime ? Read(reference.Address) : data![0];
            y = Word(0xC014);
            x = Word(0xC016);
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (Pieces.Count >= bounds.MaximumPieces)
                {
                    throw new InvalidDataException("THPS2 assembly exceeds its source piece bound");
                }

                var pieceAddress = reference.Address + 1 + index * 5;
                // Stack bytes belong to a real caller; a portable assembly call cannot invent them.
                if (runtime && (pieceAddress < 0xC402 || pieceAddress + 5 > 0xD000 ||
                                (pieceAddress < 0xC800 && pieceAddress + 5 > 0xC7E0)))
                {
                    throw new InvalidDataException("Runtime THPS2 piece requires bytes outside the bounded template contract");
                }

                Pieces.Add((ushort)pieceAddress);
                var offset = index * 5 + 1;
                var dy = runtime ? Read(pieceAddress) : data![offset];
                var dx = runtime ? Read(pieceAddress + 1) : data![offset + 1];
                var py = (ushort)(y + (sbyte)((flags & 64) != 0 ? (byte)-dy : dy));
                if (py >= 160)
                {
                    continue;
                }

                Put(0x4175, 0xFFFB, py);
                var px = (ushort)(x + (sbyte)((flags & 32) != 0 ? (byte)-dx : dx));
                if (px >= 168)
                {
                    continue;
                }

                CheckCursor(Cursor);
                var tile = runtime ? Read(pieceAddress + 2) : data![offset + 2];
                var xor = runtime ? Read(pieceAddress + 3) : data![offset + 3];
                var or = runtime ? Read(pieceAddress + 4) : data![offset + 4];
                var outputIndex = (Cursor - 0xDE00) / 4;
                Put(0x41A1, Cursor++, py);
                Put(0x41A4, Cursor++, px);
                Put(0x41AB, Cursor++, tile + Read(0xFFFD));
                Put(0x41B5, Cursor++, ((xor ^ flags) | or) + Read(0xFFFE));
                var pieceOwner = new PieceOwner(address, kind, frameIndex, reference.Address, index,
                    (ushort)pieceAddress, reference.Pointer, runtime);
                State.Owners[outputIndex] = pieceOwner;
                Emitted.Add(new EmittedPiece(outputIndex, pieceOwner));
                Put(0x41BA, 0xFFFA, Read(0xFFFA) - 1);
                if (Read(0xFFFA) == 0)
                {
                    return;
                }
            }
        }

        internal void Batch()
        {
            if (Read(0xC025) == 0)
            {
                return;
            }

            Put(0x4007, 0xFFFA, 40);
            for (var group = 0; group < 2; group++)
            {
                if (Read(group == 0 ? 0xC026 : 0xC027) == 0)
                {
                    continue;
                }

                Cursor = 0xDE00;
                if (group == 1)
                {
                    Put(0x403E, 0xC007, 0);
                }

                for (var index = 0; index < (group == 0 ? 20 : 4); index++)
                {
                    token.ThrowIfCancellationRequested();
                    var address = (group == 0 ? 0xC800 : 0xCB0C) + index * 39;
                    if (group == 0)
                    {
                        Put(0x401D, 0xC007, index == 7 ? 13 : 0);
                    }

                    if ((Read(address) & 128) != 0)
                    {
                        Camera(address);
                    }

                    if ((Read(address) & 64) != 0)
                    {
                        Draw((ushort)address);
                    }

                    if (Read(0xFFFA) == 0)
                    {
                        return;
                    }
                }
            }

            for (var index = 0; index < Read(0xFFFA); index++)
            {
                var address = Cursor + index * 4;
                CheckCursor(address);
                Put(0x406A, address, 0xF0);
                State.Owners[(address - 0xDE00) / 4] = null;
            }
        }

        private static void CheckCursor(int address)
        {
            if (address is < 0xDE00 or > 0xDE9C || (address & 3) != 0)
            {
                throw new InvalidDataException("THPS2 OAM cursor exceeds the aligned160-byte shadow contract");
            }
        }
    }
}
