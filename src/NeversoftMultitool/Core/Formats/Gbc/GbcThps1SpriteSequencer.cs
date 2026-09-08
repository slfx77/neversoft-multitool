using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original THPS1 general object-script calls and their request contract.</summary>
public sealed class GbcThps1SpriteSequencer
{
    public const int ObjectBytes = 35;
    public const int GlobalBytes = 152;
    public const int NativeContractBytes = ObjectBytes + GlobalBytes;

    public const string StatePolicy =
        "35 native object bytes followed by 152 global bytes in GlobalAddresses order. Artwork application, palette consumption, physics, sound queues, object placement and controller scheduling are external";

    public const string TimingPolicy =
        "One call executes source-owned commands from original 2C7C until its native return. Wait yields even on decrement to zero; a zero duration wraps to 256 calls. No frame or cycle duration is assigned";

    private readonly GbcThps1SpriteProgramCatalog _catalog;
    private readonly Dictionary<ushort, byte[]> _commands;
    private ulong _ordinal;
    private byte[] _state;

    private GbcThps1SpriteSequencer(GbcThps1SpriteProgramCatalog catalog, ReadOnlySpan<byte> state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _commands = catalog.Commands.ToDictionary(command => command.Address,
            command => catalog.ReadSource(command.Source));
        _state = CopyState(state);
        _ordinal = ordinal;
    }

    public static IReadOnlyList<ushort> GlobalAddresses { get; } = Array.AsReadOnly(
        new[] { 0xC041, 0xC078, 0xC10C, 0xC10D, 0xC1F3, 0xC1F4, 0xC1F9, 0xC1FA }
            .Concat(Enumerable.Range(0xC158, 128)).Concat(Enumerable.Range(0xC433, 16))
            .Order().Select(value => (ushort)value).ToArray());

    private static readonly Dictionary<ushort, int> GlobalIndices = GlobalAddresses
        .Select((address, index) => (address, index))
        .ToDictionary(pair => pair.address, pair => pair.index + ObjectBytes);
    public static GbcThps1SpriteSequencer Restore(GbcThps1SpriteProgramCatalog catalog,
        ReadOnlySpan<byte> nativeContract, ulong commandOrdinal = 0)
    {
        return new GbcThps1SpriteSequencer(catalog, nativeContract, commandOrdinal);
    }

    public static GbcThps1SpriteSequencer Restore(GbcThps1SpriteProgramCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GbcThps1SpriteSequencer(catalog, snapshot.CopyNativeBytes(), snapshot.CommandOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_state, _ordinal);
    }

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

        if (_state[14] is not (1 or 2))
        {
            throw new InvalidDataException("A native THPS1 script call requires initialized phase 1 or active phase 2");
        }

        var state = (byte[])_state.Clone();
        var ordinal = _ordinal;
        var visits = new List<CommandVisit>();
        var reads = 0;
        if (state[14] == 1)
        {
            var selector = state[15];
            if (selector >= _catalog.Programs.Count || _catalog.Programs[selector].IsNull)
            {
                throw new InvalidDataException("THPS1 script selector has no source-owned program");
            }

            Consume(2);
            state[14] = 2;
            Put(state, 15, _catalog.Programs[selector].Address);
            state[17] = 0;
        }

        var pc = Word(state, 15);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (visits.Count >= bounds.MaxCommands)
            {
                throw new InvalidDataException("THPS1 sprite call exceeds its command budget");
            }

            if (!_commands.TryGetValue(pc, out var raw))
            {
                throw new InvalidDataException("THPS1 script PC is not a source command boundary");
            }

