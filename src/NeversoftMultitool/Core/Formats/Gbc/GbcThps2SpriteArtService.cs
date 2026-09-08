using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Source-owned THPS2 artwork requests, incremental decoding and 512-byte CGB
///     transfer calls. Calls have no assigned duration; controllers, foreign queue
///     jobs, palette service, OAM and a hardware DMA clock remain external.
/// </summary>
public sealed partial class GbcThps2SpriteArtService
{
    public enum RequestPolicy
    {
        Strict,
        Relaxed
    }

    public const int NativeControlBytes = 116;
    public const int OutputBytes = 512;
    public const int HistoryBytes = 2048;
    public const byte CgbMode = 0x11;

    public const string StatePolicy =
        "Object C911..C937; character C273; request C3FE..C400; decoder C629..C639; scratch C007; queue C02F..C05D; C021; C000; FFFA..FFFC; explicit ROM, WRAM and VRAM banks; plus bank2 D000..D1FF and D800..DFFF. C02B must be11. Source identity is separate from native bytes";

    public const string TimingPolicy =
        "Explicit original Request24CA/24CE, Service2502, art-only Prepare0680 and prepared CGB Submit0358 calls. Ordered register writes and transferred bytes have no assigned frame, cycle or completion duration";

    public const string ScriptMergePolicy =
        "One original27B6 call on fixed skater object C911. Merge its43 object/request bytes, C021=3 and current ROM bank=3, retaining all other art state, pending transfer ownership and buffers. Sound requests remain external; this call does not service art or assign a frame duration";

    private static readonly Ownership Unknown =
        new("Unknown after native restore; compressed buffer bytes do not retain a source selector",
            Array.AsReadOnly(Array.Empty<SourceIdentity>()));

    private readonly GbcThps2SpriteCatalog _catalog;
    private readonly Asset[] _compressed;
    private readonly Binding[][] _contexts;
    private readonly Dictionary<(byte Bank, ushort Address), (Asset Asset, Ownership Owner)> _raw;
    private ulong _ordinal;
    private State _state;

    private GbcThps2SpriteArtService(GbcThps2SpriteCatalog catalog, State state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        var assets = new Dictionary<GbcThps2SpriteCatalog.Source, Asset>();
        _contexts = new Binding[catalog.Contexts.Count][];
        var raw = new Dictionary<(byte, ushort), List<Binding>>();
        foreach (var context in catalog.Contexts)
        {
            var bindings = new Binding[context.Frames.Count];
            for (var frame = 0; frame < bindings.Length; frame++)
            {
                var record = context.Frames[frame].Art;
                if (!assets.TryGetValue(record.Descriptor, out var asset))
                {
                    asset = new Asset(record,
                        record.CompressedHeader is null ? [] : catalog.ReadSource(record.CompressedHeader),
                        catalog.ReadSource(record.StoredSource));
                    assets.Add(record.Descriptor, asset);
                }

                var binding = new Binding(new SourceIdentity(context.Index, frame, record.Descriptor), asset);
                bindings[frame] = binding;
                if (!record.IsCompressed)
                {
                    var key = (record.Bank, record.Address);
                    if (!raw.TryGetValue(key, out var aliases))
                    {
                        aliases = [];
                        raw.Add(key, aliases);
                    }

                    aliases.Add(binding);
                }
            }

            _contexts[context.Index] = bindings;
        }

        _compressed = assets.Values.Where(asset => asset.Record.IsCompressed).ToArray();
        _raw = raw.ToDictionary(pair => pair.Key, pair => (pair.Value[0].Asset,
            new Ownership("All registered raw packet aliases; no logical frame is inferred from a newer request",
                Array.AsReadOnly(pair.Value.Select(binding => binding.Identity).ToArray()))));
        _state = state;
        _ordinal = ordinal;
    }

    public static GbcThps2SpriteArtService Restore(GbcThps2SpriteCatalog catalog,
        ReadOnlySpan<byte> nativeControl, ReadOnlySpan<byte> output, ReadOnlySpan<byte> history,
        ulong operationOrdinal = 0, byte cgbMode = CgbMode)
    {
        return new GbcThps2SpriteArtService(catalog, CopyState(nativeControl, output, history, cgbMode),
            operationOrdinal);
    }

