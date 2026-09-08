using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Original THPS2 object-script calls over the complete 39-byte object and
///     four-byte artwork request contract. Artwork completion, controller changes,
///     physics execution and sound queues are explicit external boundaries.
/// </summary>
public sealed class GbcThps2SpriteSequencer
{
    public const int ObjectBytes = 39;
    public const int NativeContractBytes = 43;

    public const string StatePolicy =
        "Native object bytes0..38 followed by C3FE busy flags, C3FF requested frame, C400 art mode and C629 request progress. Object location, art completion, physics, sound queues and controller scheduling are external";

    public const string TimingPolicy =
        "One call executes original27B6 until its native return. Wait yields even when the counter reaches zero; zero duration wraps to256 calls. Calls have no assigned frame or cycle duration";

    private readonly GbcThps2SpriteCatalog _catalog;
    private readonly Dictionary<ushort, Command> _commands;
    private ulong _ordinal;
    private byte[] _state;

    private GbcThps2SpriteSequencer(GbcThps2SpriteCatalog catalog, ReadOnlySpan<byte> state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _commands = catalog.ScriptCommands.ToDictionary(row => row.Address,
            row => new Command(row, catalog.ReadSource(row.Source)));
        _state = CopyState(state);
        _ordinal = ordinal;
    }

    public static GbcThps2SpriteSequencer Restore(GbcThps2SpriteCatalog catalog,
        ReadOnlySpan<byte> nativeContract, ulong commandOrdinal = 0)
    {
        return new GbcThps2SpriteSequencer(catalog, nativeContract, commandOrdinal);
    }

    public static GbcThps2SpriteSequencer Restore(GbcThps2SpriteCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GbcThps2SpriteSequencer(catalog, snapshot.CopyNativeBytes(), snapshot.CommandOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_state, _ordinal);
    }

    /// <summary>Supplies a complete caller/controller/art-service boundary without simulating it.</summary>
    public void RestoreNativeState(ReadOnlySpan<byte> nativeContract, ulong commandOrdinal = 0)
    {
        var replacement = CopyState(nativeContract);
        _state = replacement;
        _ordinal = commandOrdinal;
    }

