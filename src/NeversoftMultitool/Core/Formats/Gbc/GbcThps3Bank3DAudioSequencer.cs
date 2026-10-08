namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Explicit bank3D sequence calls and full native state; no game queue, interrupt clock, APU or PCM.</summary>
public sealed partial class GbcThps3Bank3DAudioSequencer
{
    public enum WorkPhase
    {
        TimerInitialize,
        Primary,
        Secondary,
        Update
    }

    public enum InterruptActionKind
    {
        Disable,
        Enable
    }

    public const int NativeStateBytes = 111;
    public const int NativeStateAddress = 0xC400;
    public const int DriverBank = 0x3D;
    public const int PrimarySlotCount = 32;
    private static readonly int[] ChannelBases = [0, 0x17, 0x2E, 0x46];
    private readonly GbcThps3AudioCatalog _catalog;
    private readonly byte[] _memory;
    private readonly byte[] _state;
    private ExecutionBounds _bounds = new();
    private ulong _ordinal;
    private WorkPhase _phase;
    private int _reads;
    private CancellationToken _token;
    private HardwareInputs _hardware;
    private List<RegisterWrite> _writes = [];
    private List<CartridgeControlWrite> _cartridgeWrites = [];
    private List<InterruptAction> _interruptActions = [];
    private List<StreamRequest> _streamRequests = [];

    private GbcThps3Bank3DAudioSequencer(GbcThps3AudioCatalog catalog, byte[] state, ulong ordinal)
    {
        _catalog = catalog;
        _memory = catalog.ReadBank3DSequencerMemory();
        _state = state;
        _ordinal = ordinal;
    }

