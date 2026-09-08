namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original bank3F sequence state and ordered untimed writes. No game queue, clock, APU or PCM.</summary>
public sealed partial class GbcThps3AudioSequencer
{
    public enum WorkPhase
    {
        Initialize,
        Primary,
        Secondary,
        Update
    }

    public const int NativeStateBytes = 111;
    public const int NativeStateAddress = 0xC400;
    public const int DriverBank = 0x3F;
    public const int PrimarySlotCount = 7;
    public const int SecondarySlotCount = 32;

    private static readonly int[] ChannelBases = [0, 0x17, 0x2E, 0x46];
    private readonly GbcThps3AudioCatalog _catalog;
    private readonly byte[] _memory;
    private readonly byte[] _state;
    private ExecutionBounds _bounds = new();
    private ulong _ordinal;
    private WorkPhase _phase;
    private int _reads;
    private CancellationToken _token;
    private List<RegisterWrite> _writes = [];

    private GbcThps3AudioSequencer(GbcThps3AudioCatalog catalog, byte[] state, ulong ordinal)
    {
        _catalog = catalog;
        _memory = catalog.ReadBank3FSequencerMemory();
        _state = state;
        _ordinal = ordinal;
    }

    public IReadOnlyList<RegisterWrite> InitialRegisterWrites { get; private set; } = Array.Empty<RegisterWrite>();

    /// <summary>Explicit zeroed driver context followed by original primary0 initialization.</summary>
    public static GbcThps3AudioSequencer CreateCold(GbcThps3AudioCatalog catalog)
    {
        var result = Restore(catalog, new byte[NativeStateBytes]);
        result.InitialRegisterWrites = result.InvokeNativeInitialize().Writes;
        return result;
    }

    public static GbcThps3AudioSequencer Restore(GbcThps3AudioCatalog catalog, ReadOnlySpan<byte> nativeState,
        ulong writeOrdinal = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeState.Length != NativeStateBytes)
        {
            throw new ArgumentException("Expected all 111 native bank3F driver bytes", nameof(nativeState));
        }

        return new GbcThps3AudioSequencer(catalog, nativeState.ToArray(), writeOrdinal);
    }

    public static GbcThps3AudioSequencer Restore(GbcThps3AudioCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes?.Count != NativeStateBytes)
        {
            throw new InvalidDataException("Incompatible THPS3 bank3F audio snapshot");
        }

        return Restore(catalog, snapshot.NativeBytes.ToArray(), snapshot.WriteOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_catalog.RomSha256, Array.AsReadOnly((byte[])_state.Clone()), _ordinal);
    }

    /// <summary>Runs primary0 against the current bytes; native initialization does not clear the entire state.</summary>
    public OperationResult InvokeNativeInitialize(ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Initialize, bounds, () => Primary(0), cancellationToken);
    }

    public OperationResult SelectPrimary(int slot, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if ((uint)slot >= PrimarySlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        return Execute(WorkPhase.Primary, bounds, () => Primary(slot), cancellationToken);
    }

    public RequestResult RequestSecondary(int slot, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if ((uint)slot >= SecondarySlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        var accepted = false;
        var result = Execute(WorkPhase.Secondary, bounds, () => accepted = Secondary(slot), cancellationToken);
        return new RequestResult(accepted, result.State, result.Writes, result.SourceReads);
    }

    /// <summary>One explicit original4006 call. The caller supplies invocation order, without inferred time.</summary>
    public OperationResult AdvanceUpdate(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default)
    {
        return Execute(WorkPhase.Update, bounds, Update, cancellationToken);
    }

    private OperationResult Execute(WorkPhase phase, ExecutionBounds? bounds, Action action, CancellationToken token = default)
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
        _writes = [];
        try
        {
            token.ThrowIfCancellationRequested();
            action();
            token.ThrowIfCancellationRequested();
            return new OperationResult(CaptureState(), _writes.AsReadOnly(), _reads);
        }
        catch
        {
            checkpoint.CopyTo(_state, 0);
            _ordinal = ordinal;
            _writes = [];
            throw;
        }
    }

    private void Primary(int slot)
    {
        _state[0x6C] = 0;
        var pointer = 0x4A07 + slot * 14;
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
            PutWord(at + 2, 0x48F6);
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

        if ((mask & 4) != 0)
        {
            PutWord(0x68, ReadWord(pointer));
            pointer += 2;
            Emit(0x482D, 0x1A, 0);
            var wave = ReadWord(pointer);
            for (var i = 0; i < 16; i++)
            {
                Emit(0x4836, 0x30 + i, Read(wave + i));
            }

            Emit(0x483F, 0x26, 255);
            Emit(0x4843, 0x1A, 128);
            Emit(0x4847, 0x1B, 16);
            Emit(0x484A, 0x1C, 0);
            _state[0x5F] = 255;
            Emit(0x4852, 0x1E, 128);
            _state[0x67] = 1;
            _state[0x35] = 2;
            PutWord(0x36, 0x48F0);
        }

        Emit(0x4869, 0x24, 0x77);
        Emit(0x486D, 0x25, 255);
        Emit(0x486F, 0x26, 255);
        Emit(0x4873, 0x23, 1);
        Emit(0x4875, 0x21, 1);
    }

    private bool Secondary(int slot)
    {
        var pointer = 0x4987 + slot * 4;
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

        throw Invalid(
            $"Sequence data address {address:X4} leaves immutable ROM; mutable payload aliasing requires separate source-order handling");
    }

    private int ReadWord(int address)
    {
        return Read(address) | Read(address + 1) << 8;
    }

    private int Word(int at)
    {
        return _state[at] | _state[at + 1] << 8;
    }

    private void Put(int at, int value)
    {
        _state[at] = unchecked((byte)value);
    }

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
        if (address is not (>= 0xFF10 and <= 0xFF26) and not (>= 0xFF30 and <= 0xFF3F))
        {
            throw Invalid($"Address {address:X4} requires explicit external output handling");
        }

        if (_writes.Count >= _bounds.MaxRegisterWrites)
        {
            throw Invalid("Register-write bound exceeded");
        }

        if (_ordinal == ulong.MaxValue)
        {
            throw Invalid("Register-write ordinal exceeds its range");
        }

        _writes.Add(new RegisterWrite(++_ordinal, _phase, DriverBank, DriverBank, (ushort)pc, (ushort)address,
            unchecked((byte)value)));
    }

    private InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"{reason}; ROM={_catalog.RomSha256}, bank=3F");
    }

    public sealed record ExecutionBounds(int MaxSourceReads = 4096, int MaxRegisterWrites = 64);

    public sealed record Snapshot(string RomSha256, IReadOnlyList<byte> NativeBytes, ulong WriteOrdinal);

    public sealed record RegisterWrite(
        ulong Ordinal,
        WorkPhase Phase,
        int CodeBank,
        int MappedBank,
        ushort InstructionAddress,
        ushort Register,
        byte Value);

    public sealed record OperationResult(Snapshot State, IReadOnlyList<RegisterWrite> Writes, int SourceReads);

    public sealed record RequestResult(
        bool Accepted,
        Snapshot State,
        IReadOnlyList<RegisterWrite> Writes,
        int SourceReads);
}