    public static GbcThps2SpriteArtService Restore(GbcThps2SpriteCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GbcThps2SpriteArtService(catalog, snapshot.CopyState(), snapshot.OperationOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_state, _ordinal);
    }

    /// <summary>Explicit native boundary: derived source ownership is reset rather than guessed.</summary>
    public void RestoreNativeState(ReadOnlySpan<byte> nativeControl, ReadOnlySpan<byte> output,
        ReadOnlySpan<byte> history, ulong operationOrdinal = 0, byte cgbMode = CgbMode)
    {
        var replacement = CopyState(nativeControl, output, history, cgbMode);
        _state = replacement;
        _ordinal = operationOrdinal;
    }

    /// <summary>Applies only the existing script's 43-byte contract; no art-service call is simulated.</summary>
    public void ApplyScriptState(ReadOnlySpan<byte> scriptContract)
    {
        if (scriptContract.Length != GbcThps2SpriteSequencer.NativeContractBytes)
        {
            throw new ArgumentException("THPS2 script contract must contain43 bytes", nameof(scriptContract));
        }

        var replacement = _state.Clone();
        scriptContract[..39].CopyTo(replacement.Control);
        scriptContract.Slice(39, 3).CopyTo(replacement.Control.AsSpan(40));
        replacement.Control[43] = scriptContract[42];
        _state = replacement;
    }

    public OperationResult RequestArt(byte frame, byte mode, RequestPolicy policy = RequestPolicy.Strict,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        if (policy is not (RequestPolicy.Strict or RequestPolicy.Relaxed))
        {
            throw new ArgumentOutOfRangeException(nameof(policy));
        }

        return Execute(bounds, work =>
        {
            Resolve(work.State, frame, mode);
            var state = work.State.Control;
            if (state[41] == frame && state[42] == mode)
            {
                return ("sameFrameAndMode", (byte?)0, (byte?)0x80);
            }

            var busy = (byte)(state[40] & (policy == RequestPolicy.Strict ? 3 : 1));
            if (busy != 0)
            {
                return ("busy", busy, (byte?)0x20);
            }

            state[41] = frame;
            state[42] = mode;
            state[40] = 1;
            state[43] = 0;
            return ("requested", (byte?)0, (byte?)0x80);
        }, token);
    }

    public OperationResult ServiceArt(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        return Execute(bounds, work => (Service(work), null, null), token);
    }

    /// <summary>
    ///     Advances the fixed C911 skater script against the current shared state.
    ///     Requested frames and committed object frames remain distinct from VRAM.
    /// </summary>
    public ScriptCallResult AdvanceScriptCall(GbcThps2SpriteSequencer.ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ordinal = checked(_ordinal + 1);
        var replacement = _state.Clone();
        var input = CaptureState().CopyScriptContract();
        var script = GbcThps2SpriteSequencer.Restore(_catalog, input, replacement.ScriptCommandOrdinal);
        var result = script.AdvanceCall(bounds, token);
        var bytes = result.State.CopyNativeBytes();
        bytes.AsSpan(0, 39).CopyTo(replacement.Control);
        bytes.AsSpan(39, 3).CopyTo(replacement.Control.AsSpan(40));
        replacement.Control[43] = bytes[42];
        // Original RST08 at27B9 selects bank3 and writes C021 unconditionally.
        replacement.Control[108] = replacement.Control[113] = 3;
        replacement.ScriptCommandOrdinal = result.State.CommandOrdinal;
        token.ThrowIfCancellationRequested();
        _state = replacement;
        _ordinal = ordinal;
        return new ScriptCallResult(CaptureState(), result);
    }

    public OperationResult PrepareTransfer(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        return Execute(bounds, work => (Prepare(work), null, null), token);
    }

    public OperationResult SubmitTransfer(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        return Execute(bounds, work => (Submit(work), null, null), token);
    }

