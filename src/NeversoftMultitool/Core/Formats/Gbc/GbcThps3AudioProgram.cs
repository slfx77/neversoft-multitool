namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Explicit THPS3 game audio requests and driver calls; no cold state, interrupt schedule, APU or PCM.</summary>
public sealed partial class GbcThps3AudioProgram
{
    public const int NativeStateBytes = 154;
    public const int DriverStateBytes = 111;
    public const int QueueCapacity = 16;
    private const int ContextAddress = 0xC974;
    private readonly GbcThps3AudioCatalog _catalog;
    private readonly byte[] _state;
    private readonly byte[] _selectors;
    private int _mappedBank;
    private ulong _ordinal;
    private WorkPhase _phase;
    private HardwareInputs _hardware;
    private ExecutionBounds _bounds = new();
    private CancellationToken _token;
    private int _reads;
    private List<RegisterWrite> _writes = [];
    private List<CartridgeControlWrite> _cartridgeWrites = [];
    private List<DriverCall> _driverCalls = [];
    private List<InterruptAction> _actions = [];
    private List<QueueAppend> _appends = [];
    private SelectionDisposition? _selection;

    private GbcThps3AudioProgram(GbcThps3AudioCatalog catalog, byte[] state, int mappedBank, ulong ordinal)
    {
        _catalog = catalog;
        _state = state;
        _selectors = catalog.ReadGameSelectorTable();
        _mappedBank = mappedBank;
        _ordinal = ordinal;
    }