    public OperationResult AdvanceCall(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        bounds ??= new ExecutionBounds();
        if (bounds.MaxCommands is < 1 or > 4096 || bounds.MaxSourceRecordBytes is < 1 or > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        // The original caller skips phase0; do not call its interpreter on a
        // stopped object, or manufacture a continuation from the retained PC.
        if (_state[18] is not (1 or 2))
        {
            throw new InvalidDataException("A native THPS2 script call requires initialized phase1 or active phase2");
        }

        var state = (byte[])_state.Clone();
        var ordinal = _ordinal;
        var visits = new List<CommandVisit>();
        var reads = 0;
        if (state[18] == 1)
        {
            var selector = state[19];
            if (selector >= _catalog.ScriptRoots.Count || _catalog.ScriptRoots[selector].IsNull)
            {
                throw new InvalidDataException("THPS2 script selector has no source-owned program");
            }

            Consume(2);
            state[18] = 2;
            Put(state, 19, _catalog.ScriptRoots[selector].Address);
            state[21] = 0;
        }

        var pc = Word(state, 19);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (visits.Count >= bounds.MaxCommands)
            {
                throw new InvalidDataException("THPS2 sprite call exceeds its command budget");
            }

            if (!_commands.TryGetValue(pc, out var command))
            {
                throw new InvalidDataException("THPS2 sprite PC is not a registered source command");
            }

            var raw = command.Bytes;
            Consume(raw.Length);
            var current = pc;
            pc = checked((ushort)(pc + raw.Length));
            string? outcome = null;
            byte? sound = null;
            string? reason = null;
            switch (raw[0])
            {
                case 0x00:
                    state[18] = 0;
                    reason = "stopped";
                    break;
                case 0x02:
                case 0x10:
                    if (raw[0] == 0x10 && state[21] == 0)
                    {
                        state[5] = raw[1];
                        state[6] = raw[2];
                    }

                    state[21] = unchecked((byte)((state[21] == 0 ? raw[^1] : state[21]) - 1));
                    Put(state, 19, state[21] == 0 ? pc : current);
                    outcome = reason = "wait";
                    break;
                case 0x08:
                    pc = Word(raw, 1);
                    break;
                case 0x0E:
                    state[0] = 0;
                    reason = "deleted";
                    break;
                case 0x1E:
                    state[1] ^= raw[1];
                    break;
                case 0x20:
                    state[0] ^= 0x40;
                    break;
                case 0x22:
                case 0x48:
                    if (raw[0] == 0x48)
                    {
                        state[33] = unchecked((byte)(state[4] - 1));
                    }

                    if (raw[1] == 0xFF)
                    {
                        state[28] = 0;
                    }
                    else
                    {
                        state[27] = raw[1];
                        state[28] = 1;
                    }

                    break;
                case 0x2E:
                    if (state[40] == raw[1])
                    {
                        outcome = "sameRequestFastPath";
                    }
                    else if ((state[39] & 3) != 0)
                    {
                        Put(state, 19, current);
                        outcome = reason = "artBusy";
                    }
                    else
                    {
                        state[40] = raw[1];
                        state[39] = 1;
                        state[42] = 0;
                        outcome = "artRequested";
                    }

                    break;
                case 0x34:
                    sound = raw[1];
                    break;
                case 0x42:
                    if (state[39] != 0)
                    {
                        Put(state, 19, current);
                        outcome = reason = "artBusy";
                    }
                    else
                    {
                        state[41] = raw[1];
                    }

                    break;
                default:
                    throw new InvalidDataException("THPS2 command lacks a verified source-script behavior");
            }

            if (ordinal == ulong.MaxValue)
            {
                throw new InvalidDataException("THPS2 sprite command ordinal overflow");
            }

            visits.Add(new CommandVisit(ordinal++, current, raw[0], command.Source.Name, outcome, sound));
            if (reason is null)
            {
                continue;
            }

            token.ThrowIfCancellationRequested();
            _state = state;
            _ordinal = ordinal;
            return new OperationResult(CaptureState(), visits.AsReadOnly(), reads, reason);
        }

        void Consume(int count)
        {
            // Budget complete visited source records, including retained wait
            // operands; this count is not a hardware memory-read trace.
            if (count > bounds.MaxSourceRecordBytes - reads)
            {
                throw new InvalidDataException("THPS2 sprite call exceeds its source-byte budget");
            }

            reads += count;
        }
    }

    private static byte[] CopyState(ReadOnlySpan<byte> state)
    {
        if (state.Length != NativeContractBytes)
        {
            throw new ArgumentException("THPS2 sprite state requires all43 object/art-contract bytes", nameof(state));
        }

        return state.ToArray();
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    }

    private static void Put(Span<byte> bytes, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[offset..], value);
    }

    private sealed record Command(GbcThps2SpriteCatalog.ScriptCommand Source, byte[] Bytes);

    public sealed record ExecutionBounds(int MaxCommands = 4096, int MaxSourceRecordBytes = 16384);

    public sealed record CommandVisit(
        ulong Ordinal,
        ushort Address,
        byte Opcode,
        string Name,
        string? Outcome,
        byte? ExternalSoundRequest);

    public sealed record OperationResult(
        Snapshot State,
        IReadOnlyList<CommandVisit> Commands,
        int SourceRecordBytes,
        string ReturnReason);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes, ulong ordinal)
        {
            _bytes = (byte[])bytes.Clone();
            NativeBytes = Array.AsReadOnly(_bytes);
            CommandOrdinal = ordinal;
        }

        public string RomSha256 => GbcThps2SpriteCatalog.SupportedSha256;
        public IReadOnlyList<byte> NativeBytes { get; }
        public ulong CommandOrdinal { get; }
        public byte Phase => _bytes[18];
        public ushort ScriptAddressOrSelector => Word(_bytes, 19);
        public byte WaitCounter => _bytes[21];
        public byte ArtBusyFlags => _bytes[39];
        public byte RequestedFrame => _bytes[40];
        public byte ArtMode => _bytes[41];
        public byte ArtRequestProgress => _bytes[42];

        public byte[] CopyNativeBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }
}