    private OperationResult Execute(ExecutionBounds? bounds,
        Func<Work, (string Outcome, byte? A, byte? Flags)> operation, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        bounds ??= new ExecutionBounds();
        if (bounds.MaxSourceBytes is < 1 or > 65536 || bounds.MaxDecodedBytes is < 1 or > 512 ||
            bounds.MaxRegisterWrites is < 1 or > 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        var ordinal = checked(_ordinal + 1);
        var work = new Work(_state.Clone(), bounds, token);
        var result = operation(work);
        token.ThrowIfCancellationRequested();
        _state = work.State;
        _ordinal = ordinal;
        return new OperationResult(CaptureState(), result.Outcome, work.Reads, work.Decoded,
            Array.AsReadOnly(work.Writes.ToArray()), Array.AsReadOnly(work.Transfers.ToArray()), result.A,
            result.Flags);
    }

    private Binding Resolve(State state, byte frame, byte mode)
    {
        var character = state.Control[39];
        if (character >= 13 || mode >= 4 || frame >= _contexts[character * 4 + mode].Length)
        {
            throw new InvalidDataException("THPS2 art character, mode or frame has no registered source record");
        }

        return _contexts[character * 4 + mode][frame];
    }

    private static State CopyState(ReadOnlySpan<byte> control, ReadOnlySpan<byte> output,
        ReadOnlySpan<byte> history, byte cgbMode)
    {
        if (control.Length != NativeControlBytes || output.Length != OutputBytes || history.Length != HistoryBytes)
        {
            throw new ArgumentException("THPS2 art state requires116 control,512 output and2048 history bytes");
        }

        if (cgbMode != CgbMode || control[113] >= 128 || control[114] is < 1 or > 7 || control[115] > 1)
        {
            throw new InvalidDataException("THPS2 art service requires CGB mode11 and explicit supported bank inputs");
        }

        return new State { Control = control.ToArray(), Output = output.ToArray(), History = history.ToArray() };
    }

    private static int Q(int address)
    {
        return 61 + address - 0xC02F;
    }

    private static ushort Word(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
    }

    private static void Put(byte[] bytes, int offset, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset, 2), checked((ushort)value));
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static Ownership Known(Binding binding)
    {
        return new Ownership(
            "Source selected by this service; actual payload retains caller-supplied history semantics",
            Array.AsReadOnly(new[] { binding.Identity }));
    }

    public sealed record ExecutionBounds(
        int MaxSourceBytes = 2048,
        int MaxDecodedBytes = 512,
        int MaxRegisterWrites = 64);

    public sealed record SourceIdentity(int ContextIndex, int FrameIndex, GbcThps2SpriteCatalog.Source Descriptor);

    public sealed record Ownership(string Policy, IReadOnlyList<SourceIdentity> Aliases);

    public sealed record RegisterWrite(
        ushort InstructionAddress,
        ushort Register,
        byte Value,
        byte RomBank,
        byte WramBank,
        byte VramBank);

    public sealed class Transfer
    {
        private readonly byte[] _bytes;

        internal Transfer(ushort pc, ushort source, byte rom, byte wram, byte vram, byte[] bytes, Ownership owner)
        {
            InstructionAddress = pc;
            SourceAddress = source;
            RomBank = rom;
            WramBank = wram;
            VramBank = vram;
            _bytes = (byte[])bytes.Clone();
            Bytes = Array.AsReadOnly(_bytes);
            Sha256 = Hash(_bytes);
            SourceOwnership = owner;
        }

        public ushort InstructionAddress { get; }
        public ushort SourceAddress { get; }
        public ushort DestinationAddress => 0x8000;
        public byte RomBank { get; }
        public byte WramBank { get; }
        public byte VramBank { get; }
        public IReadOnlyList<byte> Bytes { get; }
        public string Sha256 { get; }
        public Ownership SourceOwnership { get; }

        public byte[] CopyBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }

    public sealed record OperationResult(
        Snapshot State,
        string Outcome,
        int SourceBytes,
        int DecodedBytes,
        IReadOnlyList<RegisterWrite> RegisterWrites,
        IReadOnlyList<Transfer> Transfers,
        byte? ReturnA = null,
        byte? ReturnFlags = null);

    public sealed record ScriptCallResult(Snapshot State, GbcThps2SpriteSequencer.OperationResult Script);

    public sealed class Snapshot
    {
        private readonly State _state;

        internal Snapshot(State state, ulong ordinal)
        {
            _state = state.Clone();
            OperationOrdinal = ordinal;
            NativeControl = Array.AsReadOnly(_state.Control);
            Output = Array.AsReadOnly(_state.Output);
            History = Array.AsReadOnly(_state.History);
            QueuedOwnership = Array.AsReadOnly((Ownership[])_state.Queued.Clone());
        }