    /// <summary>Restore the driver111 plus wrapper43 bytes and the caller's current ROM mapping.</summary>
    public static GbcThps3AudioProgram Restore(GbcThps3AudioCatalog catalog, ReadOnlySpan<byte> nativeState,
        int mappedBank, ulong writeOrdinal = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeState.Length != NativeStateBytes)
        {
            throw new ArgumentException("Expected all 154 native THPS3 audio bytes", nameof(nativeState));
        }
        if ((uint)mappedBank >= 64)
        {
            throw new ArgumentOutOfRangeException(nameof(mappedBank));
        }
        return new GbcThps3AudioProgram(catalog, nativeState.ToArray(), mappedBank, writeOrdinal);
    }

    public static GbcThps3AudioProgram Restore(GbcThps3AudioCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes is not { Count: NativeStateBytes })
        {
            throw new InvalidDataException("Incompatible THPS3 audio program snapshot");
        }
        return Restore(catalog, snapshot.NativeBytes.ToArray(), snapshot.MappedBank, snapshot.WriteOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_catalog.RomSha256, Array.AsReadOnly((byte[])_state.Clone()), _mappedBank, _ordinal);
    }

    /// <summary>Original2196 against supplied state. Uninitialized driver pointers remain uninitialized.</summary>
    public OperationResult Initialize(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Initialize, hardware, bounds, () =>
        {
            Put(0xC97B, 0);
            Put(0xC978, 0);
            Put(0xC976, 255);
            ResetQueue();
            Put(0xC977, 128);
            MapDriver(true);
            InvokeDriver(0x4009);
            InvokeDriver(0x4000, 0);
        }, cancellationToken);
    }

    public OperationResult ResetQueuedRequests(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.ResetQueue, hardware, bounds, ResetQueue, cancellationToken);
    }

    /// <summary>Publish one raw C/B record; driver selector and dispatch ownership are checked when drained.</summary>
    public OperationResult AppendRequest(byte command, byte value, HardwareInputs hardware,
        ExecutionBounds? bounds = null, CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Append, hardware, bounds, () => Append(command, value), cancellationToken);
    }

    public OperationResult SelectGameSound(int selector, HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if ((uint)selector >= GbcThps3AudioCatalog.GameSelectorCount)
        {
            throw new ArgumentOutOfRangeException(nameof(selector));
        }
        return Execute(WorkPhase.Select, hardware, bounds, () => Select(selector), cancellationToken);
    }

    public OperationResult EnqueueStop(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Stop, hardware, bounds, () =>
        {
            Append(2, 0);
            Put(0xC976, 255);
        }, cancellationToken);
    }

    public OperationResult EnqueuePause(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Pause, hardware, bounds, () => Append(3, 0), cancellationToken);
    }

    public OperationResult EnqueueResume(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Resume, hardware, bounds, () => Append(4, 0), cancellationToken);
    }

    /// <summary>Original22B2. A changed mode requires the current driver already mapped, as in the native caller.</summary>
    public OperationResult SwitchDriver(DriverMode mode, HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if (mode is not DriverMode.Bank3F and not DriverMode.Bank3D)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        return Execute(WorkPhase.Switch, hardware, bounds, () => Switch((byte)mode), cancellationToken);
    }

    /// <summary>Original2259: map, drain published records, reset count/pointer, and conditionally update once.</summary>
    public OperationResult ProcessQueuedRequests(HardwareInputs hardware, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Drain, hardware, bounds, Drain, cancellationToken);
    }

    /// <summary>Borrow stream8 together with the complete current program boundary; service time remains external.</summary>
    public WaveStreamBoundary CaptureWaveStreamBoundary()
    {
        if (Get(0xC977) == 0)
        {
            throw Invalid("The shared stream state belongs to the nonzero bank3D mode");
        }
        return new WaveStreamBoundary(CaptureState(), new GbcThps3WaveStream.Snapshot(_catalog.RomSha256,
            Array.AsReadOnly(_state.AsSpan(0x67, 8).ToArray()), _ordinal));
    }

    public Snapshot ApplyWaveStreamBoundary(WaveStreamBoundary boundary, GbcThps3WaveStream.Snapshot returnedState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boundary);
        ArgumentNullException.ThrowIfNull(boundary.ProgramState);
        ArgumentNullException.ThrowIfNull(boundary.StreamState);
        ArgumentNullException.ThrowIfNull(returnedState);
        cancellationToken.ThrowIfCancellationRequested();
        var program = boundary.ProgramState;
        var stream = boundary.StreamState;
        if (Get(0xC977) == 0 || program.RomSha256 != _catalog.RomSha256
            || program.NativeBytes is not { Count: NativeStateBytes } || program.MappedBank != _mappedBank
            || program.WriteOrdinal != _ordinal || !program.NativeBytes.SequenceEqual(_state)
            || stream.RomSha256 != _catalog.RomSha256 || stream.NativeBytes is not { Count: 8 }
            || stream.WriteOrdinal != _ordinal || !stream.NativeBytes.SequenceEqual(_state.Skip(0x67).Take(8))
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

    private OperationResult Execute(WorkPhase phase, HardwareInputs hardware, ExecutionBounds? bounds,
        Action action, CancellationToken token)
    {
        bounds ??= new ExecutionBounds();
        if (bounds.MaxSourceReads is < 1 or > 1000000 || bounds.MaxHardwareWrites is < 1 or > 65536
            || bounds.MaxDriverCalls is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        var checkpoint = (byte[])_state.Clone();
        var bank = _mappedBank;
        var ordinal = _ordinal;
        _phase = phase;
        _hardware = hardware;
        _bounds = bounds;
        _token = token;
        _reads = 0;
        _writes = [];
        _cartridgeWrites = [];
        _driverCalls = [];
        _actions = [];
        _appends = [];
        _selection = null;
        try
        {
            token.ThrowIfCancellationRequested();
            action();
            token.ThrowIfCancellationRequested();
            return new OperationResult(CaptureState(), _hardware, _writes.AsReadOnly(), _reads,
                _driverCalls.AsReadOnly(), _actions.AsReadOnly(), _appends.AsReadOnly(), _selection)
            {
                CartridgeControlWrites = _cartridgeWrites.AsReadOnly()
            };
        }
        catch
        {
            checkpoint.CopyTo(_state, 0);
            _mappedBank = bank;
            _ordinal = ordinal;
            throw;
        }
    }

    private byte Get(int address) => _state[DriverStateBytes + address - ContextAddress];

    private void Put(int address, int value)
    {
        _state[DriverStateBytes + address - ContextAddress] = unchecked((byte)value);
    }

    private byte ReadSelector(int offset)
    {
        AddReads(1);
        return _selectors[offset];
    }

    private void AddReads(int count)
    {
        _token.ThrowIfCancellationRequested();
        if (count > _bounds.MaxSourceReads - _reads)
        {
            throw Invalid("Source-read bound exceeded");
        }
        _reads += count;
    }

    private void ResetQueue()
    {
        Put(0xC97D, 0x7F);
        Put(0xC97E, 0xC9);
        Put(0xC97C, 0);
    }

    private bool Append(byte command, byte value)
    {
        var count = Get(0xC97C);
        if (count > QueueCapacity)
        {
            throw Invalid("Restored queue count exceeds its owned capacity");
        }
        if (count == QueueCapacity)
        {
            _appends.Add(new QueueAppend(command, value, false));
            return false;
        }
        var pointer = Get(0xC97D) | Get(0xC97E) << 8;
        if (pointer != 0xC97F + count * 2)
        {
            throw Invalid("Restored queue append pointer does not match its count");
        }
        Put(0xC97B, 0);
        Put(0xC97C, count + 1);
        Put(pointer, value);
        Put(pointer + 1, command);
        pointer += 2;
        Put(0xC97D, pointer);
        Put(0xC97E, pointer >> 8);
        Put(0xC97B, 1);
        _appends.Add(new QueueAppend(command, value, true));
        return true;
    }

    private void Select(int selector)
    {
        if (selector == Get(0xC976))
        {
            _selection = SelectionDisposition.SameSelection;
            return;
        }
        var flags = ReadSelector(selector * 2);
        if (Get((flags & 1) != 0 ? 0xC974 : 0xC975) == 0)
        {
            _selection = SelectionDisposition.Disabled;
            return;
        }
        if ((flags & 1) == 0)
        {
            Put(0xC976, selector);
        }
        var command = (byte)((flags & 128) | ((flags >> 1) & 1));
        _selection = Append(command, ReadSelector(selector * 2 + 1))
            ? SelectionDisposition.Queued : SelectionDisposition.QueueFull;
    }

    private void MapDriver(bool initialize = false)
    {
        var bank = Get(0xC977) == 0 ? 0x3F : 0x3D;
        Emit(initialize ? 0x21AB : 0x229F, 0xFF8B, bank);
        _mappedBank = bank;
        Emit(initialize ? 0x21AD : 0x22A1, 0x2150, bank);
    }

    private void Switch(byte command)
    {
        if (((Get(0xC977) ^ command) & 128) == 0)
        {
            return;
        }
        if (_mappedBank != (Get(0xC977) == 0 ? 0x3F : 0x3D))
        {
            throw Invalid("A mode-changing switch requires the old driver mapped");
        }
        InvokeDriver(0x4000, 0);
        InvokeDriver(0x4006);
        if (Get(0xC977) != 0)
        {
            Emit(0x22A9, 0xFFFF, _hardware.InterruptEnable & 0xFB);
            Emit(0x22AF, 0xFF0F, _hardware.InterruptFlags & 0xFB);
        }
        Put(0xC977, command & 128);
        MapDriver();
        if (Get(0xC977) != 0)
        {
            InvokeDriver(0x4009);
        }
        InvokeDriver(0x4000, 0);
    }

    private void Drain()
    {
        MapDriver();
        var count = Get(0xC97C);
        if (Get(0xC97B) != 0 && count != 0)
        {
            if (count > QueueCapacity)
            {
                throw Invalid("Restored queue count exceeds its owned capacity");
            }
            for (var index = 0; index < count; index++)
            {
                _token.ThrowIfCancellationRequested();
                var at = 0xC97F + 2 * index;
                Dispatch(Get(at + 1), Get(at));
            }
            ResetQueue();
        }
        if (Get(0xC978) == 0)
        {
            InvokeDriver(0x4006);
        }
    }

    private void Dispatch(byte command, byte value)
    {
        switch (command & 127)
        {
            case 0:
            case 1:
                Switch(command);
                InvokeDriver((command & 127) == 0 ? 0x4000 : 0x4003, value);
                Put(0xC978, 0);
                break;
            case 2:
                if (Get(0xC978) == 0)
                {
                    InvokeDriver(0x4000, 0);
                    Put(0xC978, 0);
                }
                break;
            case 3:
                if (Get(0xC977) != 0)
                {
                    InvokeDriver(0x4000, 0);
                }
                else
                {
                    Put(0xC978, 1);
                    Emit(0x231A, 0xFF24, 0);
                    Emit(0x231C, 0xFF1C, 0);
                    Emit(0x2320, 0xFF12, 16);
                    Emit(0x2322, 0xFF17, 16);
                    Emit(0x2326, 0xFF14, 128);
                    Emit(0x2328, 0xFF19, 128);
                }
                break;
            case 4:
                if (Get(0xC977) == 0)
                {
                    Put(0xC978, 0);
                    Emit(0x2338, 0xFF24, 255);
                }
                break;
            default:
                throw Invalid("Restored queue command has no owned dispatch target");
        }
    }

    private void InvokeDriver(int entry, int? selector = null)
    {
        _token.ThrowIfCancellationRequested();
        if (_driverCalls.Count >= _bounds.MaxDriverCalls)
        {
            throw Invalid("Driver-call bound exceeded");
        }
        var before = CaptureState();
        var hardwareBefore = _hardware;
        var index = _driverCalls.Count;
        var reads = Math.Max(1, _bounds.MaxSourceReads - _reads);
        var writes = Math.Max(1, _bounds.MaxHardwareWrites - _writes.Count - _cartridgeWrites.Count);
        bool? accepted = null;
        IReadOnlyList<GbcThps3Bank3DAudioSequencer.StreamRequest> streams = [];
        if (_mappedBank == 0x3D)
        {
            if (entry == 0x4000 && selector is not (>= 0 and < 32)
                || entry == 0x4003 && selector is not (>= 0 and < 8) and not 31)
            {
                throw Invalid("Unowned bank3D driver selector");
            }
            var driver = GbcThps3Bank3DAudioSequencer.Restore(_catalog, _state.AsSpan(0, DriverStateBytes), _ordinal);
            var inputs = new GbcThps3Bank3DAudioSequencer.HardwareInputs(_hardware.Nr51, _hardware.InterruptEnable);
            var bounds = new GbcThps3Bank3DAudioSequencer.ExecutionBounds(reads, writes);
            GbcThps3Bank3DAudioSequencer.OperationResult result;
            if (entry == 0x4003)
            {
                var request = driver.RequestSecondary(selector!.Value, inputs, bounds, _token);
                result = request.Operation;
                accepted = request.Accepted;
            }
            else
            {
                result = entry switch
                {
                    0x4000 => driver.SelectPrimary(selector!.Value, inputs, bounds, _token),
                    0x4006 => driver.AdvanceUpdate(inputs, bounds, _token),
                    0x4009 => driver.InitializeTimer(inputs, bounds, _token),
                    _ => throw Invalid("Unowned bank3D driver entry")
                };
            }
            AddReads(result.SourceReads);
            result.State.NativeBytes.ToArray().CopyTo(_state, 0);
            var registerIndex = 0;
            var cartridgeIndex = 0;
            while (registerIndex < result.Writes.Count || cartridgeIndex < result.CartridgeControlWrites.Count)
            {
                if (cartridgeIndex < result.CartridgeControlWrites.Count
                    && (registerIndex == result.Writes.Count
                        || result.CartridgeControlWrites[cartridgeIndex].Ordinal < result.Writes[registerIndex].Ordinal))
                {
                    var write = result.CartridgeControlWrites[cartridgeIndex++];
                    _cartridgeWrites.Add(new CartridgeControlWrite(ClaimWriteOrdinal(), _phase, 0x3D,
                        _mappedBank, write.InstructionAddress, write.Address, write.Value, index));
                    RequireDriverOrdinal(write.Ordinal);
                }
                else
                {
                    var write = result.Writes[registerIndex++];
                    Emit(write.InstructionAddress, write.Register, write.Value, 0x3D, index);
                    RequireDriverOrdinal(write.Ordinal);
                }
            }
            RequireDriverOrdinal(result.State.WriteOrdinal);
            foreach (var action in result.InterruptActions)
            {
                _actions.Add(new InterruptAction(index, 0x3D, action.InstructionAddress,
                    action.Kind, action.AfterWriteOrdinal));
            }
            streams = result.StreamRequests;
        }
        else if (_mappedBank == 0x3F)
        {
            if (entry == 0x4000 && selector is not (>= 0 and < 7)
                || entry == 0x4003 && selector is not (>= 0 and < 32))
            {
                throw Invalid("Unowned bank3F driver selector");
            }
            var driver = GbcThps3AudioSequencer.Restore(_catalog, _state.AsSpan(0, DriverStateBytes), _ordinal);
            var bounds = new GbcThps3AudioSequencer.ExecutionBounds(reads, writes);
            GbcThps3AudioSequencer.OperationResult result;
            if (entry == 0x4003)
            {
                var request = driver.RequestSecondary(selector!.Value, bounds, _token);
                result = new GbcThps3AudioSequencer.OperationResult(request.State, request.Writes, request.SourceReads);
                accepted = request.Accepted;
            }
            else
            {
                result = entry switch
                {
                    0x4000 => driver.SelectPrimary(selector!.Value, bounds, _token),
                    0x4006 => driver.AdvanceUpdate(bounds, _token),
                    _ => throw Invalid("Unowned bank3F driver entry")
                };
            }
            AddReads(result.SourceReads);
            result.State.NativeBytes.ToArray().CopyTo(_state, 0);
            foreach (var write in result.Writes)
            {
                Emit(write.InstructionAddress, write.Register, write.Value, 0x3F, index);
            }
        }
        else
        {
            throw Invalid("No audio driver is currently mapped");
        }
        _driverCalls.Add(new DriverCall(index, _mappedBank, (ushort)entry, selector, before,
            CaptureState(), hardwareBefore, _hardware, accepted, streams));
    }

    private void Emit(int pc, int address, int value, int codeBank = 0, int driverCallIndex = -1)
    {
        var data = unchecked((byte)value);
        _writes.Add(new RegisterWrite(ClaimWriteOrdinal(), _phase, codeBank, _mappedBank, (ushort)pc,
            (ushort)address, data, driverCallIndex));
        if (address == 0xFF25)
        {
            _hardware = _hardware with { Nr51 = data };
        }
        else if (address == 0xFFFF)
        {
            _hardware = _hardware with { InterruptEnable = data };
        }
        else if (address == 0xFF0F)
        {
            _hardware = _hardware with { InterruptFlags = data };
        }
    }

    private InvalidDataException Invalid(string message) => new($"{message}; ROM={_catalog.RomSha256}");

    private ulong ClaimWriteOrdinal()
    {
        _token.ThrowIfCancellationRequested();
        if (_writes.Count + _cartridgeWrites.Count >= _bounds.MaxHardwareWrites || _ordinal == ulong.MaxValue)
        {
            throw Invalid("Emitted bus-write bound or ordinal exceeded");
        }
        return ++_ordinal;
    }

    private void RequireDriverOrdinal(ulong expected)
    {
        if (_ordinal != expected)
        {
            throw Invalid("Driver bus-write ordering differs from its returned state");
        }
    }

    public enum DriverMode : byte
    {
        Bank3F = 0,
        Bank3D = 128
    }

    public enum WorkPhase
    {
        Initialize,
        ResetQueue,
        Append,
        Select,
        Stop,
        Pause,
        Resume,
        Switch,
        Drain,
        Timer
    }

    public enum SelectionDisposition
    {
        SameSelection,
        Disabled,
        Queued,
        QueueFull
    }
    public readonly record struct HardwareInputs(byte Nr51, byte InterruptEnable, byte InterruptFlags);
    /// <summary>MaxHardwareWrites bounds register, mapper and separate cartridge-control writes cumulatively.</summary>
    public sealed record ExecutionBounds(int MaxSourceReads = 65536, int MaxHardwareWrites = 4096, int MaxDriverCalls = 128);
    public sealed record Snapshot(string RomSha256, IReadOnlyList<byte> NativeBytes, int MappedBank, ulong WriteOrdinal);
    /// <summary>MappedBank is the mapping after this write; changing FF8B alone does not change the cartridge mapping.</summary>
    public sealed record RegisterWrite(ulong Ordinal, WorkPhase Phase, int CodeBank, int MappedBank,
        ushort InstructionAddress, ushort Register, byte Value, int DriverCallIndex);
    /// <summary>A cartridge bus effect, ordered with register writes; applying it to hardware is the caller's responsibility.</summary>
    public sealed record CartridgeControlWrite(ulong Ordinal, WorkPhase Phase, int CodeBank, int MappedBank,
        ushort InstructionAddress, ushort Address, byte Value, int DriverCallIndex);
    public sealed record InterruptAction(int DriverCallIndex, int CodeBank, ushort InstructionAddress,
        GbcThps3Bank3DAudioSequencer.InterruptActionKind Kind, ulong AfterWriteOrdinal);
    public sealed record DriverCall(int Index, int Bank, ushort Entry, int? Selector, Snapshot Before, Snapshot After,
        HardwareInputs HardwareBefore, HardwareInputs HardwareAfter, bool? Accepted,
        IReadOnlyList<GbcThps3Bank3DAudioSequencer.StreamRequest> StreamRequests);
    public sealed record QueueAppend(byte Command, byte Value, bool Accepted);
    public sealed record OperationResult(Snapshot State, HardwareInputs Hardware, IReadOnlyList<RegisterWrite> Writes,
        int SourceReads, IReadOnlyList<DriverCall> DriverCalls, IReadOnlyList<InterruptAction> InterruptActions,
        IReadOnlyList<QueueAppend> Appends, SelectionDisposition? Selection)
    {
        public IReadOnlyList<CartridgeControlWrite> CartridgeControlWrites { get; init; } = [];
        public TimerDetails? Timer { get; init; }
    }
    public sealed record WaveStreamBoundary(Snapshot ProgramState, GbcThps3WaveStream.Snapshot StreamState);
}
