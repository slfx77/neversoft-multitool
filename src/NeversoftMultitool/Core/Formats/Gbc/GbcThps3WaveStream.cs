namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original streamed-wave request/setup and explicit timer state, with untimed ordered APU writes.</summary>
public sealed class GbcThps3WaveStream
{
    public enum WorkPhase
    {
        Setup,
        Timer
    }

    public const int NativeStateBytes = 8;
    public const int NativeStateAddress = 0xC467;
    private readonly GbcThps3AudioCatalog _catalog;
    private readonly byte[] _state;
    private ulong _ordinal;

    private GbcThps3WaveStream(GbcThps3AudioCatalog catalog, byte[] state, ulong ordinal)
    {
        _catalog = catalog;
        _state = state;
        _ordinal = ordinal;
    }

    public static GbcThps3WaveStream Restore(GbcThps3AudioCatalog catalog, ReadOnlySpan<byte> nativeState,
        ulong writeOrdinal = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeState.Length != NativeStateBytes)
        {
            throw new ArgumentException("Expected all eight native wave-stream bytes", nameof(nativeState));
        }

        return new GbcThps3WaveStream(catalog, nativeState.ToArray(), writeOrdinal);
    }

    public static GbcThps3WaveStream Restore(GbcThps3AudioCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes is not { Count: NativeStateBytes })
        {
            throw new InvalidDataException("Incompatible THPS3 wave-stream snapshot");
        }

        return Restore(catalog, snapshot.NativeBytes.ToArray(), snapshot.WriteOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_catalog.RomSha256, Array.AsReadOnly((byte[])_state.Clone()), _ordinal);
    }

    /// <summary>Applies the source priority gate and setup; preSetupNr51 is an explicit current APU routing input.</summary>
    public RequestResult RequestStream(int index, byte preSetupNr51, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        var stream = _catalog.GetStream(index);
        var checkpoint = CaptureState();
        var writes = new List<RegisterWrite>();
        try
        {
            var maximum = Validate(bounds, cancellationToken);
            // Original4724: priority0 preserves any active priority; priority1 replaces it.
            if (stream.Priority == 0 && _state[7] != 0)
            {
                return new RequestResult(false, CaptureState(), writes.AsReadOnly());
            }

            _state[7] = stream.Priority;
            _state[3] = (byte)stream.Source.Bank;
            Emit(0x4772, 0xFF1A, 0);
            Emit(0x4778, 0xFF25, (byte)(preSetupNr51 | 0x44));
            Emit(0x477C, 0xFF1B, 0x80);
            Emit(0x4780, 0xFF1C, 0x20);
            Emit(0x4783, 0xFF1D, 0);
            _state[2] = 1;
            PutWord(4, stream.Source.Address);
            PutWord(0, stream.Blocks);
            // C46D is deliberately retained. IE/DI/EI are external CPU context.
            return new RequestResult(true, CaptureState(), writes.AsReadOnly());

            void Emit(ushort instruction, ushort register, byte value)
            {
                Append(writes, maximum,
                    WorkPhase.Setup, 0x3D, 0x3D, instruction, register, value, cancellationToken);
            }
        }
        catch
        {
            Apply(checkpoint);
            throw;
        }
    }

    /// <summary>One explicit timer service. The original C977 mode gate and interrupted ROM bank are caller inputs.</summary>
    public TimerResult ServiceTimer(int interruptedBank, bool streamingModeEnabled, ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        if (interruptedBank is < 0 or >= 64)
        {
            throw new ArgumentOutOfRangeException(nameof(interruptedBank));
        }

        var checkpoint = CaptureState();
        var writes = new List<RegisterWrite>();
        try
        {
            var maximum = Validate(bounds, cancellationToken);
            var count = Word(0);
            if (!streamingModeEnabled || count == 0)
            {
                return new TimerResult(false, false, interruptedBank, null, CaptureState(), writes.AsReadOnly());
            }

            var block = _catalog.ResolvePendingBlock(_state[3], Word(4), count);
            var packed = _catalog.ReadBlock(block.StreamIndex, block.BlockIndex);
            PutWord(0, --count);
            if (count == 0)
            {
                _state[2] = _state[7] = 0;
            }

            PutWord(4, Word(4) + GbcThps3AudioCatalog.WaveBlockBytes);
            var mappedBank = block.Source.Bank;
            Emit(0x09A9, 0xFF25, 0xBB);
            Emit(0x09AC, 0xFF1A, 0);
            Emit(0x09AE, 0xFF1A, 0);
            for (var index = 0; index < packed.Length; index++)
            {
                Emit((ushort)(0x09B0 + index * 3), (ushort)(0xFF30 + index), packed[index]);
            }

            Emit(0x09DF, 0xFF1A, 0xFF);
            Emit(0x09E2, 0xFF1A, 0x80);
            Emit(0x09E6, 0xFF1E, 0x87);
            Emit(0x09EA, 0xFF25, 0xFF);
            mappedBank = interruptedBank;
            if (count == 0)
            {
                Emit(0x09FC, 0xFF25, 0xBB);
            }

            return new TimerResult(true, count == 0, interruptedBank, block, CaptureState(), writes.AsReadOnly());

            void Emit(ushort instruction, ushort register, byte value)
            {
                Append(writes, maximum,
                    WorkPhase.Timer, 0, mappedBank, instruction, register, value, cancellationToken);
            }
        }
        catch
        {
            Apply(checkpoint);
            throw;
        }
    }

    private static int Validate(ExecutionBounds? bounds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var maximum = (bounds ?? new ExecutionBounds()).MaxRegisterWrites;
        if (maximum < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        return maximum;
    }

    private void Append(List<RegisterWrite> writes, int maximum, WorkPhase phase, int codeBank, int mappedBank,
        ushort instruction, ushort register, byte value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (writes.Count >= maximum)
        {
            throw new InvalidDataException("THPS3 wave register-write bound exceeded");
        }

        _ordinal = checked(_ordinal + 1);
        writes.Add(new RegisterWrite(_ordinal, phase, codeBank, mappedBank, instruction, register, value));
    }

    private int Word(int at)
    {
        return _state[at] | _state[at + 1] << 8;
    }

    private void PutWord(int at, int value)
    {
        _state[at] = (byte)value;
        _state[at + 1] = (byte)(value >> 8);
    }

    private void Apply(Snapshot state)
    {
        for (var i = 0; i < NativeStateBytes; i++)
        {
            _state[i] = state.NativeBytes[i];
        }

        _ordinal = state.WriteOrdinal;
    }

    public sealed record ExecutionBounds(int MaxRegisterWrites = 24);

    public sealed record Snapshot(string RomSha256, IReadOnlyList<byte> NativeBytes, ulong WriteOrdinal);

    public sealed record RegisterWrite(
        ulong Ordinal,
        WorkPhase Phase,
        int CodeBank,
        int MappedBank,
        ushort InstructionAddress,
        ushort Register,
        byte Value);

    public sealed record RequestResult(bool Accepted, Snapshot State, IReadOnlyList<RegisterWrite> Writes);

    public sealed record TimerResult(
        bool Copied,
        bool FinalBlock,
        int RestoredBank,
        GbcThps3AudioCatalog.SourceBlock? Block,
        Snapshot State,
        IReadOnlyList<RegisterWrite> Writes);
}