        public string RomSha256 => GbcThps2SpriteCatalog.SupportedSha256;
        public ulong OperationOrdinal { get; }
        public ulong ScriptCommandOrdinal => _state.ScriptCommandOrdinal;
        public IReadOnlyList<byte> NativeControl { get; }
        public IReadOnlyList<byte> Output { get; }
        public IReadOnlyList<byte> History { get; }
        public Ownership OutputOwnership => _state.OutputOwner;
        public IReadOnlyList<Ownership> QueuedOwnership { get; }
        public Ownership PreparedOwnership => _state.Prepared;
        public Ownership SubmittedOwnership => _state.Submitted;
        public byte RequestedFrame => _state.Control[41];
        public byte ArtMode => _state.Control[42];
        public byte AppliedFrame => _state.Control[4];
        public byte DecoderPhase => _state.Control[43];

        public byte[] CopyNativeControl()
        {
            return (byte[])_state.Control.Clone();
        }

        public byte[] CopyOutput()
        {
            return (byte[])_state.Output.Clone();
        }

        public byte[] CopyHistory()
        {
            return (byte[])_state.History.Clone();
        }

        public byte[] CopyScriptContract()
        {
            var result = new byte[GbcThps2SpriteSequencer.NativeContractBytes];
            _state.Control.AsSpan(0, 39).CopyTo(result);
            _state.Control.AsSpan(40, 3).CopyTo(result.AsSpan(39));
            result[42] = _state.Control[43];
            return result;
        }

        internal State CopyState()
        {
            return _state.Clone();
        }
    }

    internal sealed class State
    {
        internal byte[] Control = [];
        internal byte[] History = [];
        internal byte[] Output = [];
        internal Ownership OutputOwner = Unknown;
        internal Ownership Prepared = Unknown;
        internal Ownership[] Queued = [Unknown, Unknown];
        internal ulong ScriptCommandOrdinal;
        internal Ownership Submitted = Unknown;

        internal State Clone()
        {
            return new State
            {
                Control = (byte[])Control.Clone(), Output = (byte[])Output.Clone(), History = (byte[])History.Clone(),
                OutputOwner = OutputOwner, Queued = (Ownership[])Queued.Clone(), Prepared = Prepared,
                Submitted = Submitted,
                ScriptCommandOrdinal = ScriptCommandOrdinal
            };
        }
    }

    private sealed record Asset(GbcThps2SpriteCatalog.ArtRecord Record, byte[] Header, byte[] Stored);

    private sealed record Binding(SourceIdentity Identity, Asset Asset);

    private sealed class Work(State state, ExecutionBounds bounds, CancellationToken token)
    {
        internal readonly List<Transfer> Transfers = [];
        internal readonly List<RegisterWrite> Writes = [];
        internal int Decoded;
        internal int Reads;
        internal State State { get; } = state;

        internal void Check()
        {
            token.ThrowIfCancellationRequested();
        }

        internal void Read(int count)
        {
            Check();
            Reads = checked(Reads + count);
            if (Reads > bounds.MaxSourceBytes)
            {
                throw new InvalidDataException("THPS2 art call exceeds its source-byte budget");
            }
        }

        internal void DecodeByte()
        {
            Check();
            if (++Decoded > bounds.MaxDecodedBytes)
            {
                throw new InvalidDataException("THPS2 art call exceeds its decoded-byte budget");
            }
        }

        internal void Bank(byte bank, bool shadow = true)
        {
            State.Control[113] = bank;
            if (shadow)
            {
                State.Control[108] = bank;
            }
        }

        internal void Emit(ushort pc, ushort register, byte value)
        {
            Check();
            if (Writes.Count >= bounds.MaxRegisterWrites)
            {
                throw new InvalidDataException("THPS2 art call exceeds its register-write budget");
            }

            if (register == 0xFF70)
            {
                State.Control[114] = (byte)((value & 7) == 0 ? 1 : value & 7);
            }

            if (register == 0xFF4F)
            {
                State.Control[115] = (byte)(value & 1);
            }

            Writes.Add(new RegisterWrite(pc, register, value, State.Control[113], State.Control[114],
                State.Control[115]));
        }
    }
}
