using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Original 2AA6 frame-program calls over a 39-byte object and four shared artwork bytes.
///     Source/native proof: tools/research/gbc/thps2_frame_programs.py. Calls are explicitly untimed.
/// </summary>
public sealed class GbcThps2FrameProgramSequencer
{
    public const int NativeContractBytes = 43;
    private readonly GbcThps2FrameProgramCatalog _catalog;
    private byte[] _state;
    private ulong _ordinal;

    private GbcThps2FrameProgramSequencer(GbcThps2FrameProgramCatalog catalog, ReadOnlySpan<byte> state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (state.Length != NativeContractBytes)
        {
            throw new ArgumentException("Frame-program state requires 39 object bytes and C3FE/C3FF/C400/C629", nameof(state));
        }

        _catalog = catalog;
        _state = state.ToArray();
        _ordinal = ordinal;
    }

    public static GbcThps2FrameProgramSequencer Restore(GbcThps2FrameProgramCatalog catalog,
        ReadOnlySpan<byte> state, ulong commandOrdinal = 0)
    {
        return new GbcThps2FrameProgramSequencer(catalog, state, commandOrdinal);
    }

    public static GbcThps2FrameProgramSequencer Restore(GbcThps2FrameProgramCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Restore(catalog, snapshot.CopyNativeBytes(), snapshot.CommandOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_state, _ordinal);
    }

    public OperationResult AdvanceCall(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        bounds ??= new ExecutionBounds();
        if (bounds.MaxCommands is < 1 or > 4096 || bounds.MaxSourceRecordBytes is < 1 or > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        if (_state[28] is not (1 or 2))
        {
            throw new InvalidDataException("A frame-program call requires initialized phase1 or active phase2");
        }

        var state = (byte[])_state.Clone();
        var ordinal = _ordinal;
        var visits = new List<CommandVisit>();
        var reads = 0;
        if (state[28] == 1)
        {
            if (state[27] >= _catalog.Programs.Count)
            {
                throw new InvalidDataException("Unregistered THPS2 frame-program selector");
            }

            Consume(2);
            state[28] = 2;
            state[29] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(30, 2), _catalog.Programs[state[27]].Address);
            state[32] = 0;
        }

        string outcome;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            state[29] = unchecked((byte)(state[29] - 1));
            if (state[29] != 0)
            {
                outcome = "waiting";
                break;
            }

            if (visits.Count >= bounds.MaxCommands)
            {
                throw new InvalidDataException("THPS2 frame-program command budget exceeded");
            }

            var address = BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(30, 2));
            var program = _catalog.Programs.FirstOrDefault(value => value.Address == address)
                ?? throw new InvalidDataException("Unregistered THPS2 frame-program pointer");
            var record = program.Records.FirstOrDefault(value => value.Offset == state[32])
                ?? throw new InvalidDataException("Unregistered THPS2 frame-program cursor");
            Consume(2);
            state[32] = unchecked((byte)(state[32] + 2));
            var visitOrdinal = ordinal;
            ordinal = checked(ordinal + 1);
            if (record.Duration == 254)
            {
                visits.Add(new CommandVisit(visitOrdinal, record, "loop"));
                state[29] = 1;
                state[32] = 0;
                continue;
            }

            state[29] = record.Duration;
            if (record.Value == 255)
            {
                state[0] ^= 64;
                outcome = "visibilityToggled";
            }
            else if ((record.Value & 240) == 240)
            {
                var frame = unchecked((byte)((record.Value & 15) + state[33]));
                if (frame == state[40])
                {
                    outcome = "sameRequestFastPath";
                }
                else if ((state[39] & 1) != 0)
                {
                    outcome = "artBusy";
                }
                else
                {
                    state[40] = frame;
                    state[39] = 1;
                    state[42] = 0;
                    outcome = "artRequested";
                }
            }
            else
            {
                state[4] = record.Value;
                outcome = "frameSet";
            }

            visits.Add(new CommandVisit(visitOrdinal, record, outcome));
            break;
        }

        token.ThrowIfCancellationRequested();
        _state = state;
        _ordinal = ordinal;
        return new OperationResult(CaptureState(), visits.AsReadOnly(), reads, outcome);

        void Consume(int count)
        {
            if (count > bounds.MaxSourceRecordBytes - reads)
            {
                throw new InvalidDataException("THPS2 frame-program source-byte budget exceeded");
            }

            reads += count;
        }
    }

    public sealed record ExecutionBounds(int MaxCommands = 4096, int MaxSourceRecordBytes = 16384);
    public sealed record CommandVisit(ulong Ordinal, GbcThps2FrameProgramCatalog.Record Record, string Outcome);
    public sealed record OperationResult(Snapshot State, IReadOnlyList<CommandVisit> Commands, int SourceBytes, string Outcome);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes, ulong ordinal)
        {
            _bytes = (byte[])bytes.Clone();
            NativeBytes = Array.AsReadOnly(_bytes);
            CommandOrdinal = ordinal;
        }

        public IReadOnlyList<byte> NativeBytes { get; }
        public ulong CommandOrdinal { get; }

        public byte[] CopyNativeBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }
}