            Consume(raw.Length);
            var current = pc;
            pc = checked((ushort)(pc + raw.Length));
            string? outcome = null, reason = null;
            byte? sound = null;
            switch (raw[0])
            {
                case 0x00:
                    state[14] = 0;
                    outcome = reason = "stop";
                    break;
                case 0x0E:
                    state[0] = 0;
                    outcome = reason = "clearObject";
                    break;
                case 0x02:
                case 0x10:
                case 0x12:
                case 0x14:
                case 0x3E:
                    if (state[17] == 0)
                    {
                        if (raw[0] == 0x3E && (state[0] & 15) == 4)
                        {
                            Put(state, GlobalIndex(0xC1F3), unchecked((ushort)((sbyte)raw[1] << 4)));
                            Put(state, GlobalIndex(0xC1F9), unchecked((ushort)((sbyte)raw[2] << 4)));
                        }
                        else
                        {
                            if (raw[0] is 0x10 or 0x14 or 0x3E)
                            {
                                state[5] = raw[1];
                            }

                            if (raw[0] is 0x12 or 0x14 or 0x3E)
                            {
                                state[8] = raw[raw[0] == 0x12 ? 1 : 2];
                            }
                        }
                    }

                    state[17] = unchecked((byte)((state[17] == 0 ? raw[^1] : state[17]) - 1));
                    Put(state, 15, state[17] == 0 ? pc : current);
                    outcome = reason = "waitObjectUpdate";
                    break;
                case 0x08: pc = Word(raw, 1); break;
                case 0x0A:
                    state[18] = raw[1];
                    Put(state, 19, pc);
                    break;
                case 0x0C:
                    state[18] = unchecked((byte)(state[18] - 1));
                    if (state[18] != 0)
                    {
                        pc = Word(state, 19);
                    }

                    break;
                case 0x16:
                    state[5] = 0;
                    state[8] = 0;
                    break;
                case 0x18: state[4] = raw[1]; break;
                case 0x20: state[0] ^= 0x40; break;
                case 0x2E:
                    if (state[29] >= 4)
                    {
                        throw new InvalidDataException(
                            "THPS1 artwork slot is outside the four source-owned request records");
                    }

                    var request = GlobalIndex((ushort)(0xC433 + state[29] * 4));
                    if (state[request + 1] == raw[1])
                    {
                        outcome = "sameArtRequest";
                    }
                    else
                    {
                        state[request] = 1;
                        state[request + 1] = raw[1];
                        outcome = "artRequested";
                    }

                    break;
                case 0x34: sound = raw[1]; break;
                case 0x3A: state[0] &= 0xBF; break;
                case 0x3C:
                    if ((state[0] & 64) != 0)
                    {
                        sound = raw[1];
                    }

                    break;
                case 0x40: state[2] = raw[1]; break;
                case 0x42:
                    if (state[GlobalIndex(0xC433)] != 0)
                    {
                        Put(state, 15, current);
                        outcome = reason = "artModeBusy";
                    }
                    else
                    {
                        state[GlobalIndex(0xC435)] = raw[1];
                    }

                    break;
                case 0x44:
                case 0x46:
                    if (state[GlobalIndex(0xC078)] != 0 || state[GlobalIndex(0xC10C)] != 0)
                    {
                        Put(state, 15, current);
                        outcome = reason = "paletteBusy";
                        break;
                    }

                    if (state[29] >= 8)
                    {
                        throw new InvalidDataException("THPS1 object palette slot exceeds its source bound");
                    }

                    state[GlobalIndex(0xC10D)] = state[29];
                    var palette = GlobalIndex((ushort)(0xC158 + state[29] * 8));
                    if (raw[0] == 0x44)
                    {
                        state[palette + 2] = 0xFF;
                        state[palette + 3] = 0x7F;
                    }
                    else
                    {
                        state.AsSpan(palette + 64, 8).CopyTo(state.AsSpan(palette, 8));
                    }

                    state[GlobalIndex(0xC10C)] = 4;
                    break;
                default: throw new InvalidDataException("THPS1 command lacks verified source-program behavior");
            }

            if (ordinal == ulong.MaxValue)
            {
                throw new InvalidDataException("THPS1 sprite command ordinal overflow");
            }

            visits.Add(new CommandVisit(ordinal++, current, raw[0], _catalog.GetCommand(current).Name, outcome, sound));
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
            // Counts complete visited source records, including retained wait operands.
            // It is a publication bound, not a hardware memory-read trace.
            if (count > bounds.MaxSourceRecordBytes - reads)
            {
                throw new InvalidDataException("THPS1 sprite call exceeds its source-byte budget");
            }

            reads += count;
        }
    }

    private static byte[] CopyState(ReadOnlySpan<byte> state)
    {
        if (state.Length != NativeContractBytes)
        {
            throw new ArgumentException("THPS1 script state requires all 187 object/global contract bytes",
                nameof(state));
        }

        return state.ToArray();
    }

    private static int GlobalIndex(ushort address)
    {
        return GlobalIndices.TryGetValue(address, out var index)
            ? index
            : throw new ArgumentOutOfRangeException(nameof(address),
                "Address is outside the THPS1 script global contract");
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    }

    private static void Put(Span<byte> bytes, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[offset..], value);
    }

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

        public string RomSha256 => GbcThps1SpriteProgramCatalog.SupportedSha256;
        public IReadOnlyList<byte> NativeBytes { get; }
        public ulong CommandOrdinal { get; }
        public byte Phase => _bytes[14];
        public ushort ScriptAddressOrSelector => Word(_bytes, 15);
        public byte WaitCounter => _bytes[17];
        public byte LoopCounter => _bytes[18];
        public ushort LoopStart => Word(_bytes, 19);

        public byte[] CopyNativeBytes()
        {
            return (byte[])_bytes.Clone();
        }

        public byte[] CopyObjectBytes()
        {
            return _bytes.AsSpan(0, ObjectBytes).ToArray();
        }

        public byte ReadGlobal(ushort address)
        {
            return _bytes[GlobalIndex(address)];
        }
    }
}