    /// <summary>Restore all111 bytes explicitly. No native zero-filled cold initializer is established for bank3D.</summary>
    public static GbcThps3Bank3DAudioSequencer Restore(GbcThps3AudioCatalog catalog,
        ReadOnlySpan<byte> nativeState, ulong writeOrdinal = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeState.Length != NativeStateBytes)
        {
            throw new ArgumentException("Expected all 111 native bank3D driver bytes", nameof(nativeState));
        }
        return new GbcThps3Bank3DAudioSequencer(catalog, nativeState.ToArray(), writeOrdinal);
    }

    public static GbcThps3Bank3DAudioSequencer Restore(GbcThps3AudioCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes is not { Count: NativeStateBytes })
        {
            throw new InvalidDataException("Incompatible THPS3 bank3D audio snapshot");
        }
        return Restore(catalog, snapshot.NativeBytes.ToArray(), snapshot.WriteOrdinal);
    }

    public Snapshot CaptureState() => new(_catalog.RomSha256, Array.AsReadOnly((byte[])_state.Clone()), _ordinal);

    /// <summary>Borrow the shared eight-byte stream state at this exact full-state boundary.</summary>
    public WaveStreamBoundary CaptureWaveStreamBoundary()
    {
        return new WaveStreamBoundary(CaptureState(), new GbcThps3WaveStream.Snapshot(_catalog.RomSha256,
            Array.AsReadOnly(_state.AsSpan(0x67, GbcThps3WaveStream.NativeStateBytes).ToArray()), _ordinal));
    }

    /// <summary>Merge an explicitly serviced stream after verifying that its borrowed full-state boundary is current.</summary>
    public Snapshot ApplyWaveStreamBoundary(WaveStreamBoundary boundary, GbcThps3WaveStream.Snapshot returnedState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boundary);
        ArgumentNullException.ThrowIfNull(boundary.SequenceState);
        ArgumentNullException.ThrowIfNull(boundary.StreamState);
        ArgumentNullException.ThrowIfNull(returnedState);
        cancellationToken.ThrowIfCancellationRequested();
        var sequence = boundary.SequenceState;
        var borrowed = boundary.StreamState;
        if (sequence.RomSha256 != _catalog.RomSha256 || sequence.NativeBytes is not { Count: NativeStateBytes }
            || sequence.WriteOrdinal != _ordinal || !sequence.NativeBytes.SequenceEqual(_state)
            || borrowed.RomSha256 != _catalog.RomSha256 || borrowed.NativeBytes is not { Count: 8 }
            || borrowed.WriteOrdinal != _ordinal || !borrowed.NativeBytes.SequenceEqual(_state.Skip(0x67))
            || returnedState.RomSha256 != _catalog.RomSha256 || returnedState.NativeBytes is not { Count: 8 }
            || returnedState.WriteOrdinal < _ordinal)
        {
            throw Invalid("Stale or incompatible shared wave-stream boundary");
        }
        var bytes = returnedState.NativeBytes.ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        bytes.CopyTo(_state, 0x67);
        _ordinal = returnedState.WriteOrdinal;
        return CaptureState();
    }

    public OperationResult InitializeTimer(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
        => Execute(WorkPhase.TimerInitialize, hardware, bounds, TimerInitialize, cancellationToken);

    public OperationResult SelectPrimary(int slot, HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if ((uint)slot >= PrimarySlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }
        return Execute(WorkPhase.Primary, hardware, bounds, () => Primary(slot), cancellationToken);
    }

    public RequestResult RequestSecondary(int slot, HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if (slot is not (>= 0 and < 8) and not 31)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }
        var accepted = false;
        var result = Execute(WorkPhase.Secondary, hardware, bounds, () => accepted = Secondary(slot), cancellationToken);
        return new RequestResult(accepted, result);
    }

    /// <summary>One original4006 call with current NR51/IE supplied by the caller; no timer is inserted.</summary>
    public OperationResult AdvanceUpdate(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
        => Execute(WorkPhase.Update, hardware, bounds, Update, cancellationToken);

    private OperationResult Execute(WorkPhase phase, HardwareInputs hardware, ExecutionBounds? bounds,
        Action action, CancellationToken token)
    {
        bounds ??= new ExecutionBounds();
        if (bounds.MaxSourceReads is < 1 or > 1000000 || bounds.MaxRegisterWrites is < 1 or > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        var checkpoint = (byte[])_state.Clone();
        var ordinal = _ordinal;
        _bounds = bounds;
        _token = token;
        _phase = phase;
        _reads = 0;
        _hardware = hardware;
        _writes = [];
        _cartridgeWrites = [];
        _interruptActions = [];
        _streamRequests = [];
        try
        {
            token.ThrowIfCancellationRequested();
            action();
            token.ThrowIfCancellationRequested();
            return new OperationResult(CaptureState(), _writes.AsReadOnly(), _reads, _hardware,
                _interruptActions.AsReadOnly(), _streamRequests.AsReadOnly())
            {
                CartridgeControlWrites = _cartridgeWrites.AsReadOnly()
            };
        }
        catch
        {
            checkpoint.CopyTo(_state, 0);
            _ordinal = ordinal;
            _writes = [];
            _cartridgeWrites = [];
            _interruptActions = [];
            _streamRequests = [];
            throw;
        }
    }

    private void Primary(int slot)
    {
        var pointer = 0x485A + slot * 14;
        var rate = Read(pointer++);
        var mask = Read(pointer++);
        for (var channel = 0; channel < 4; channel++)
        {
            if ((mask & (1 << channel)) == 0)
            {
                continue;
            }
            var at = ChannelBases[channel];
            PutWord(at + 5, ReadWord(pointer));
            pointer += 2;
            PutWord(at + 2, 0x47BF);
            _state[at] = _state[at + 1] = 1;
            _state[0x62 + channel] = rate;
            if (channel is 0 or 1 or 3)
            {
                _state[at + 7] = 0;
                _state[at + 9] = 1;
            }
            if (channel == 0)
            {
                PutWord(at + 0xE, 0);
                _state[at + 0xB] = 1;
            }
        }
    }

    private bool Secondary(int slot)
    {
        if (slot < 8)
        {
            return RequestStream(slot);
        }
        const int pointer = 0x4850;
        if (_state[0x5F] != 255 && ((_state[0x66] - 1 - Read(pointer)) & 128) == 0)
        {
            return false;
        }
        _state[0x66] = Read(pointer);
        if (_state[0x5F] is 0x17 or 0x46)
        {
            var old = _state[0x5F];
            _state[old + 9] = _state[old + 7] = 1;
        }
        PutWord(0x58, ReadWord(pointer + 1));
        PutWord(0x5F, NativeStateAddress + (Read(pointer + 3) == 2 ? 0x17 : 0x46));
        _state[0x56] = _state[0x57] = 1;
        _state[0x61] = 0;
        return true;
    }

    private bool RequestStream(int slot)
    {
        if ((uint)slot >= GbcThps3AudioCatalog.StreamCount)
        {
            throw Invalid("Wave event requests an unowned stream selector");
        }
        var pointer = 0x54BE + 6 * slot;
        var priority = Read(pointer);
        var accepted = priority == 1 || _state[0x6E] == 0;
        _streamRequests.Add(new StreamRequest(slot, _state[0x6E], priority, accepted, _catalog.Streams[slot].Descriptor));
        if (!accepted)
        {
            return false;
        }
        _state[0x6E] = priority;
        var sourcePointer = ReadWord(pointer + 1);
        var blocks = ReadWord(pointer + 3);
        _state[0x6A] = Read(pointer + 5);
        Emit(0x4772, 0x1A, 0);
        Emit(0x4778, 0x25, _hardware.Nr51 | 0x44);
        Emit(0x477C, 0x1B, 0x80);
        Emit(0x4780, 0x1C, 0x20);
        Emit(0x4783, 0x1D, 0);
        _state[0x69] = 1;
        Emit(0x478D, 0xFF, _hardware.InterruptEnable | 4);
        _interruptActions.Add(new InterruptAction(0x478F, InterruptActionKind.Disable, _ordinal));
        PutWord(0x6B, sourcePointer);
        PutWord(0x67, blocks);
        _interruptActions.Add(new InterruptAction(0x47A1, InterruptActionKind.Enable, _ordinal));
        return true;
    }

    private void TimerInitialize()
    {
        PutWord(0x67, 0);
        Emit(0x475C, 5, 0xE0);
        Emit(0x475E, 6, 0xE0);
        Emit(0x4762, 7, 4);
        _state[0x6E] = _state[0x69] = 0;
    }

    private int Parameter(int counter, int width)
    {
        var pointer = Word(counter + 1);
        if (Decrement(counter))
        {
            pointer = (pointer + width) & 65535;
            var duration = Read(pointer++);
            if (duration == 0)
            {
                pointer = ReadWord(pointer);
                duration = Read(pointer++);
            }
            _state[counter] = duration;
        }
        PutWord(counter + 1, pointer);
        return width == 1 ? Read(pointer) : ReadWord(pointer);
    }

    private byte Read(int address)
    {
        _token.ThrowIfCancellationRequested();
        if (++_reads > _bounds.MaxSourceReads)
        {
            throw Invalid("Source-read bound exceeded");
        }
        address &= 65535;
        if (address < _memory.Length)
        {
            return _memory[address];
        }
        throw Invalid($"Sequence data address {address:X4} leaves immutable ROM; mutable payload aliasing requires separate source-order handling");
    }
    private int ReadWord(int address) => Read(address) | Read(address + 1) << 8;
    private int Word(int at) => _state[at] | _state[at + 1] << 8;
    private void Put(int at, int value) => _state[at] = unchecked((byte)value);
    private void PutWord(int at, int value)
    {
        Put(at, value);
        Put(at + 1, value >> 8);
    }

    private bool Decrement(int at)
    {
        Put(at, _state[at] - 1);
        return _state[at] == 0;
    }

    private void Emit(int pc, int register, int value)
    {
        _token.ThrowIfCancellationRequested();
        var address = 0xFF00 | register;
        if (address is not (>= 0xFF10 and <= 0xFF26) and not (0xFF05 or 0xFF06 or 0xFF07 or 0xFFFF))
        {
            throw Invalid($"Address {address:X4} requires explicit external output handling");
        }
        var data = unchecked((byte)value);
        _writes.Add(new RegisterWrite(ClaimWriteOrdinal(), _phase, DriverBank, DriverBank, (ushort)pc, (ushort)address, data));
        if (address == 0xFF25)
        {
            _hardware = _hardware with { Nr51 = data };
        }
        if (address == 0xFFFF)
        {
            _hardware = _hardware with { InterruptEnable = data };
        }
    }

    private void EmitCartridgeControl(byte value)
    {
        _cartridgeWrites.Add(new CartridgeControlWrite(ClaimWriteOrdinal(), _phase, DriverBank,
            DriverBank, 0x4541, 0, value));
    }

    private ulong ClaimWriteOrdinal()
    {
        _token.ThrowIfCancellationRequested();
        if (_writes.Count + _cartridgeWrites.Count >= _bounds.MaxRegisterWrites)
        {
            throw Invalid("Emitted bus-write bound exceeded");
        }
        if (_ordinal == ulong.MaxValue)
        {
            throw Invalid("Emitted bus-write ordinal exceeds its range");
        }
        return ++_ordinal;
    }
    private InvalidDataException Invalid(string reason) => new($"{reason}; ROM={_catalog.RomSha256}, bank=3D");

    public readonly record struct HardwareInputs(byte Nr51, byte InterruptEnable);
    /// <summary>MaxRegisterWrites bounds all emitted bus writes, including separate cartridge-control writes.</summary>
    public sealed record ExecutionBounds(int MaxSourceReads = 4096, int MaxRegisterWrites = 64);
    public sealed record Snapshot(string RomSha256, IReadOnlyList<byte> NativeBytes, ulong WriteOrdinal);
    public sealed record RegisterWrite(ulong Ordinal, WorkPhase Phase, int CodeBank, int MappedBank,
        ushort InstructionAddress, ushort Register, byte Value);
    /// <summary>A cartridge bus effect, ordered with register writes; it never changes the immutable ROM bytes.</summary>
    public sealed record CartridgeControlWrite(ulong Ordinal, WorkPhase Phase, int CodeBank, int MappedBank,
        ushort InstructionAddress, ushort Address, byte Value);
    public sealed record InterruptAction(ushort InstructionAddress, InterruptActionKind Kind, ulong AfterWriteOrdinal);
    public sealed record StreamRequest(int Slot, byte PreviousPriority, byte SourcePriority, bool Accepted,
        GbcThps3AudioCatalog.SourceRange DescriptorSource);
    public sealed record OperationResult(Snapshot State, IReadOnlyList<RegisterWrite> Writes, int SourceReads,
        HardwareInputs Hardware, IReadOnlyList<InterruptAction> InterruptActions, IReadOnlyList<StreamRequest> StreamRequests)
    {
        public IReadOnlyList<CartridgeControlWrite> CartridgeControlWrites { get; init; } = [];
    }
    public sealed record RequestResult(bool Accepted, OperationResult Operation);
    public sealed record WaveStreamBoundary(Snapshot SequenceState, GbcThps3WaveStream.Snapshot StreamState);
}
